// LogPoller.cs - port of beta\log_poll.ps1: while THIS package's emulator runs, ask every ~30 s whether the organiser
// wants a live copy of the log; if so send a scrubbed copy (user / PC names replaced) and confirm it. Reads the log
// with full sharing, never changes a game file; every failure is silent. Off: user\beta\no_log_upload.txt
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
        readonly Pkg pkg; readonly IBetaApi api; readonly string pass;
        public event Action<string> Sent;
        public LogPoller(Pkg p, IBetaApi a, string passValue) { pkg = p; api = a; pass = passValue; }

        bool EmuRunning()
        {
            var root = pkg.Folder + "\\";
            foreach (var p in Process.GetProcessesByName("eglantine-netpatch"))
            {
                try { if (p.MainModule.FileName.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return true; } catch { }
            }
            return false;
        }

        public void Run(CancellationToken stop)
        {
            if (File.Exists(pkg.P("user", "beta", "no_log_upload.txt")) || string.IsNullOrEmpty(pass)) return;
            var deadline = DateTime.Now.AddMinutes(3);
            while (!EmuRunning() && DateTime.Now < deadline && !stop.IsCancellationRequested) stop.WaitHandle.WaitOne(5000);
            string lastId = null; var retryAt = DateTime.Now;
            while (EmuRunning() && !stop.IsCancellationRequested)
            {
                if (DateTime.Now >= retryAt)
                {
                    var r = api.Post("/logs/poll", new Dictionary<string, object> { { "pass", pass } }, 20);
                    var id = J.Str(r.Json, "id");
                    if (r.Status == 200 && J.Bool(r.Json, "wanted") && id != null && id != lastId)
                    {
                        if (SendCopy(true) && api.Post("/logs/ack", new Dictionary<string, object> { { "pass", pass }, { "id", id } }, 20).Status == 200)
                        { lastId = id; var h = Sent; if (h != null) h("The organiser asked for a copy of your log - sent (the game keeps running)."); }
                        else retryAt = DateTime.Now.AddMinutes(5);
                    }
                }
                stop.WaitHandle.WaitOne(30000);
            }
        }

        public static string Scrub(string t)
        {
            if (string.IsNullOrEmpty(t)) return t;
            var prof = Environment.GetEnvironmentVariable("USERPROFILE");
            if (!string.IsNullOrEmpty(prof)) t = t.Replace(prof, "C:\\Users\\USER").Replace(prof.Replace('\\', '/'), "C:/Users/USER");
            t = Regex.Replace(t, "(?i)([A-Z]:[\\\\/]+Users[\\\\/]+)[^\\\\/\"<>|:*?\\r\\n]+", "${1}USER");
            var u = Environment.UserName; if (u != null && u.Length >= 3) t = Regex.Replace(t, "(?i)(?<![A-Za-z0-9])" + Regex.Escape(u) + "(?![A-Za-z0-9])", "USER");
            var pc = Environment.MachineName; if (pc != null && pc.Length >= 3) t = Regex.Replace(t, "(?i)(?<![A-Za-z0-9])" + Regex.Escape(pc) + "(?![A-Za-z0-9])", "PC");
            return t;
        }

        static byte[] ReadShared(string path, long limit = 200L << 20)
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

        // after the game closed, ONLY when the player opted in (user\beta\log_upload_on.txt) - port of log_upload.ps1
        public static bool SessionUploadWanted(Pkg pkg)
        {
            return File.Exists(pkg.P("user", "beta", "log_upload_on.txt")) && !File.Exists(pkg.P("user", "beta", "no_log_upload.txt"));
        }
        public bool UploadSession()
        {
            if (string.IsNullOrEmpty(pass)) return false;
            Thread.Sleep(3000);                       // let the emulator finish writing its log
            return SendCopy(false);
        }

        bool SendCopy(bool live)
        {
            var work = Path.Combine(Path.GetTempPath(), "dusk_live_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            bool sent = false;
            try
            {
                var log = pkg.P("user", "log", "eden_log.txt");
                if (File.Exists(log))
                {
                    var bytes = Encoding.UTF8.GetBytes(Scrub(Encoding.UTF8.GetString(ReadShared(log))));
                    var gz = Path.Combine(work, live ? "eden_log_live.txt.gz" : "eden_log.txt.gz");
                    using (var fs = File.Create(gz)) using (var z = new GZipStream(fs, CompressionMode.Compress)) z.Write(bytes, 0, bytes.Length);
                    if (SendFile(gz, live ? "live" : "eden", !live)) sent = true;
                }
                var runs = pkg.P("user", "duskbloods_test", "runs");
                var run = Directory.Exists(runs) ? new DirectoryInfo(runs).GetDirectories().OrderByDescending(d => d.LastWriteTime).FirstOrDefault() : null;
                if (run != null && run.LastWriteTime > DateTime.Now.AddHours(-6))
                {
                    var copy = Path.Combine(work, run.Name);
                    foreach (var f in run.GetFiles("*", SearchOption.AllDirectories).Where(f => f.Length < 100L << 20))
                    {
                        var dst = Path.Combine(copy, f.FullName.Substring(run.FullName.Length).TrimStart('\\'));
                        Directory.CreateDirectory(Path.GetDirectoryName(dst));
                        try
                        {
                            var b = ReadShared(f.FullName);
                            if (Regex.IsMatch(f.Extension, "^\\.(txt|log|json|cmd|ini|csv|md)$", RegexOptions.IgnoreCase)) File.WriteAllText(dst, Scrub(Encoding.UTF8.GetString(b)));
                            else File.WriteAllBytes(dst, b);
                        }
                        catch { }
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
