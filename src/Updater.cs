// Updater.cs - package updates (channel manifest), extra test-client channels, starter files, and the launcher's
// own update. Same rules as beta_signin.ps1 / starter_update.ps1: every file is checked by SHA-256 before it is put in
// place, nothing under user\ is ever written or deleted, a failure keeps the old file and the game still starts.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace DuskLauncher
{
    public sealed class Updater
    {
        readonly Pkg pkg;
        readonly IBetaApi api;
        public event Action<string, double> Progress;   // what, 0..1 (-1 = unknown)
        public Updater(Pkg p, IBetaApi a) { pkg = p; api = a; }

        // files that are running while this runs: written as <file>.new and swapped in later
        // the launcher itself is compared with / updated beside the RUNNING exe, wherever it sits (package folder, or
        // the top level above game\ in the new starter layout)
        static bool IsLauncher(string rel) { return rel.Equals(SelfUpdate.ExeName, StringComparison.OrdinalIgnoreCase); }

        static bool RunningFile(string rel)
        {
            return rel.Equals("PLAY-BETA.cmd", StringComparison.OrdinalIgnoreCase)
                || rel.Equals(SelfUpdate.ExeName, StringComparison.OrdinalIgnoreCase);
        }

        sealed class Todo { public string Rel, Local, Sha; public long Size; }

        // $Sub = null: this package's own channel (beta\channel.txt). $Sub = "v42": that channel into <package>\v42 only.
        public bool UpdateChannel(string pass, string sub = null)
        {
            string channel, baseDir = pkg.Folder, what = "Package";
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
            if (!m.Ok) { Log.Info(what + " update check: no answer from the server - starting with the files you have."); return false; }
            var files = J.Dict(m.Json, "files") ?? new Dictionary<string, object>();
            var todo = new List<Todo>();
            foreach (var kv in files)
            {
                var rel = kv.Key; var meta = kv.Value as Dictionary<string, object>;
                if (meta == null || !Files.SafeRel(rel)) continue;
                var sha = (J.Str(meta, "sha256") ?? "").ToLowerInvariant();
                if (!Regex.IsMatch(sha, "^[0-9a-f]{64}$")) continue;
                var local = sub == null && IsLauncher(rel) ? SelfUpdate.ExePath : Path.Combine(baseDir, rel.Replace('/', '\\'));
                if (sub == null && RunningFile(rel) && File.Exists(local + ".new")) local += ".new";
                if (Files.Sha256(local) != sha) todo.Add(new Todo { Rel = rel, Local = local, Sha = sha, Size = J.Long(meta, "size") });
            }
            if (sub != null)
            {
                Directory.CreateDirectory(baseDir);
                File.WriteAllLines(Path.Combine(baseDir, "channel_files.txt"), files.Keys.ToArray());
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
            foreach (var t in todo)
            {
                var target = t.Local;
                if (sub == null && RunningFile(t.Rel) && !target.EndsWith(".new")) target += ".new";
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                var part = target + ".download";
                try
                {
                    long before = done;
                    int code = api.Download("/update/file", new Dictionary<string, object> { { "pass", pass }, { "channel", channel }, { "path", t.Rel } },
                                            part, 900, got => { var h = Progress; if (h != null) h(what + ": " + t.Rel, (before + got) / (double)total); });
                    if (code == 200 && Files.Sha256(part) == t.Sha) { Files.PutInPlace(part, target); Log.Detail("  updated " + t.Rel); }
                    else { failed++; Log.Info("  could not update " + t.Rel + " (answer " + code + ") - keeping the old one"); }
                }
                catch (Exception e) { failed++; Log.Info("  could not update " + t.Rel + ": " + e.Message); }
                finally { try { File.Delete(part); } catch { } }
                done += t.Size;
            }
            if (failed == 0)
            {
                RemoveDropped(m.Json, baseDir);
                Log.Info(sub != null ? what + ": update done." : "Update done: package release " + pkg.Release + ".");
                return true;
            }
            Log.Info(failed + " file(s) not updated; they are tried again on the next start.");
            return false;
        }

        // manifest "removed": deleted here, never anything under user\, never the running files, never the sign-in
        void RemoveDropped(Dictionary<string, object> reply, string baseDir)
        {
            var removed = J.List(reply, "removed");
            if (removed.Count == 0) return;
            if (File.Exists(pkg.P("PLAY-BETA.cmd.new")) || File.Exists(SelfUpdate.ExePath + ".new")) return;
            int gone = 0;
            foreach (var o in removed)
            {
                var rel = Convert.ToString(o);
                if (!Files.SafeRel(rel) || RunningFile(rel) || rel.Equals("beta/beta_signin.ps1", StringComparison.OrdinalIgnoreCase)) continue;
                var local = Path.Combine(baseDir, rel.Replace('/', '\\'));
                if (!File.Exists(local)) continue;
                try { File.Delete(local); gone++; } catch { }
                var dir = Path.GetDirectoryName(local);
                while (dir != null && dir.Length > baseDir.Length && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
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

        // ---- starter files (no pass): same fixed list as starter_update.ps1 + the GUI launcher itself ----
        static readonly string[] StarterAllowed = { "PLAY-BETA.cmd", "README.txt", "beta/beta_signin.ps1", "beta/beta_ca.pem", "beta/ca.der",
                                                    "beta/channel.txt", "beta/relays.txt", "beta/starter_update.ps1", SelfUpdate.ExeName };
        public void UpdateStarter()
        {
            var m = api.Post("/starter/manifest", new Dictionary<string, object>());
            if (!m.Ok || J.Dict(m.Json, "files") == null) { Log.Detail("Starter update: no answer from the beta server - starting with the files you have."); return; }
            bool hasPass = File.Exists(pkg.PassFile);
            var always = J.List(m.Json, "always").Select(Convert.ToString).ToList();
            if (always.Count == 0) always = new List<string> { "beta/relays.txt", "beta/starter_update.ps1" };
            int done = 0, failed = 0;
            foreach (var kv in J.Dict(m.Json, "files"))
            {
                var rel = kv.Key; var meta = kv.Value as Dictionary<string, object>;
                if (meta == null || !StarterAllowed.Contains(rel)) continue;
                if (hasPass && !always.Contains(rel)) continue;
                var sha = (J.Str(meta, "sha256") ?? "").ToLowerInvariant();
                if (!Regex.IsMatch(sha, "^[0-9a-f]{64}$")) continue;
                var local = IsLauncher(rel) ? SelfUpdate.ExePath : pkg.P(rel.Replace('/', '\\'));
                var target = RunningFile(rel) ? local + ".new" : local;
                if (Files.Sha256(local) == sha || Files.Sha256(target) == sha) continue;
                // beta_ca.pem: the CA pinned for THIS run stays in memory (BetaHttps read it at start); the new one is used next start
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                var part = target + ".download";
                try
                {
                    int code = api.Download("/starter/file", new Dictionary<string, object> { { "path", rel } }, part, 60);
                    if (code == 200 && Files.Sha256(part) == sha) { Files.PutInPlace(part, target); done++; } else failed++;
                }
                catch { failed++; }
                finally { try { File.Delete(part); } catch { } }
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
            for (int i = 0; i < 5 && File.Exists(old); i++) { try { File.Delete(old); } catch { System.Threading.Thread.Sleep(300); } }
        }

        public static bool Pending { get { return File.Exists(Self + ".new"); } }

        public static bool Apply(string[] args)
        {
            var self = Self; var nw = self + ".new"; var old = self + ".old";
            if (!File.Exists(nw)) return false;
            if (!Signature.SameSignerOrUnsigned(self, nw)) { Log.Info("Launcher update refused: its signature does not match."); File.Delete(nw); return false; }
            // never go back to an older launcher (e.g. a test build newer than the channel's copy)
            try
            {
                var vNew = new Version(FileVersionInfo.GetVersionInfo(nw).FileVersion);
                var vSelf = new Version(FileVersionInfo.GetVersionInfo(self).FileVersion);
                if (vNew <= vSelf) { Log.Detail("Launcher update skipped: " + vNew + " is not newer than " + vSelf + "."); File.Delete(nw); return false; }
            }
            catch { }
            try
            {
                if (File.Exists(old)) File.Delete(old);
                File.Move(self, old);
                File.Move(nw, self);
                var a = string.Join(" ", args.Where(x => x != "--after-update").Select(x => "\"" + x.Replace("\"", "") + "\"")) + " --after-update";
                Process.Start(new ProcessStartInfo(self, a) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(self) });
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
