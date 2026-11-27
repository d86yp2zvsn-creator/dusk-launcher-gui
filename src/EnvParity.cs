// EnvParity.cs - the game's environment taken from the package's OWN PLAY-BETA.cmd, so the launcher always sets exactly
// what the cmd of this release sets (owner bug 2026-11-27: local.cmd line `set "EDEN_NX2_DUSK_SHARE=net://%SERVER%:..."`
// needs PLAY-BETA.cmd's own variables; the launcher passed none -> net://:27030/lab, the game never reached the relay).
//
// How: the two env sections of PLAY-BETA.cmd ("rem ---- thin client" .. before "rem ---- this PC's address", and
// `set "DUSK_GAME=...` .. the `call ...local.cmd` line) are written to a temp .cmd with %~dp0 = the package folder,
// lines that start programs / copy / delete / change folders are DROPPED, and it is run by cmd.exe with the inputs the
// cmd has at that point (SERVER = the front door, GAME, LANIP, DUSKPASS, DUSKNAME, CLIENT, ...). The pass travels only
// in the child's environment, never in the file. The result: every DUSK_* / EDEN_* variable, plus SERVER (--join).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace DuskLauncher
{
    public static class EnvParity
    {
        static readonly Regex Unsafe = new Regex(@"(?i)(^|[\s&(])(start|powershell|pwsh|copy|xcopy|robocopy|move|del|erase|rd|rmdir|mkdir|md|pushd|popd|cd|chdir|taskkill|reg|goto|exit|pause|choice|setlocal|endlocal|timeout)(\s|$|\.exe)");

        public sealed class Result { public Dictionary<string, string> Env; public string Server; public int Dropped; }

        // the env script lines of a PLAY-BETA.cmd, or null when its markers are not there
        public static List<string> Extract(string playBeta, out int dropped)
        {
            dropped = 0;
            if (!File.Exists(playBeta)) return null;
            var lines = File.ReadAllLines(playBeta, Encoding.Default);
            int a = Array.FindIndex(lines, l => l.TrimStart().StartsWith("rem ---- thin client", StringComparison.OrdinalIgnoreCase));
            int a2 = Array.FindIndex(lines, l => l.TrimStart().StartsWith("rem ---- this PC's address", StringComparison.OrdinalIgnoreCase));
            int b = Array.FindIndex(lines, l => Regex.IsMatch(l, @"^\s*set ""DUSK_GAME=", RegexOptions.IgnoreCase));
            int c = Array.FindIndex(lines, l => Regex.IsMatch(l, @"(?i)^\s*if exist ""%~dp0user\\beta\\local\.cmd"" call ""%~dp0user\\beta\\local\.cmd"""));
            if (a < 0 || a2 <= a || b < a2 || c < b) return null;
            var outl = new List<string>();
            foreach (var l in lines.Skip(a).Take(a2 - a).Concat(lines.Skip(b).Take(c - b + 1)))
            {
                var t = l.Trim();
                if (t.Length == 0 || t.StartsWith("rem ", StringComparison.OrdinalIgnoreCase) || t.StartsWith("::")) continue;
                // the local.cmd call itself is the player's own file (PLAY-BETA.cmd calls it the same way)
                bool isLocalCall = c >= 0 && l == lines[c];
                if (!isLocalCall && Unsafe.IsMatch(t)) { dropped++; Log.Detail("PLAY-BETA.cmd env line skipped (it does more than set variables): " + t); continue; }
                outl.Add(l);
            }
            return outl;
        }

        public static Result Run(Pkg pkg, Dictionary<string, string> inputs)
        {
            int dropped;
            var script = Extract(pkg.P("PLAY-BETA.cmd"), out dropped);
            if (script == null) return null;
            var dp0 = pkg.Folder + "\\";
            var body = new StringBuilder("@echo off\r\n");
            foreach (var l in script) body.Append(l.Replace("%~dp0", dp0)).Append("\r\n");
            body.Append("set \"DUSKPASS=\"\r\n");
            var tmp = Path.Combine(Path.GetTempPath(), "dusk_env_" + Guid.NewGuid().ToString("N") + ".cmd");
            File.WriteAllText(tmp, body.ToString(), Encoding.Default);
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /s /c \"call \"" + tmp + "\" >nul 2>&1 & set\"")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, WorkingDirectory = pkg.Folder, StandardOutputEncoding = Encoding.Default };
                foreach (var kv in inputs) { if (kv.Value == null) psi.EnvironmentVariables.Remove(kv.Key); else psi.EnvironmentVariables[kv.Key] = kv.Value; }
                var before = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (System.Collections.DictionaryEntry kv in psi.EnvironmentVariables) before.Add((string)kv.Key);
                var after = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                using (var p = Process.Start(psi))
                {
                    var text = p.StandardOutput.ReadToEnd();
                    if (!p.WaitForExit(20000)) { try { p.Kill(); } catch { } return null; }
                    foreach (var line in text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
                    { int eq = line.IndexOf('='); if (eq > 0) after[line.Substring(0, eq)] = line.Substring(eq + 1); }
                }
                if (!after.ContainsKey("COMSPEC") && !after.ContainsKey("SystemRoot")) return null;
                var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in after) if (IsGameVar(kv.Key)) env[kv.Key] = kv.Value;
                foreach (var k in before) if (IsGameVar(k) && !after.ContainsKey(k)) env[k] = null;   // the cmd cleared it
                string server; after.TryGetValue("SERVER", out server);
                return new Result { Env = env, Server = server, Dropped = dropped };
            }
            finally { try { File.Delete(tmp); } catch { } }
        }

        public static bool IsGameVar(string k)
        {
            return k.StartsWith("DUSK_", StringComparison.OrdinalIgnoreCase) || k.StartsWith("EDEN_", StringComparison.OrdinalIgnoreCase);
        }
    }
}
