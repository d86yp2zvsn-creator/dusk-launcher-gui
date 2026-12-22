// LogPoller.cs - OPT-IN diagnostic log collection (default OFF).
// Collects only an explicit allowlist of known text log filenames (never .dmp crash dumps), rejects symlinks/junctions,
// scrubs credentials/tokens/IPs/user/machine names, and supports player preview & confirmation before sending.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace DuskLauncher
{
    public sealed class LogPoller
    {
        // Explicit allowlist of known text log files inside the latest run folder (NEVER .dmp crash dumps or arbitrary files)
        public static readonly string[] AllowedRunLogRelPaths =
        {
            "two_instances.log",
            "server.log",
            "P1\\console.log",
            "P1\\emulator.log",
        };
        const long MaxSingleLogBytes = 20L << 20;   // 20 MB per log file

        readonly Pkg pkg; readonly IBetaApi api; readonly string pass; readonly string ztIp;
        public event Action<string> Sent;
        // Optional confirmation callback receiving the list of (fileName, scrubbedPreview) before uploading
        public Func<List<Tuple<string, string>>, bool> ConfirmUpload;

        public LogPoller(Pkg p, IBetaApi a, string passValue, string localZtIp = null)
        {
            pkg = p; api = a; pass = passValue; ztIp = localZtIp;
        }

        // Opt-in ONLY (default OFF): user\beta\log_upload_on.txt must exist and user\beta\no_log_upload.txt must not
        public static bool DiagnosticUploadEnabled(Pkg pkg)
        {
            return File.Exists(pkg.P("user", "beta", "log_upload_on.txt")) && !File.Exists(pkg.P("user", "beta", "no_log_upload.txt"));
        }

        public static void SetDiagnosticUploadEnabled(Pkg pkg, bool enabled)
        {
            Directory.CreateDirectory(pkg.UserBeta);
            var onFile = pkg.P("user", "beta", "log_upload_on.txt");
            var offFile = pkg.P("user", "beta", "no_log_upload.txt");
            if (enabled)
            {
                if (File.Exists(offFile) && !Files.IsReparsePoint(offFile)) File.Delete(offFile);
                if (!Files.IsReparsePoint(onFile)) File.WriteAllText(onFile, "opt-in\r\n");
            }
            else
            {
                if (File.Exists(onFile) && !Files.IsReparsePoint(onFile)) File.Delete(onFile);
            }
        }

        public static bool SessionUploadWanted(Pkg pkg)
        {
            return DiagnosticUploadEnabled(pkg);
        }

        bool EmuRunning()
        {
            var root = pkg.Folder + "\\";
            foreach (var procName in Pkg.EmulatorProcessNames)
            {
                foreach (var p in Process.GetProcessesByName(procName))
                {
                    try { if (p.MainModule.FileName.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return true; } catch { }
                }
            }
            return false;
        }

        public void Run(CancellationToken stop)
        {
            // Strictly opt-in: do nothing unless the player explicitly opted in
            if (!DiagnosticUploadEnabled(pkg) || string.IsNullOrEmpty(pass)) return;
            var deadline = DateTime.Now.AddMinutes(3);
            while (!EmuRunning() && DateTime.Now < deadline && !stop.IsCancellationRequested) stop.WaitHandle.WaitOne(5000);
            string lastId = null; var retryAt = DateTime.Now;
            while (EmuRunning() && !stop.IsCancellationRequested)
            {
                if (!DiagnosticUploadEnabled(pkg)) return;
                if (DateTime.Now >= retryAt)
                {
                    var r = api.Post("/logs/poll", new Dictionary<string, object> { { "pass", pass } }, 20);
                    var id = J.Str(r.Json, "id");
                    if (r.Status == 200 && J.Bool(r.Json, "wanted") && id != null && id != lastId)
                    {
                        if (SendCopy(true) && api.Post("/logs/ack", new Dictionary<string, object> { { "pass", pass }, { "id", id } }, 20).Status == 200)
                        { lastId = id; var h = Sent; if (h != null) h("Sent scrubbed diagnostic logs (opt-in enabled; crash dumps excluded)."); }
                        else retryAt = DateTime.Now.AddMinutes(5);
                    }
                }
                stop.WaitHandle.WaitOne(30000);
            }
        }

        public static string Scrub(string t, string pass = null, string ztIp = null)
        {
            if (string.IsNullOrEmpty(t)) return t;
            var prof = Environment.GetEnvironmentVariable("USERPROFILE");
            if (!string.IsNullOrEmpty(prof)) t = t.Replace(prof, "C:\\Users\\USER").Replace(prof.Replace('\\', '/'), "C:/Users/USER");
            t = Regex.Replace(t, "(?i)([A-Z]:[\\\\/]+Users[\\\\/]+)[^\\\\/\"<>|:*?\\r\\n]+", "${1}USER");
            var u = Environment.UserName; if (u != null && u.Length >= 3) t = Regex.Replace(t, "(?i)(?<![A-Za-z0-9])" + Regex.Escape(u) + "(?![A-Za-z0-9])", "USER");
            var pc = Environment.MachineName; if (pc != null && pc.Length >= 3) t = Regex.Replace(t, "(?i)(?<![A-Za-z0-9])" + Regex.Escape(pc) + "(?![A-Za-z0-9])", "PC");
            // Scrub explicit pass & local IP if provided
            if (!string.IsNullOrEmpty(pass) && pass.Length >= 4) t = t.Replace(pass, "<REDACTED_TOKEN>");
            if (!string.IsNullOrEmpty(ztIp) && ztIp.Length >= 7) t = t.Replace(ztIp, "<REDACTED_IP>");
            // Scrub auth headers, tokens, session keys, passes, and DUSK_ZT_IP / BIND_IP
            t = Regex.Replace(t, "(?i)(Authorization\\s*:\\s*)(?:Bearer|Basic|Token)?\\s*[^\\r\\n]+", "${1}<REDACTED>");
            t = Regex.Replace(t, "(?i)(X-Dusk-Pass\\s*:\\s*)[^\\r\\n\\s]+", "${1}<REDACTED>");
            t = Regex.Replace(t, "(?i)(\"pass\"\\s*:\\s*\")[^\"]*(\")", "${1}<REDACTED>${2}");
            t = Regex.Replace(t, "(?i)(EDEN_NX2_DUSK_TOKEN|DUSKPASS|SESSION[_-]?KEY|ACCESS[_-]?TOKEN|AUTH[_-]?TOKEN|REFRESH[_-]?TOKEN)(\\s*[:=]\\s*)[^\\s,;\"'\\r\\n]+", "${1}${2}<REDACTED>");
            t = Regex.Replace(t, "(?i)(DUSK_ZT_IP|EDEN_NX2_BIND_IP)(\\s*[:=]\\s*)[^\\s,;\"'\\r\\n]+", "${1}${2}<REDACTED_IP>");
            t = Regex.Replace(t, "(?i)(ZeroTier\\s+|\\(address\\s+)([0-9]{1,3}(?:\\.[0-9]{1,3}){3}|[0-9a-f:]{4,})", "${1}<REDACTED_IP>");
            return t;
        }

        static byte[] ReadShared(string path, long limit = MaxSingleLogBytes)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                long len = fs.Length;
                if (len > limit) { fs.Seek(len - limit, SeekOrigin.Begin); len = limit; }
                var buf = new byte[len]; int got = 0, n;
                while (got < len && (n = fs.Read(buf, got, (int)(len - got))) > 0) got += n;
                if (got < len) Array.Resize(ref buf, got);
                return buf;
            }
        }

        // Collect only allowlisted text log files (no reparse points, no .dmp crash dumps) and return scrubbed contents
        public static List<Tuple<string, string>> CollectScrubbedLogs(Pkg pkg, string pass, string ztIp, out string latestRunName)
        {
            latestRunName = null;
            var collected = new List<Tuple<string, string>>();
            var logRoot = pkg.P("user", "log");
            var edenLog = Path.Combine(logRoot, "eden_log.txt");
            if (Directory.Exists(logRoot) && File.Exists(edenLog) && Files.ValidatePathNoReparse(pkg.User, edenLog))
            {
                try
                {
                    var text = Scrub(Encoding.UTF8.GetString(ReadShared(edenLog)), pass, ztIp);
                    collected.Add(Tuple.Create("eden_log.txt", text));
                }
                catch { }
            }
            var runs = pkg.P("user", "duskbloods_test", "runs");
            if (Directory.Exists(runs) && Files.ValidatePathNoReparse(pkg.User, runs))
            {
                var run = new DirectoryInfo(runs).GetDirectories()
                    .Where(d => (d.Attributes & FileAttributes.ReparsePoint) == 0 && Files.ValidatePathNoReparse(runs, d.FullName))
                    .OrderByDescending(d => d.LastWriteTime)
                    .FirstOrDefault();
                if (run != null && run.LastWriteTime > DateTime.Now.AddHours(-6))
                {
                    latestRunName = run.Name;
                    foreach (var rel in AllowedRunLogRelPaths)
                    {
                        var full = Path.Combine(run.FullName, rel);
                        if (!File.Exists(full) || !Files.ValidatePathNoReparse(run.FullName, full)) continue;
                        var fi = new FileInfo(full);
                        if (fi.Length == 0 || fi.Length > MaxSingleLogBytes) continue;
                        try
                        {
                            var text = Scrub(Encoding.UTF8.GetString(ReadShared(full)), pass, ztIp);
                            collected.Add(Tuple.Create("run/" + rel.Replace('\\', '/'), text));
                        }
                        catch { }
                    }
                }
            }
            return collected;
        }

        // live copies: one try (the poller asks again later); session upload: one retry after 20 s unless refused (4xx)
        bool SendFile(string path, string kind, bool retry)
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length == 0 || fi.Length > 50L << 20) return false;
            var h = new Dictionary<string, string> { { "X-Dusk-Pass", pass }, { "X-Dusk-Kind", kind }, { "Content-Type", "application/octet-stream" } };
            for (int t = 0; t < (retry ? 2 : 1); t++)
            {
                int code = api.Upload("/logupload", h, path, 180);
                if (code == 200) return true;
                if (code >= 400 && code < 500) return false;
                if (retry && t == 0) Thread.Sleep(20000);
            }
            return false;
        }

        public bool UploadSession()
        {
            if (!DiagnosticUploadEnabled(pkg) || string.IsNullOrEmpty(pass)) return false;
            Thread.Sleep(3000);                       // let the emulator finish writing its log
            return SendCopy(false);
        }

        public bool SendCopy(bool live)
        {
            string runName;
            var items = CollectScrubbedLogs(pkg, pass, ztIp, out runName);
            if (items.Count == 0) return false;
            var confirm = ConfirmUpload;
            if (confirm != null && !confirm(items)) return false;

            var work = Path.Combine(Path.GetTempPath(), "dusk_live_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            bool sent = false;
            try
            {
                var edenItem = items.FirstOrDefault(x => x.Item1 == "eden_log.txt");
                if (edenItem != null)
                {
                    var bytes = Encoding.UTF8.GetBytes(edenItem.Item2);
                    var gz = Path.Combine(work, live ? "eden_log_live.txt.gz" : "eden_log.txt.gz");
                    using (var fs = File.Create(gz)) using (var z = new GZipStream(fs, CompressionMode.Compress)) z.Write(bytes, 0, bytes.Length);
                    if (SendFile(gz, live ? "live" : "eden", !live)) sent = true;
                }
                var runItems = items.Where(x => x.Item1.StartsWith("run/", StringComparison.Ordinal)).ToList();
                if (runItems.Count > 0 && !string.IsNullOrEmpty(runName))
                {
                    var copy = Path.Combine(work, runName);
                    foreach (var it in runItems)
                    {
                        var rel = it.Item1.Substring("run/".Length).Replace('/', '\\');
                        var dst = Path.Combine(copy, rel);
                        Directory.CreateDirectory(Path.GetDirectoryName(dst));
                        File.WriteAllText(dst, it.Item2, new UTF8Encoding(false));
                    }
                    var zip = Path.Combine(work, live ? "run_live.zip" : "run.zip");
                    if (Directory.Exists(copy)) { ZipFile.CreateFromDirectory(copy, zip, CompressionLevel.Optimal, false); if (SendFile(zip, live ? "liverun" : "run", !live)) sent = true; }
                }
            }
            catch { }
            finally { try { Directory.Delete(work, true); } catch { } }
            return sent;
        }
    }
}
