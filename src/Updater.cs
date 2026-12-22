// Updater.cs - package updates (channel manifest), extra test-client channels, starter files, and the launcher's
// own update. Same rules as beta_signin.ps1 / starter_update.ps1: every file is checked by SHA-256 before it is put in
// place, nothing under user\ is ever written or deleted, a failure keeps the old file and the game still starts.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace DuskLauncher
{
    // Cryptographic RSA-SHA256 verification for update manifests (tools/sign_manifest.ps1).
    // The public key is embedded in the launcher; the corresponding private key stays offline.
    public static class ManifestSignature
    {
        // Offline-generated RSA-2048 public key (private key kept offline at C:\dusk\keys\manifest_private.xml).
        const string EmbeddedPublicKeyXml =
            "<RSAKeyValue><Modulus>" +
            "1xAdND54+5h+BczEMrBXHtmR3LX1IFeGmhpqsiABFyVW7Kg7QP54jP3TTzp9v8di" +
            "xR7eA81AJ0xbtFTTMEhp5llU73RK0Ii8dReokR00aV24+aOXWWwZBHrhLWZFtIlH" +
            "+ABbQgSdszmeEl6aroQQEE0QlGy5TgRh4wVcAuxwq+gN+qozwbNRBL7vtzwNdoPl" +
            "akTJrBvMU0FPAgLV5kyL0RIiYGsrR/uLo9a5bAeLwIHkB2O2y1/DHgyce++wGCYc" +
            "OCaa2O5yC+zvtNXwJU0+7cIcDUG3uY+3MHK53hSSlGY3OEwvhGZfhYvldgFKfgKt" +
            "K6ni7EL+8tqz+WzymdbDpQ==" +
            "</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";

#if DEBUG || SELFTEST
        public static string TestPublicKeyXml;
#endif

        static string ActivePublicKeyXml
        {
            get
            {
#if DEBUG || SELFTEST
                if (!string.IsNullOrEmpty(TestPublicKeyXml)) return TestPublicKeyXml;
#endif
                return EmbeddedPublicKeyXml;
            }
        }

        public static byte[] CanonicalPayload(Dictionary<string, object> manifest, string kind, string channel)
        {
            var sb = new StringBuilder();
            sb.Append("dusk-manifest-v1\n");
            sb.Append("kind:").Append(kind ?? "").Append('\n');
            if (kind == "channel" && !string.IsNullOrEmpty(channel))
                sb.Append("channel:").Append(channel).Append('\n');
            var files = J.Dict(manifest, "files");
            if (files != null)
            {
                foreach (var k in files.Keys.OrderBy(x => x, StringComparer.Ordinal))
                {
                    var meta = files[k] as Dictionary<string, object>;
                    if (meta == null) continue;
                    var sha = (J.Str(meta, "sha256") ?? "").ToLowerInvariant();
                    var sz = J.Long(meta, "size");
                    sb.Append("file:").Append(k).Append(':').Append(sha).Append(':').Append(sz).Append('\n');
                }
            }
            var removed = J.List(manifest, "removed").Select(Convert.ToString).OrderBy(x => x, StringComparer.Ordinal);
            foreach (var r in removed) sb.Append("removed:").Append(r).Append('\n');
            if (kind == "starter")
            {
                var always = J.List(manifest, "always").Select(Convert.ToString).OrderBy(x => x, StringComparer.Ordinal);
                foreach (var a in always) sb.Append("always:").Append(a).Append('\n');
            }
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        public static bool Verify(Dictionary<string, object> manifest, string kind, string channel)
        {
            if (manifest == null) return false;
            var sigB64 = J.Str(manifest, "signature");
            if (string.IsNullOrWhiteSpace(sigB64)) return false;
            try
            {
                var sig = Convert.FromBase64String(sigB64);
                var payload = CanonicalPayload(manifest, kind, channel);
                using (var rsa = new RSACryptoServiceProvider())
                {
                    rsa.PersistKeyInCsp = false;
                    rsa.FromXmlString(ActivePublicKeyXml);
                    using (var sha = SHA256.Create())
                        return rsa.VerifyData(payload, sha, sig);
                }
            }
            catch { return false; }
        }
    }

    public sealed class Updater
    {
        public const int MaxManifestFiles = 2000;
        public const int MaxRemovedFiles = 2000;
        public const long MaxUpdateFileBytes = 2L * 1024 * 1024 * 1024;
        public const long MaxTotalUpdateBytes = 8L * 1024 * 1024 * 1024;

        readonly Pkg pkg;
        readonly IBetaApi api;
        public event Action<string, double> Progress;   // what, 0..1 (-1 = unknown)
        public Updater(Pkg p, IBetaApi a) { pkg = p; api = a; }
        // why the normal client's last update did not finish, in words for the player; null = it finished
        public string LastError { get; private set; }

        // the reason inside a failed answer: no answer at all, the server's own words, or the bare number
        public static string Why(ApiReply r)
        {
            if (r == null || r.Status == 0) return "The server did not answer. Check your internet connection.";
            var e = J.Str(r.Json, "error");
            return "The server said: " + (string.IsNullOrEmpty(e) ? "error " + r.Status : e) + ".";
        }
        bool Fail(string sub, string what, string why)
        {
            Log.Info(what + " update did not finish. " + why);
            if (sub == null) LastError = why;
            return false;
        }

        // files that are running while this runs: written as <file>.new and swapped in later
        // the launcher itself is compared with / updated beside the RUNNING exe, wherever it sits (package folder, or
        // the top level above game\ in the new starter layout)
        static bool IsLauncher(string rel) { return rel.Equals(SelfUpdate.ExeName, StringComparison.OrdinalIgnoreCase); }

        bool RunningFile(string rel, string canonicalDest)
        {
            if (rel.Equals("PLAY-BETA.cmd", StringComparison.OrdinalIgnoreCase)
                || rel.Equals(SelfUpdate.ExeName, StringComparison.OrdinalIgnoreCase)) return true;
            if (!string.IsNullOrEmpty(canonicalDest))
            {
                var full = Path.GetFullPath(canonicalDest);
                if (full.Equals(Path.GetFullPath(pkg.P("PLAY-BETA.cmd")), StringComparison.OrdinalIgnoreCase)) return true;
                if (full.Equals(Path.GetFullPath(SelfUpdate.ExePath), StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        bool IsInsideUserDir(string canonicalDest)
        {
            var userRoot = Path.GetFullPath(pkg.User).TrimEnd('\\');
            var full = Path.GetFullPath(canonicalDest).TrimEnd('\\');
            return full.Equals(userRoot, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(userRoot + "\\", StringComparison.OrdinalIgnoreCase);
        }

        sealed class Todo { public string Rel, Local, RootDir, Sha; public long Size; }

        // $Sub = null: this package's own channel (beta\channel.txt). $Sub = "v42": that channel into <package>\v42 only.
        public bool UpdateChannel(string pass, string sub = null)
        {
            string channel, baseDir = pkg.Folder, what = "Package";
            if (sub == null) LastError = null;
            if (sub != null)
            {
                if (!Regex.IsMatch(sub, "^[a-z0-9]{1,16}$")) return false;
                channel = sub; baseDir = pkg.P(sub); what = "Test client " + sub;
            }
            else
            {
                channel = pkg.ReadLine1("beta", "channel.txt");
                if (string.IsNullOrEmpty(channel)) return true;
            }
            var m = api.Post("/update/manifest", new Dictionary<string, object> { { "pass", pass }, { "channel", channel } });
            if (!m.Ok) return Fail(sub, what, Why(m));
            if (!ManifestSignature.Verify(m.Json, "channel", channel))
            {
                return Fail(sub, what, "The file list from the server is not signed correctly, so nothing was downloaded.");
            }
            var files = J.Dict(m.Json, "files") ?? new Dictionary<string, object>();
            if (files.Count > MaxManifestFiles) return Fail(sub, what, "The file list from the server is too long, so nothing was downloaded.");
            var todo = new List<Todo>();
            long plannedBytes = 0;
            var launcherDir = Path.GetDirectoryName(Path.GetFullPath(SelfUpdate.ExePath));
            foreach (var kv in files)
            {
                var rel = kv.Key; var meta = kv.Value as Dictionary<string, object>;
                if (meta == null || !Files.SafeRel(rel)) continue;
                if (Files.IsProtectedTrustFile(rel)) { Log.Detail("  refused protected trust file in manifest: " + rel); continue; }
                var sha = (J.Str(meta, "sha256") ?? "").ToLowerInvariant();
                if (!Regex.IsMatch(sha, "^[0-9a-f]{64}$")) continue;
                long size = J.Long(meta, "size");
                if (size < 0 || size > MaxUpdateFileBytes) { Log.Detail("  refused file with invalid size: " + rel); continue; }
                bool isLauncher = sub == null && IsLauncher(rel);
                var rootDir = isLauncher ? launcherDir : baseDir;
                var local = isLauncher ? Path.GetFullPath(SelfUpdate.ExePath) : Path.GetFullPath(Path.Combine(baseDir, rel.Replace('/', '\\')));
                if (Files.IsProtectedTrustFile(local) || IsInsideUserDir(local)) continue;
                if (!Files.ValidatePathNoReparse(rootDir, local)) { Log.Detail("  refused unsafe or junction path: " + rel); continue; }
                if (sub == null && RunningFile(rel, local) && File.Exists(local + ".new"))
                {
                    var nwPath = local + ".new";
                    if (!Files.ValidatePathNoReparse(rootDir, nwPath)) continue;
                    local = nwPath;
                    if (isLauncher && Files.Sha256(nwPath) == sha && !File.Exists(nwPath + ".manifest"))
                        SelfUpdate.SaveManifestProof(nwPath, "channel", channel, m.Json);
                }
                if (Files.Sha256(local) != sha)
                {
                    if (size > MaxTotalUpdateBytes - plannedBytes) return Fail(sub, what, "The update is larger than allowed, so nothing was downloaded.");
                    plannedBytes += size;
                    todo.Add(new Todo { Rel = rel, Local = local, RootDir = rootDir, Sha = sha, Size = size });
                }
            }
            if (sub != null)
            {
                if (!Files.ValidatePathNoReparse(pkg.Folder, baseDir)) { Log.Info(what + " update refused: target folder is a junction."); return false; }
                Directory.CreateDirectory(baseDir);
                var cfPath = Path.Combine(baseDir, "channel_files.txt");
                if (!Files.ValidatePathNoReparse(baseDir, cfPath)) return false;
                File.WriteAllLines(cfPath, files.Keys.Where(Files.SafeRel).ToArray());
            }
            if (todo.Count == 0)
            {
                RemoveDropped(m.Json, baseDir);
                Log.Info(sub != null ? what + " is up to date." : "Package is up to date (release " + pkg.Release + ").");
                return true;
            }
            long total = Math.Max(1, todo.Sum(t => t.Size)), done = 0;
            Log.Info(string.Format("{0}: updating {1} file(s), {2:0.0} MB...", what, todo.Count, total / 1048576.0));
            int failed = 0;
            string firstWhy = null;
            foreach (var t in todo)
            {
                var target = t.Local;
                if (sub == null && RunningFile(t.Rel, target) && !target.EndsWith(".new", StringComparison.OrdinalIgnoreCase)) target += ".new";
                var part = target + ".download";
                if (!Files.ValidatePathNoReparse(t.RootDir, target) || !Files.ValidatePathNoReparse(t.RootDir, part)
                    || Files.IsProtectedTrustFile(target) || IsInsideUserDir(target))
                {
                    failed++;
                    firstWhy = firstWhy ?? t.Rel + ": the target folder is a link";
                    Log.Info("  refused unsafe update target: " + t.Rel);
                    continue;
                }
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    if (!Files.ValidatePathNoReparse(t.RootDir, target)) throw new UnauthorizedAccessException("the target folder is a link");
                    long before = done;
                    int code = api.Download("/update/file", new Dictionary<string, object> { { "pass", pass }, { "channel", channel }, { "path", t.Rel } },
                                            part, 900, got => { var h = Progress; if (h != null) h(what + ": " + t.Rel, (before + got) / (double)total); });
                    var partInfo = new FileInfo(part);
                    if (code == 200 && partInfo.Exists && partInfo.Length <= MaxUpdateFileBytes && (t.Size == 0 || partInfo.Length == t.Size) && Files.Sha256(part) == t.Sha)
                    {
                        if (!Files.ValidatePathNoReparse(t.RootDir, target)) throw new UnauthorizedAccessException("Target path became a reparse point");
                        Files.PutInPlace(part, target);
                        if (sub == null && IsLauncher(t.Rel))
                            SelfUpdate.SaveManifestProof(target, "channel", channel, m.Json);
                        Log.Detail("  updated " + t.Rel);
                    }
                    else
                    {
                        failed++;
                        var why = code == 0 ? "the connection was lost" : code != 200 ? "the server answered " + code : "the download was incomplete or damaged";
                        firstWhy = firstWhy ?? t.Rel + ": " + why;
                        Log.Info("  could not update " + t.Rel + ": " + why);
                    }
                }
                catch (Exception e) { failed++; firstWhy = firstWhy ?? t.Rel + ": " + e.Message; Log.Info("  could not update " + t.Rel + ": " + e.Message); }
                finally { try { if (File.Exists(part) && !Files.IsReparsePoint(part)) File.Delete(part); } catch { } }
                done += t.Size;
            }
            if (failed == 0)
            {
                RemoveDropped(m.Json, baseDir);
                Log.Info(sub != null ? what + ": update done." : "Update done: package release " + pkg.Release + ".");
                return true;
            }
            return Fail(sub, what, failed + " of " + todo.Count + " file(s) did not download (" + firstWhy + ").");
        }

        // manifest "removed": deleted here, never anything under user\, never trust files, never the running files, never through junctions
        void RemoveDropped(Dictionary<string, object> reply, string baseDir)
        {
            var removed = J.List(reply, "removed");
            if (removed.Count == 0 || removed.Count > MaxRemovedFiles) return;
            if (File.Exists(SelfUpdate.ExePath + ".new")) return;
            int gone = 0;
            var canonBase = Path.GetFullPath(baseDir).TrimEnd('\\');
            foreach (var o in removed)
            {
                var rel = Convert.ToString(o);
                if (!Files.SafeRel(rel) || Files.IsProtectedTrustFile(rel) || rel.Equals("beta/beta_signin.ps1", StringComparison.OrdinalIgnoreCase)) continue;
                var local = Path.GetFullPath(Path.Combine(canonBase, rel.Replace('/', '\\')));
                if (RunningFile(rel, local) || Files.IsProtectedTrustFile(local) || IsInsideUserDir(local)) continue;
                if (!Files.ValidatePathNoReparse(canonBase, local)) continue;
                if (!File.Exists(local)) continue;
                try { File.Delete(local); gone++; } catch { }
                var dir = Path.GetDirectoryName(local);
                while (dir != null && dir.Length > canonBase.Length && Files.ValidatePathNoReparse(canonBase, dir) && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                { try { Directory.Delete(dir); } catch { break; } dir = Path.GetDirectoryName(dir); }
            }
            if (gone > 0) Log.Info("Removed " + gone + " file(s) this package no longer uses.");
        }

        public void UpdateExtraClients(string pass, IEnumerable<string> channels)
        {
            foreach (var n in channels.Select(c => c.Trim().ToLowerInvariant()).Where(c => Regex.IsMatch(c, "^v[0-9]{1,4}$")).Distinct())
            {
                try { UpdateChannel(pass, n); }
                catch (Exception e) { Log.Info("Test client " + n + ": update failed (" + e.Message + ") - the normal client is not affected."); }
            }
        }

        // ---- starter files (no pass): fixed allowlist; NEVER includes beta_ca.pem / ca.der or other trust-root files ----
        // The old script starter (PLAY-BETA.cmd, beta_signin.ps1, starter_update.ps1) and its README are not taken any more.
        static readonly string[] StarterAllowed = { "beta/channel.txt", "beta/relays.txt", SelfUpdate.ExeName };
        public void UpdateStarter()
        {
            var m = api.Post("/starter/manifest", new Dictionary<string, object>());
            if (!m.Ok || J.Dict(m.Json, "files") == null) { Log.Detail("Starter update skipped. " + Why(m)); return; }
            if (!ManifestSignature.Verify(m.Json, "starter", null))
            {
                Log.Info("Starter update refused: manifest signature is missing or invalid.");
                return;
            }
            var files = J.Dict(m.Json, "files");
            if (files.Count > MaxManifestFiles) return;
            bool hasPass = File.Exists(pkg.PassFile);
            var always = J.List(m.Json, "always").Select(Convert.ToString).ToList();
            if (always.Count == 0) always = new List<string> { "beta/relays.txt" };
            var launcherDir = Path.GetDirectoryName(Path.GetFullPath(SelfUpdate.ExePath));
            int done = 0, failed = 0;
            foreach (var kv in files)
            {
                var rel = kv.Key; var meta = kv.Value as Dictionary<string, object>;
                if (meta == null || !Files.SafeRel(rel) || !StarterAllowed.Contains(rel) || Files.IsProtectedTrustFile(rel)) continue;
                if (hasPass && !always.Contains(rel)) continue;
                var sha = (J.Str(meta, "sha256") ?? "").ToLowerInvariant();
                if (!Regex.IsMatch(sha, "^[0-9a-f]{64}$")) continue;
                long size = J.Long(meta, "size");
                if (size < 0 || size > MaxUpdateFileBytes) continue;
                bool isLauncher = IsLauncher(rel);
                var rootDir = isLauncher ? launcherDir : pkg.Folder;
                var local = isLauncher ? Path.GetFullPath(SelfUpdate.ExePath) : Path.GetFullPath(pkg.P(rel.Replace('/', '\\')));
                if (Files.IsProtectedTrustFile(local) || IsInsideUserDir(local)) continue;
                var target = RunningFile(rel, local) ? local + ".new" : local;
                var part = target + ".download";
                if (!Files.ValidatePathNoReparse(rootDir, local) || !Files.ValidatePathNoReparse(rootDir, target) || !Files.ValidatePathNoReparse(rootDir, part)) continue;
                if (Files.Sha256(local) == sha || Files.Sha256(target) == sha)
                {
                    if (isLauncher && Files.Sha256(target) == sha && !File.Exists(target + ".manifest"))
                        SelfUpdate.SaveManifestProof(target, "starter", null, m.Json);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                if (!Files.ValidatePathNoReparse(rootDir, target)) { failed++; continue; }
                try
                {
                    int code = api.Download("/starter/file", new Dictionary<string, object> { { "path", rel } }, part, 60);
                    var partInfo = new FileInfo(part);
                    if (code == 200 && partInfo.Exists && (size == 0 || partInfo.Length == size) && Files.Sha256(part) == sha)
                    {
                        if (!Files.ValidatePathNoReparse(rootDir, target)) throw new UnauthorizedAccessException("Target path became a reparse point");
                        Files.PutInPlace(part, target);
                        if (isLauncher) SelfUpdate.SaveManifestProof(target, "starter", null, m.Json);
                        done++;
                    }
                    else failed++;
                }
                catch { failed++; }
                finally { try { if (File.Exists(part) && !Files.IsReparsePoint(part)) File.Delete(part); } catch { } }
            }
            if (done + failed > 0) Log.Detail("Starter updated: " + done + " file(s)" + (failed > 0 ? ", " + failed + " not" : ""));
        }
    }

    // The launcher's own update: a running exe cannot be overwritten, but it CAN be renamed. The checked download waits
    // as Duskbloods.exe.new; Apply() renames the running exe to .old, moves .new in, starts it and quits. The next start
    // deletes .old. If the new exe fails to start, the old one is put back.
    public static class SelfUpdate
    {
        public const string ExeName = "Duskbloods.exe";
        public static string Self { get { return Process.GetCurrentProcess().MainModule.FileName; } }
        static string exePath;
        public static string ExePath { get { return exePath ?? (exePath = Self); } set { exePath = value; } }   // tests set it

        public static void CleanupOld()
        {
            var old = Self + ".old";
            for (int i = 0; i < 5 && File.Exists(old); i++) { try { if (!Files.IsReparsePoint(old)) File.Delete(old); } catch { System.Threading.Thread.Sleep(300); } }
            var staleProof = Self + ".new.manifest";
            if (!File.Exists(Self + ".new") && File.Exists(staleProof))
                try { if (!Files.IsReparsePoint(staleProof)) File.Delete(staleProof); } catch { }
        }

        public static bool Pending { get { return File.Exists(Self + ".new"); } }

        static void DeleteProof(string candidatePath)
        {
            var p = candidatePath + ".manifest";
            try { if (File.Exists(p) && !Files.IsReparsePoint(p)) File.Delete(p); } catch { }
        }

        // Persist the offline RSA-2048 signed manifest beside Duskbloods.exe.new so SelfUpdate.Apply()
        // can cryptographically verify unsigned launcher updates without relying on Windows Authenticode.
        public static void SaveManifestProof(string candidatePath, string kind, string channel, Dictionary<string, object> manifest)
        {
            if (string.IsNullOrEmpty(candidatePath) || manifest == null) return;
            try
            {
                var full = Path.GetFullPath(candidatePath);
                var dir = Path.GetDirectoryName(full);
                var proof = full + ".manifest";
                var tmp = proof + ".tmp";
                if (!Files.ValidatePathNoReparse(dir, proof) || !Files.ValidatePathNoReparse(dir, tmp)) return;
                var payload = J.Write(new Dictionary<string, object>
                {
                    { "kind", kind ?? "" },
                    { "channel", channel ?? "" },
                    { "manifest", manifest }
                });
                File.WriteAllText(tmp, payload, new UTF8Encoding(false));
                Files.PutInPlace(tmp, proof);
            }
            catch { }
        }

        public static bool VerifyManifestProof(string candidatePath)
        {
            try
            {
                if (string.IsNullOrEmpty(candidatePath) || !File.Exists(candidatePath)) return false;
                var full = Path.GetFullPath(candidatePath);
                var dir = Path.GetDirectoryName(full);
                var proof = full + ".manifest";
                if (!File.Exists(proof) || !Files.ValidatePathNoReparse(dir, proof)) return false;
                var fi = new FileInfo(proof);
                if (fi.Length <= 0 || fi.Length > 2 * 1024 * 1024) return false;
                var doc = J.TryRead(File.ReadAllText(proof, Encoding.UTF8));
                if (doc == null) return false;
                var kind = J.Str(doc, "kind");
                var channel = J.Str(doc, "channel");
                var manifest = J.Dict(doc, "manifest");
                if (kind != "channel" && kind != "starter") return false;
                if (!ManifestSignature.Verify(manifest, kind, kind == "channel" ? channel : null)) return false;
                var files = J.Dict(manifest, "files");
                if (files == null) return false;
                Dictionary<string, object> meta = null;
                foreach (var kv in files)
                {
                    if (kv.Key.Equals(ExeName, StringComparison.OrdinalIgnoreCase))
                    {
                        meta = kv.Value as Dictionary<string, object>;
                        break;
                    }
                }
                if (meta == null) return false;
                var sha = (J.Str(meta, "sha256") ?? "").ToLowerInvariant();
                if (!Regex.IsMatch(sha, "^[0-9a-f]{64}$")) return false;
                long size = J.Long(meta, "size");
                if (size < 0 || size > Updater.MaxUpdateFileBytes) return false;
                var candInfo = new FileInfo(full);
                if (!candInfo.Exists || candInfo.Length > Updater.MaxUpdateFileBytes) return false;
                if (size > 0 && candInfo.Length != size) return false;
                return Files.Sha256(full) == sha;
            }
            catch { return false; }
        }

        public static bool VerifyCandidate(string running, string candidate)
        {
            if (Signature.VerifyUpdateCandidate(running, candidate)) return true;
            if (Signature.PinnedSignerPublicKeySha256.Length > 0) return false;
            if (Signature.Valid(running)) return false;
            return VerifyManifestProof(candidate);
        }

        public static bool Apply(string[] args)
        {
            var self = Path.GetFullPath(Self);
            var dir = Path.GetDirectoryName(self);
            var nw = self + ".new";
            var old = self + ".old";
            if (!File.Exists(nw)) return false;
            if (!Files.ValidatePathNoReparse(dir, nw) || !Files.ValidatePathNoReparse(dir, old))
            {
                Log.Info("Launcher update refused: unsafe path or reparse point.");
                try { if (!Files.IsReparsePoint(nw)) File.Delete(nw); } catch { }
                DeleteProof(nw);
                return false;
            }
            if (!VerifyCandidate(self, nw))
            {
                Log.Info("Launcher update refused: signature missing, invalid, or untrusted signer.");
                try { File.Delete(nw); } catch { }
                DeleteProof(nw);
                return false;
            }
            // never go back to an older launcher, and REJECT missing or unreadable version metadata
            try
            {
                var newVerStr = FileVersionInfo.GetVersionInfo(nw).FileVersion;
                var selfVerStr = FileVersionInfo.GetVersionInfo(self).FileVersion;
                Version vNew, vSelf;
                if (string.IsNullOrWhiteSpace(newVerStr) || string.IsNullOrWhiteSpace(selfVerStr)
                    || !Version.TryParse(newVerStr, out vNew) || !Version.TryParse(selfVerStr, out vSelf))
                {
                    Log.Info("Launcher update refused: missing or unreadable version metadata.");
                    try { File.Delete(nw); } catch { }
                    DeleteProof(nw);
                    return false;
                }
                if (vNew <= vSelf)
                {
                    Log.Detail("Launcher update skipped: " + vNew + " is not newer than " + vSelf + ".");
                    try { File.Delete(nw); } catch { }
                    DeleteProof(nw);
                    return false;
                }
            }
            catch (Exception e)
            {
                Log.Info("Launcher update refused: could not read version metadata (" + e.Message + ").");
                try { File.Delete(nw); } catch { }
                DeleteProof(nw);
                return false;
            }
            try
            {
                if (File.Exists(old)) File.Delete(old);
                File.Move(self, old);
                File.Move(nw, self);
                DeleteProof(nw);
                var a = string.Join(" ", args.Where(x => x != "--after-update").Select(x => "\"" + x.Replace("\"", "") + "\"")) + " --after-update";
                Process.Start(new ProcessStartInfo(self, a) { UseShellExecute = false, WorkingDirectory = dir });
                return true;
            }
            catch (Exception e)
            {
                Log.Info("Launcher update could not be applied (" + e.Message + ") - keeping this version.");
                try { if (!File.Exists(self) && File.Exists(old)) File.Move(old, self); } catch { }
                return false;
            }
        }
    }
}
