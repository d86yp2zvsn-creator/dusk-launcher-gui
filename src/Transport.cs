// Transport.cs - HTTPS to the beta front door WITHOUT curl.exe or PowerShell child processes.
// Does what beta_signin.ps1 does with `curl --resolve beta.dusk-online.test:<port>:<addr> --cacert beta_ca.pem`:
// TCP to the relay address, TLS with SNI / host name beta.dusk-online.test, the server certificate must chain to the
// CA shipped in beta\beta_ca.pem (Windows' own trust store is NOT used), and the host name must match.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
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
        readonly X509Certificate2Collection roots = new X509Certificate2Collection();
        public FrontDoor Door { get; set; }
        public static string UserAgent = "DuskbloodsLauncher/" + Program.Version;

        public BetaHttps(string caPemFile)
        {
            string pem = File.ReadAllText(caPemFile);
            const string B = "-----BEGIN CERTIFICATE-----", E = "-----END CERTIFICATE-----";
            int i = 0;
            while ((i = pem.IndexOf(B, i, StringComparison.Ordinal)) >= 0)
            {
                int e = pem.IndexOf(E, i, StringComparison.Ordinal);
                if (e < 0) break;
                string b64 = pem.Substring(i + B.Length, e - i - B.Length).Replace("\r", "").Replace("\n", "").Trim();
                roots.Add(new X509Certificate2(Convert.FromBase64String(b64)));
                i = e + E.Length;
            }
            if (roots.Count == 0) throw new InvalidDataException("beta_ca.pem holds no certificate");
        }

        bool Validate(object sender, X509Certificate cert, X509Chain _, SslPolicyErrors errors)
        {
            if (cert == null) return false;
            if ((errors & SslPolicyErrors.RemoteCertificateNameMismatch) != 0) return false;   // curl checks the name too
            if ((errors & SslPolicyErrors.RemoteCertificateNotAvailable) != 0) return false;
            using (var chain = new X509Chain())
            {
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;               // = curl --ssl-no-revoke
                chain.ChainPolicy.VerificationFlags = X509VerificationFlags.AllowUnknownCertificateAuthority;
                chain.ChainPolicy.ExtraStore.AddRange(roots);
                if (!chain.Build(new X509Certificate2(cert)))
                {
                    foreach (var st in chain.ChainStatus)
                        if (st.Status != X509ChainStatusFlags.NoError && st.Status != X509ChainStatusFlags.UntrustedRoot) return false;
                }
                var top = chain.ChainElements[chain.ChainElements.Count - 1].Certificate;
                foreach (var r in roots) if (r.Thumbprint == top.Thumbprint) return true;       // pinned: OUR CA only
                return false;
            }
        }

        Stream Open(int maxSeconds, out TcpClient tcp)
        {
            if (Door == null) throw new InvalidOperationException("no front door");
            tcp = new TcpClient();
            var ar = tcp.BeginConnect(Door.Addr, Door.Port, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(Math.Min(5, maxSeconds)))) { tcp.Close(); throw new TimeoutException("connect timeout"); }
            tcp.EndConnect(ar);
            tcp.ReceiveTimeout = tcp.SendTimeout = maxSeconds * 1000;
            var ssl = new SslStream(tcp.GetStream(), false, Validate);
            ssl.ReadTimeout = ssl.WriteTimeout = maxSeconds * 1000;
            ssl.AuthenticateAsClient(Sni, null, SslProtocols.Tls12 | (SslProtocols)12288 /* Tls13 where Windows has it */, false);
            return ssl;
        }

        int Exchange(string method, string path, Dictionary<string, string> headers, Stream body, Stream answer, int maxSeconds, Action<long> progress)
        {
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
                    return ReadResponse(s, answer, deadline, progress);
                }
            }
            finally { if (tcp != null) tcp.Close(); }
        }

        static string ReadLine(Stream s)
        {
            var b = new List<byte>();
            int c;
            while ((c = s.ReadByte()) >= 0) { if (c == '\n') break; if (c != '\r') b.Add((byte)c); if (b.Count > 16384) throw new InvalidDataException("header line too long"); }
            if (c < 0 && b.Count == 0) return null;
            return Encoding.ASCII.GetString(b.ToArray());
        }

        static int ReadResponse(Stream s, Stream answer, DateTime deadline, Action<long> progress)
        {
            string status = ReadLine(s);
            if (status == null || !status.StartsWith("HTTP/1.")) throw new InvalidDataException("not an HTTP answer");
            int code = int.Parse(status.Split(' ')[1]);
            long len = -1; bool chunked = false;
            string line;
            while (!string.IsNullOrEmpty(line = ReadLine(s)))
            {
                int c = line.IndexOf(':');
                if (c <= 0) continue;
                string k = line.Substring(0, c).Trim().ToLowerInvariant(), v = line.Substring(c + 1).Trim();
                if (k == "content-length") len = long.Parse(v);
                else if (k == "transfer-encoding" && v.ToLowerInvariant().Contains("chunked")) chunked = true;
            }
            var buf = new byte[65536];
            long got = 0;
            Func<long, bool> copy = n =>
            {
                while (n != 0)
                {
                    if (DateTime.UtcNow > deadline) throw new TimeoutException("answer took too long");
                    int want = n < 0 ? buf.Length : (int)Math.Min(buf.Length, n);
                    int r = s.Read(buf, 0, want);
                    if (r <= 0) return n < 0;   // end of stream is fine only when the length is unknown
                    answer.Write(buf, 0, r); got += r; if (n > 0) n -= r;
                    if (progress != null) progress(got);
                }
                return true;
            };
            if (chunked)
            {
                while (true)
                {
                    string sz = ReadLine(s);
                    if (sz == null) throw new EndOfStreamException("chunk header");
                    int semi = sz.IndexOf(';'); if (semi >= 0) sz = sz.Substring(0, semi);
                    long n = Convert.ToInt64(sz.Trim(), 16);
                    if (n == 0) { while (!string.IsNullOrEmpty(ReadLine(s))) { } break; }
                    if (!copy(n)) throw new EndOfStreamException("chunk body");
                    ReadLine(s);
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
                    rep.Status = Exchange(method, path, hdr, req, ans, maxSeconds, null);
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
                    return Exchange("POST", path, new Dictionary<string, string> { { "Content-Type", "application/json" } }, req, f, maxSeconds, progress);
            }
            catch (Exception e) { Log.Detail("download failed: " + e.Message); return 0; }
        }

        public int Upload(string path, Dictionary<string, string> headers, string file, int maxSeconds)
        {
            try
            {
                using (var f = File.OpenRead(file))
                using (var ans = new MemoryStream())
                    return Exchange("POST", path, headers, f, ans, maxSeconds, null);
            }
            catch (Exception e) { Log.Detail("upload failed: " + e.Message); return 0; }
        }
    }
}
