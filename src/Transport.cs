// Transport.cs - HTTPS to the beta front door WITHOUT curl.exe or PowerShell child processes.
// Does what beta_signin.ps1 does with `curl --resolve beta.dusk-online.test:<port>:<addr> --cacert beta_ca.pem`:
// TCP to the relay address, TLS with SNI / host name beta.dusk-online.test, the server certificate must chain to the
// CA shipped in beta\beta_ca.pem (Windows' own trust store is NOT used), and the host name must match.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace DuskLauncher
{
    public sealed class FrontDoor
    {
        public string Addr;
        public int Port;
        public FrontDoor(string addr, int port) { Addr = addr; Port = port; }
        public int Index;   // position in the list: the UI / log names a front door only by this, never by its address
        public override string ToString() { return "front door " + (Index + 1); }
    }

    public sealed class ApiReply
    {
        public int Status;                       // 0 = no answer (network / TLS failure)
        public Dictionary<string, object> Json;  // null when the body was not a JSON object
        public string Error;                     // local failure text (for the details log only)
        public bool Ok { get { return Status == 200 && Json != null && J.Bool(Json, "ok"); } }
    }

    public interface IBetaApi
    {
        FrontDoor Door { get; set; }
        ApiReply Post(string path, Dictionary<string, object> body, int maxSeconds = 15);
        ApiReply Get(string path, int maxSeconds = 8);
        // streams the answer body into outFile; returns the HTTP status (0 = failure)
        int Download(string path, Dictionary<string, object> body, string outFile, int maxSeconds, Action<long> progress = null);
        // raw upload (log copies): extra headers, body from a file
        int Upload(string path, Dictionary<string, string> headers, string file, int maxSeconds);
    }

    public sealed class BetaHttps : IBetaApi
    {
        public const string Sni = "beta.dusk-online.test";
        public const string ServerAuthEkuOid = "1.3.6.1.5.5.7.3.1";
        public const string CrlDistributionPointsOid = "2.5.29.31";
        public const string AuthorityInfoAccessOid = "1.3.6.1.5.5.7.1.1";
        // DER encoding of OID 1.3.6.1.5.5.7.48.1 (id-ad-ocsp)
        static readonly byte[] OcspAccessMethodDer = { 0x06, 0x08, 0x2B, 0x06, 0x01, 0x05, 0x05, 0x07, 0x30, 0x01 };
        public const long MaxApiResponseBytes = 8L * 1024 * 1024;          // 8 MB cap for JSON API responses
        public const long MaxDownloadBytes = 2L * 1024 * 1024 * 1024;      // 2 GB cap for file downloads
        public const int MaxHeaderCount = 128;
        public const int MaxHeaderLineBytes = 8192;

        // Pinned SHA-256 denylist of revoked certificate raw DER hashes (64 lowercase hex chars).
        // Any certificate in the chain matching an entry here is rejected unconditionally.
        public static readonly HashSet<string> PinnedRevokedCertSha256 = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        readonly X509Certificate2Collection roots = new X509Certificate2Collection();
        readonly List<byte[]> pinnedRootSha256 = new List<byte[]>();
        readonly HashSet<string> revokedSha256 = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly string crlFile;
        readonly bool crlRequired;
        public FrontDoor Door { get; set; }
        public static string UserAgent = "DuskbloodsLauncher/" + Program.Version;

        public BetaHttps(string caPemFile) : this(caPemFile, null, null) { }

        public BetaHttps(string caPemFile, string crlPath, IEnumerable<string> extraRevokedSha256 = null)
        {
            string pem = File.ReadAllText(caPemFile);
            const string B = "-----BEGIN CERTIFICATE-----", E = "-----END CERTIFICATE-----";
            int i = 0;
            while ((i = pem.IndexOf(B, i, StringComparison.Ordinal)) >= 0)
            {
                int e = pem.IndexOf(E, i, StringComparison.Ordinal);
                if (e < 0) break;
                string b64 = pem.Substring(i + B.Length, e - i - B.Length).Replace("\r", "").Replace("\n", "").Trim();
                var cert = new X509Certificate2(Convert.FromBase64String(b64));
                roots.Add(cert);
                pinnedRootSha256.Add(CertSha256(cert));
                i = e + E.Length;
            }
            if (roots.Count == 0) throw new InvalidDataException("beta_ca.pem holds no certificate");
            foreach (var h in PinnedRevokedCertSha256) revokedSha256.Add(h);
            if (extraRevokedSha256 != null)
                foreach (var h in extraRevokedSha256)
                    if (!string.IsNullOrWhiteSpace(h)) revokedSha256.Add(h.Trim());
            if (!string.IsNullOrEmpty(crlPath))
            {
                crlFile = crlPath;
                crlRequired = true;
            }
            else
            {
                var dir = Path.GetDirectoryName(Path.GetFullPath(caPemFile));
                var sidecar = string.IsNullOrEmpty(dir) ? null : Path.Combine(dir, "beta_ca.crl");
                if (sidecar != null && File.Exists(sidecar))
                {
                    crlFile = sidecar;
                    crlRequired = true;
                }
            }
        }

        public static byte[] CertSha256(X509Certificate2 cert)
        {
            using (var sha = SHA256.Create()) return sha.ComputeHash(cert.RawData);
        }

        public static string CertSha256Hex(X509Certificate2 cert)
        {
            return BitConverter.ToString(CertSha256(cert)).Replace("-", "").ToLowerInvariant();
        }

        static bool FixedTimeEquals(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        static bool HasServerAuthEku(X509Certificate2 cert)
        {
            bool sawEku = false;
            foreach (var ext in cert.Extensions)
            {
                var eku = ext as X509EnhancedKeyUsageExtension;
                if (eku == null) continue;
                sawEku = true;
                foreach (Oid oid in eku.EnhancedKeyUsages)
                    if (oid != null && oid.Value == ServerAuthEkuOid) return true;
            }
            // require explicit id-kp-serverAuth EKU on the leaf certificate
            return sawEku && false;
        }

        static bool ContainsBytes(byte[] haystack, byte[] needle)
        {
            if (haystack == null || needle == null || needle.Length == 0 || haystack.Length < needle.Length) return false;
            for (int i = 0; i <= haystack.Length - needle.Length; i++)
            {
                bool match = true;
                for (int j = 0; j < needle.Length; j++)
                    if (haystack[i + j] != needle[j]) { match = false; break; }
                if (match) return true;
            }
            return false;
        }

        // Returns true if the certificate advertises a CRL Distribution Point (CDP) or OCSP responder URL (AIA).
        public static bool HasRevocationUrls(X509Certificate2 cert)
        {
            if (cert == null) return false;
            foreach (var ext in cert.Extensions)
            {
                if (ext.Oid == null) continue;
                if (ext.Oid.Value == CrlDistributionPointsOid)
                {
                    if (ext.RawData != null && ext.RawData.Length > 2) return true;
                }
                else if (ext.Oid.Value == AuthorityInfoAccessOid)
                {
                    if (ContainsBytes(ext.RawData, OcspAccessMethodDer)) return true;
                }
            }
            return false;
        }

        // ---- Local signed CRL verification (Windows CryptoAPI) ----
        const uint X509_ASN_ENCODING = 0x00000001;
        const uint CRYPT_VERIFY_CERT_SIGN_ISSUER_CERT = 2;
        const uint CRYPT_VERIFY_CERT_SIGN_SUBJECT_CRL = 3;

        [StructLayout(LayoutKind.Sequential)]
        struct CRL_CONTEXT
        {
            public uint dwCertEncodingType;
            public IntPtr pbCrlEncoded;
            public uint cbCrlEncoded;
            public IntPtr pCrlInfo;
            public IntPtr hCertStore;
        }

        [DllImport("crypt32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern IntPtr CertCreateCRLContext(uint dwCertEncodingType, byte[] pbCrlEncoded, uint cbCrlEncoded);

        [DllImport("crypt32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern bool CertFreeCRLContext(IntPtr pCrlContext);

        [DllImport("crypt32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern bool CryptVerifyCertificateSignatureEx(
            IntPtr hCryptProv, uint dwCertEncodingType, uint dwSubjectType, IntPtr pvSubject,
            uint dwIssuerType, IntPtr pvIssuer, uint dwFlags, IntPtr pvExtra);

        [DllImport("crypt32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int CertVerifyCRLTimeValidity(IntPtr pTimeToVerify, IntPtr pCrlInfo);

        [DllImport("crypt32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern bool CertFindCertificateInCRL(IntPtr pCert, IntPtr pCrlContext, uint dwFlags, IntPtr pvReserved, out IntPtr ppCrlEntry);

        static byte[] ReadCrlDer(string path)
        {
            var raw = File.ReadAllBytes(path);
            if (raw.Length == 0) return null;
            var text = Encoding.ASCII.GetString(raw);
            const string B = "-----BEGIN X509 CRL-----", E = "-----END X509 CRL-----";
            int b = text.IndexOf(B, StringComparison.Ordinal);
            if (b >= 0)
            {
                int e = text.IndexOf(E, b + B.Length, StringComparison.Ordinal);
                if (e < 0) return null;
                var b64 = text.Substring(b + B.Length, e - b - B.Length).Replace("\r", "").Replace("\n", "").Trim();
                return Convert.FromBase64String(b64);
            }
            return raw;
        }

        // Verifies the local CRL against the pinned CA roots and its validity window, then checks every cert in the chain.
        // Fails closed (returns false) if the CRL is missing/corrupt/unsigned/wrong-CA/expired OR if any cert is revoked.
        bool CheckLocalCrl(X509Chain chain)
        {
            if (!crlRequired) return true;
            if (string.IsNullOrEmpty(crlFile) || !File.Exists(crlFile)) return false;
            IntPtr pCrl = IntPtr.Zero;
            try
            {
                var der = ReadCrlDer(crlFile);
                if (der == null || der.Length == 0) return false;
                pCrl = CertCreateCRLContext(X509_ASN_ENCODING, der, (uint)der.Length);
                if (pCrl == IntPtr.Zero) return false;
                bool sigOk = false;
                foreach (var ca in roots)
                {
                    if (CryptVerifyCertificateSignatureEx(IntPtr.Zero, X509_ASN_ENCODING,
                        CRYPT_VERIFY_CERT_SIGN_SUBJECT_CRL, pCrl,
                        CRYPT_VERIFY_CERT_SIGN_ISSUER_CERT, ca.Handle, 0, IntPtr.Zero))
                    {
                        sigOk = true;
                        break;
                    }
                }
                if (!sigOk) return false;
                var ctx = (CRL_CONTEXT)Marshal.PtrToStructure(pCrl, typeof(CRL_CONTEXT));
                if (ctx.pCrlInfo == IntPtr.Zero) return false;
                if (CertVerifyCRLTimeValidity(IntPtr.Zero, ctx.pCrlInfo) != 0) return false;
                foreach (var el in chain.ChainElements)
                {
                    IntPtr entry;
                    if (!CertFindCertificateInCRL(el.Certificate.Handle, pCrl, 0, IntPtr.Zero, out entry))
                        return false;
                    if (entry != IntPtr.Zero) return false;   // revoked in local CA-signed CRL
                }
                return true;
            }
            catch { return false; }
            finally { if (pCrl != IntPtr.Zero) CertFreeCRLContext(pCrl); }
        }

        // Explicit TLS Certificate Validation & Revocation Policy:
        // 1. Hostname / SNI match (RemoteCertificateNameMismatch / RemoteCertificateNotAvailable rejected).
        // 2. Explicit id-kp-serverAuth EKU (1.3.6.1.5.5.7.3.1) required on leaf.
        // 3. Explicit UTC NotBefore / NotAfter validity check on leaf and every certificate in the chain.
        // 4. Root certificate MUST match the SHA-256 pin of beta_ca.pem (Windows system roots are NOT trusted).
        // 5. Revoked certificates are REJECTED UNCONDITIONALLY:
        //    - X509ChainStatusFlags.Revoked from online chain verification,
        //    - Local pinned SHA-256 revocation denylist (checked against every cert in the chain),
        //    - Optional local CA-signed CRL (beta_ca.crl): verified against pinned CA + time validity; corrupt/expired CRL fails closed.
        // 6. RevocationStatusUnknown / OfflineRevocation are NOT accepted unconditionally:
        //    - If any non-root certificate in the chain advertises a CDP or OCSP URL, fail closed!
        //    - Permitted ONLY when the chain terminates at the pinned private CA AND no non-root cert advertises CDP/OCSP URLs
        //      AND the local denylist / signed CRL checks pass.
        public bool ValidateCertificate(X509Certificate cert, SslPolicyErrors errors)
        {
            if (cert == null) return false;
            if ((errors & SslPolicyErrors.RemoteCertificateNameMismatch) != 0) return false;
            if ((errors & SslPolicyErrors.RemoteCertificateNotAvailable) != 0) return false;
            using (var leaf = new X509Certificate2(cert))
            using (var chain = new X509Chain())
            {
                if (!HasServerAuthEku(leaf)) return false;
                var nowUtc = DateTime.UtcNow;
                if (nowUtc < leaf.NotBefore.ToUniversalTime() || nowUtc > leaf.NotAfter.ToUniversalTime()) return false;

                chain.ChainPolicy.RevocationMode = X509RevocationMode.Online;
                chain.ChainPolicy.RevocationFlag = X509RevocationFlag.ExcludeRoot;
                chain.ChainPolicy.UrlRetrievalTimeout = TimeSpan.FromSeconds(5);
                chain.ChainPolicy.ApplicationPolicy.Add(new Oid(ServerAuthEkuOid));
                chain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;
                chain.ChainPolicy.ExtraStore.AddRange(roots);
                chain.Build(leaf);

                if (chain.ChainElements.Count == 0) return false;

                // Verify chain terminates at our SHA-256 pinned private CA root
                var top = chain.ChainElements[chain.ChainElements.Count - 1].Certificate;
                var topHash = CertSha256(top);
                bool pinnedRoot = false;
                foreach (var pin in pinnedRootSha256)
                    if (FixedTimeEquals(pin, topHash)) { pinnedRoot = true; break; }
                if (!pinnedRoot) return false;

                // Check validity window, SHA-256 revocation denylist, and CDP/OCSP presence across the chain
                bool chainAdvertisesRevocationUrls = false;
                for (int idx = 0; idx < chain.ChainElements.Count; idx++)
                {
                    var c = chain.ChainElements[idx].Certificate;
                    if (nowUtc < c.NotBefore.ToUniversalTime() || nowUtc > c.NotAfter.ToUniversalTime()) return false;
                    if (revokedSha256.Contains(CertSha256Hex(c))) return false;
                    bool isRoot = (idx == chain.ChainElements.Count - 1) && chain.ChainElements.Count > 1;
                    if (!isRoot && HasRevocationUrls(c)) chainAdvertisesRevocationUrls = true;
                }

                // Check optional local CA-signed CRL (beta_ca.crl); fails closed if configured/present and invalid/expired/revoked
                if (!CheckLocalCrl(chain)) return false;

                // Evaluate all chain statuses strictly
                foreach (var st in chain.ChainStatus)
                {
                    if (st.Status == X509ChainStatusFlags.NoError) continue;
                    if (st.Status == X509ChainStatusFlags.Revoked) return false;
                    if (st.Status == X509ChainStatusFlags.UntrustedRoot) continue;   // pinnedRoot already verified above
                    if (st.Status == X509ChainStatusFlags.RevocationStatusUnknown || st.Status == X509ChainStatusFlags.OfflineRevocation)
                    {
                        // Fail closed if the cert/chain advertises a CDP or OCSP URL
                        if (chainAdvertisesRevocationUrls) return false;
                        continue;
                    }
                    return false;
                }
                return true;
            }
        }

        bool Validate(object sender, X509Certificate cert, X509Chain _, SslPolicyErrors errors)
        {
            return ValidateCertificate(cert, errors);
        }

        Stream Open(int maxSeconds, out TcpClient tcp)
        {
            if (Door == null) throw new InvalidOperationException("no front door");
            maxSeconds = Math.Max(1, Math.Min(maxSeconds, 900));
            tcp = new TcpClient();
            var ar = tcp.BeginConnect(Door.Addr, Door.Port, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(Math.Min(5, maxSeconds)))) { tcp.Close(); throw new TimeoutException("connect timeout"); }
            tcp.EndConnect(ar);
            int ioMs = Math.Min(maxSeconds, 30) * 1000;
            tcp.ReceiveTimeout = tcp.SendTimeout = ioMs;
            var ssl = new SslStream(tcp.GetStream(), false, Validate);
            ssl.ReadTimeout = ssl.WriteTimeout = ioMs;
            ssl.AuthenticateAsClient(Sni, null, SslProtocols.Tls12 | (SslProtocols)12288 /* Tls13 where Windows has it */, false);
            return ssl;
        }

        int Exchange(string method, string path, Dictionary<string, string> headers, Stream body, Stream answer, int maxSeconds, long maxResponseBytes, Action<long> progress)
        {
            maxSeconds = Math.Max(1, Math.Min(maxSeconds, 900));
            TcpClient tcp = null;
            try
            {
                using (var s = Open(maxSeconds, out tcp))
                {
                    var deadline = DateTime.UtcNow.AddSeconds(maxSeconds);
                    var sb = new StringBuilder();
                    sb.Append(method).Append(' ').Append(path).Append(" HTTP/1.1\r\n");
                    sb.Append("Host: ").Append(Sni).Append(':').Append(Door.Port).Append("\r\n");
                    sb.Append("User-Agent: ").Append(UserAgent).Append("\r\nAccept: */*\r\nConnection: close\r\n");
                    if (headers != null) foreach (var kv in headers) sb.Append(kv.Key).Append(": ").Append(kv.Value).Append("\r\n");
                    if (body != null) sb.Append("Content-Length: ").Append(body.Length).Append("\r\n");
                    sb.Append("\r\n");
                    var hb = Encoding.ASCII.GetBytes(sb.ToString());
                    s.Write(hb, 0, hb.Length);
                    if (body != null) body.CopyTo(s);
                    s.Flush();
                    return ReadResponse(s, answer, deadline, maxResponseBytes, progress);
                }
            }
            finally { if (tcp != null) tcp.Close(); }
        }

        static string ReadLine(Stream s, DateTime deadline)
        {
            var b = new List<byte>();
            int c;
            while (true)
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("header read timeout");
                c = s.ReadByte();
                if (c < 0) break;
                if (c == '\n') break;
                if (c != '\r') b.Add((byte)c);
                if (b.Count > MaxHeaderLineBytes) throw new InvalidDataException("header line too long");
            }
            if (c < 0 && b.Count == 0) return null;
            return Encoding.ASCII.GetString(b.ToArray());
        }

        public static int ReadResponse(Stream s, Stream answer, DateTime deadline, long maxResponseBytes, Action<long> progress)
        {
            string status = ReadLine(s, deadline);
            if (status == null || !status.StartsWith("HTTP/1.")) throw new InvalidDataException("not an HTTP answer");
            var sp = status.Split(' ');
            int code;
            if (sp.Length < 2 || !int.TryParse(sp[1], out code) || code < 100 || code > 599) throw new InvalidDataException("bad HTTP status");
            long len = -1; bool chunked = false; bool sawLen = false;
            int headerCount = 0;
            string line;
            while (!string.IsNullOrEmpty(line = ReadLine(s, deadline)))
            {
                if (++headerCount > MaxHeaderCount) throw new InvalidDataException("too many HTTP headers");
                int c = line.IndexOf(':');
                if (c <= 0) continue;
                string k = line.Substring(0, c).Trim().ToLowerInvariant(), v = line.Substring(c + 1).Trim();
                if (k == "content-length")
                {
                    long parsed;
                    if (!long.TryParse(v, out parsed) || parsed < 0) throw new InvalidDataException("invalid Content-Length");
                    if (sawLen && parsed != len) throw new InvalidDataException("conflicting Content-Length");
                    if (parsed > maxResponseBytes) throw new InvalidDataException("response exceeds size limit");
                    len = parsed; sawLen = true;
                }
                else if (k == "transfer-encoding" && v.ToLowerInvariant().Contains("chunked")) chunked = true;
            }
            var buf = new byte[65536];
            long got = 0;
            Func<long, bool> copy = n =>
            {
                while (n != 0)
                {
                    if (DateTime.UtcNow > deadline) throw new TimeoutException("answer took too long");
                    long remainBudget = maxResponseBytes - got;
                    if (remainBudget <= 0) throw new InvalidDataException("response exceeds size limit");
                    int want = n < 0 ? (int)Math.Min(buf.Length, remainBudget + 1) : (int)Math.Min(buf.Length, Math.Min(n, remainBudget));
                    int r = s.Read(buf, 0, Math.Min(want, buf.Length));
                    if (r <= 0) return n < 0;   // end of stream is fine only when the length is unknown
                    if (got + r > maxResponseBytes) throw new InvalidDataException("response exceeds size limit");
                    answer.Write(buf, 0, r); got += r; if (n > 0) n -= r;
                    if (progress != null) progress(got);
                }
                return true;
            };
            if (chunked)
            {
                while (true)
                {
                    string sz = ReadLine(s, deadline);
                    if (sz == null) throw new EndOfStreamException("chunk header");
                    int semi = sz.IndexOf(';'); if (semi >= 0) sz = sz.Substring(0, semi);
                    sz = sz.Trim();
                    if (sz.Length == 0 || sz.Length > 16) throw new InvalidDataException("bad chunk size");
                    long n = Convert.ToInt64(sz, 16);
                    if (n < 0 || n > maxResponseBytes - got) throw new InvalidDataException("chunk exceeds size limit");
                    if (n == 0)
                    {
                        int trailers = 0;
                        while (!string.IsNullOrEmpty(ReadLine(s, deadline))) if (++trailers > MaxHeaderCount) throw new InvalidDataException("too many trailers");
                        break;
                    }
                    if (!copy(n)) throw new EndOfStreamException("chunk body");
                    ReadLine(s, deadline);
                }
            }
            else if (!copy(len)) throw new EndOfStreamException("body shorter than Content-Length");
            return code;
        }

        public ApiReply Post(string path, Dictionary<string, object> body, int maxSeconds = 15)
        {
            return Call("POST", path, body, maxSeconds);
        }
        public ApiReply Get(string path, int maxSeconds = 8) { return Call("GET", path, null, maxSeconds); }

        ApiReply Call(string method, string path, Dictionary<string, object> body, int maxSeconds)
        {
            var rep = new ApiReply();
            try
            {
                using (var ans = new MemoryStream())
                {
                    MemoryStream req = null;
                    var hdr = new Dictionary<string, string>();
                    if (body != null) { req = new MemoryStream(Encoding.UTF8.GetBytes(J.Write(body))); hdr["Content-Type"] = "application/json"; }
                    rep.Status = Exchange(method, path, hdr, req, ans, maxSeconds, MaxApiResponseBytes, null);
                    var text = Encoding.UTF8.GetString(ans.ToArray());
                    rep.Json = J.TryRead(text);
                }
            }
            catch (Exception e) { rep.Status = 0; rep.Error = e.GetType().Name + ": " + e.Message; }
            return rep;
        }

        public int Download(string path, Dictionary<string, object> body, string outFile, int maxSeconds, Action<long> progress = null)
        {
            try
            {
                using (var f = new FileStream(outFile, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var req = new MemoryStream(Encoding.UTF8.GetBytes(J.Write(body))))
                    return Exchange("POST", path, new Dictionary<string, string> { { "Content-Type", "application/json" } }, req, f, maxSeconds, MaxDownloadBytes, progress);
            }
            catch (Exception e) { Log.Detail("download failed: " + e.Message); return 0; }
        }

        public int Upload(string path, Dictionary<string, string> headers, string file, int maxSeconds)
        {
            try
            {
                using (var f = File.OpenRead(file))
                using (var ans = new MemoryStream())
                    return Exchange("POST", path, headers, f, ans, maxSeconds, MaxApiResponseBytes, null);
            }
            catch (Exception e) { Log.Detail("upload failed: " + e.Message); return 0; }
        }
    }
}
