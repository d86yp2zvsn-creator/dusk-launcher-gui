// Util.cs - JSON helpers, the details log, package paths, file helpers.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Web.Script.Serialization;

namespace DuskLauncher
{
    public static class J
    {
        static readonly JavaScriptSerializer Ser = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
        public static string Write(object o) { return Ser.Serialize(o); }
        public static Dictionary<string, object> TryRead(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            try { return Ser.DeserializeObject(text) as Dictionary<string, object>; } catch { return null; }
        }
        public static object Get(Dictionary<string, object> d, string k) { object v; return d != null && d.TryGetValue(k, out v) ? v : null; }
        public static string Str(Dictionary<string, object> d, string k) { var v = Get(d, k); return v == null ? null : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture); }
        public static bool Bool(Dictionary<string, object> d, string k) { var v = Get(d, k); return v is bool && (bool)v; }
        public static int Int(Dictionary<string, object> d, string k, int def = 0) { var v = Get(d, k); try { return v == null ? def : Convert.ToInt32(v); } catch { return def; } }
        public static long Long(Dictionary<string, object> d, string k) { var v = Get(d, k); try { return v == null ? 0 : Convert.ToInt64(v); } catch { return 0; } }
        public static Dictionary<string, object> Dict(Dictionary<string, object> d, string k) { return Get(d, k) as Dictionary<string, object>; }
        public static List<object> List(Dictionary<string, object> d, string k)
        {
            var v = Get(d, k);
            var l = new List<object>();
            if (v is IEnumerable && !(v is string)) foreach (var x in (IEnumerable)v) l.Add(x);
            return l;
        }
    }

    // The "Details" pane of the window + a file beside the package (user\beta\launcher.log). Never the pass, never an address.
    public static class Log
    {
        public static event Action<string, bool> Line;   // text, important (shown in the status line too)
        static readonly object Gate = new object();
        public static string File;
        public static void Info(string t) { Emit(t, true); }
        public static void Detail(string t) { Emit(t, false); }
        static void Emit(string t, bool important)
        {
            lock (Gate)
            {
                try { if (File != null) System.IO.File.AppendAllText(File, DateTime.Now.ToString("HH:mm:ss ") + t + "\r\n"); } catch { }
            }
            var h = Line; if (h != null) h(t, important);
        }
    }

    public sealed class Pkg
    {
        public readonly string Folder;
        public Pkg(string folder) { Folder = Path.GetFullPath(folder).TrimEnd('\\'); }
        public string P(params string[] parts) { var p = Folder; foreach (var x in parts) p = Path.Combine(p, x); return p; }
        public string Beta { get { return P("beta"); } }
        public string User { get { return P("user"); } }
        public string UserBeta { get { return P("user", "beta"); } }
        public string PassFile { get { return P("user", "beta", "pass.txt"); } }
        public string NameFile { get { return P("user", "beta", "name.txt"); } }
        public string CaPem { get { return P("beta", "beta_ca.pem"); } }
        public string CaCrl { get { return P("beta", "beta_ca.crl"); } }
        public const string LauncherExe = "Play Duskbloods (1.3.40 session host).exe";
        public const string EmulatorExe = "lichii.exe";
        public static readonly string[] EmulatorExeCandidates = { "lichii.exe", "eden.exe", "eglantine-netpatch.exe", "eglantine.exe" };
        public static readonly string[] EmulatorProcessNames = { "lichii", "eden", "eglantine-netpatch", "eglantine" };
        public const string PluginDll = "dusk_plugin.dll";
        public static readonly string[] PluginDllCandidates = { "dusk_plugin.dll", "dusk_nx2_plugin.dll", "eden_nx2_plugin.dll", "dusk-plugin.dll" };
        public static string FindEmulator(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return null;
            foreach (var name in EmulatorExeCandidates)
            {
                var p = Path.Combine(dir, name);
                if (File.Exists(p) && Files.ValidatePathNoReparse(dir, p)) return p;
            }
            return null;
        }
        public static string FindPluginDll(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return null;
            foreach (var name in PluginDllCandidates)
            {
                var p = Path.Combine(dir, name);
                if (File.Exists(p) && Files.ValidatePathNoReparse(dir, p)) return p;
            }
            return null;
        }
        public string ReadLine1(params string[] parts)
        {
            var f = P(parts);
            if (!System.IO.File.Exists(f)) return null;
            var t = System.IO.File.ReadAllText(f).Trim();
            int nl = t.IndexOfAny(new[] { '\r', '\n' });
            return nl >= 0 ? t.Substring(0, nl).Trim() : t;
        }
        public string Release { get { return ReadLine1("beta", "release.txt") ?? "?"; } }
    }

    public static class Files
    {
        public static string Sha256(string path)
        {
            if (!File.Exists(path)) return null;
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var h = SHA256.Create())
            {
                var sb = new StringBuilder();
                foreach (var b in h.ComputeHash(f)) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        // put a checked download in place: replace (keeps no backup) or move
        public static void PutInPlace(string part, string target)
        {
            if (IsReparsePoint(target)) throw new UnauthorizedAccessException("Refusing to write through a reparse point: " + target);
            if (File.Exists(target)) File.Replace(part, target, null);
            else File.Move(part, target);
        }

        static readonly HashSet<string> ReservedWinNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        static readonly HashSet<string> ProtectedTrustExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".pem", ".crt", ".cer", ".der", ".p7b", ".pfx"
        };

        public static bool IsProtectedTrustFile(string pathOrRel)
        {
            if (string.IsNullOrEmpty(pathOrRel)) return false;
            var name = Path.GetFileName(pathOrRel.Replace('/', '\\'));
            if (string.IsNullOrEmpty(name)) return false;
            if (name.Equals("beta_ca.pem", StringComparison.OrdinalIgnoreCase) || name.Equals("ca.der", StringComparison.OrdinalIgnoreCase))
                return true;
            var ext = Path.GetExtension(name);
            return !string.IsNullOrEmpty(ext) && ProtectedTrustExts.Contains(ext);
        }

        public static bool IsSafeSegment(string seg)
        {
            if (string.IsNullOrEmpty(seg)) return false;
            if (seg == "." || seg == "..") return false;
            if (seg[0] == ' ' || seg[seg.Length - 1] == ' ' || seg[seg.Length - 1] == '.') return false;
            for (int i = 0; i < seg.Length; i++)
            {
                char c = seg[i];
                if (c < 32 || c == ':' || c == '*' || c == '?' || c == '"' || c == '<' || c == '>' || c == '|') return false;
            }
            int dot = seg.IndexOf('.');
            var baseName = dot >= 0 ? seg.Substring(0, dot) : seg;
            if (ReservedWinNames.Contains(baseName)) return false;
            return true;
        }

        // relative path check without the user/ exclusion (e.g. for relative paths under a known subfolder)
        public static bool SafeRelPath(string rel)
        {
            if (string.IsNullOrEmpty(rel)) return false;
            var r = rel.Replace('\\', '/');
            if (r.StartsWith("/") || r.EndsWith("/") || r.Contains(":")) return false;
            var segs = r.Split('/');
            if (segs.Length == 0) return false;
            foreach (var seg in segs) if (!IsSafeSegment(seg)) return false;
            return true;
        }

        // relative paths from a manifest: refuses .. / user\ / drive letters / rooted / ADS / trailing dots & spaces / reserved Windows device names
        public static bool SafeRel(string rel)
        {
            if (!SafeRelPath(rel)) return false;
            var r = rel.Replace('\\', '/');
            if (r.Equals("user", StringComparison.OrdinalIgnoreCase) || r.StartsWith("user/", StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        public static bool IsReparsePoint(string path)
        {
            try
            {
                if (!File.Exists(path) && !Directory.Exists(path)) return false;
                return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
            }
            catch { return true; }   // fail closed
        }

        // verifies targetPath canonicalizes strictly inside rootDir and no component from rootDir down to targetPath is a reparse point
        public static bool ValidatePathNoReparse(string rootDir, string targetPath)
        {
            try
            {
                if (string.IsNullOrEmpty(rootDir) || string.IsNullOrEmpty(targetPath)) return false;
                // reject alternate data streams on targetPath (colon anywhere after drive letter "X:")
                int colon = targetPath.IndexOf(':', targetPath.Length >= 2 && targetPath[1] == ':' ? 2 : 0);
                if (colon >= 0) return false;
                var fullRoot = Path.GetFullPath(rootDir).TrimEnd('\\');
                var fullTarget = Path.GetFullPath(targetPath).TrimEnd('\\');
                var prefix = fullRoot + "\\";
                if (!fullTarget.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || fullTarget.Length <= prefix.Length) return false;
                if (IsReparsePoint(fullRoot)) return false;
                var rel = fullTarget.Substring(prefix.Length);
                var segs = rel.Split('\\');
                var cur = fullRoot;
                foreach (var seg in segs)
                {
                    if (!IsSafeSegment(seg)) return false;
                    cur = Path.Combine(cur, seg);
                    if (IsReparsePoint(cur)) return false;
                }
                return true;
            }
            catch { return false; }
        }

        // the personal pass: written so that only this Windows user (and SYSTEM / Administrators, who can read
        // everything anyway) may read it. PLAY-BETA.cmd and the .ps1 helpers still read the same file.
        public static void WritePrivate(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, text);
            try { RestrictToUser(path); } catch (Exception e) { Log.Detail("pass file permissions not narrowed: " + e.Message); }
        }
        public static void RestrictToUser(string path)
        {
            var sec = new FileSecurity();
            sec.SetAccessRuleProtection(true, false);
            var me = WindowsIdentity.GetCurrent().User;
            sec.AddAccessRule(new FileSystemAccessRule(me, FileSystemRights.FullControl, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, AccessControlType.Allow));
            File.SetAccessControl(path, sec);
        }
    }
}
