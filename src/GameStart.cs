// GameStart.cs - starts the emulator itself (launcher 0.3.0, owner 2026-11-27): a port of the ONE path testers use of the
// PyInstaller launcher "Play Duskbloods (1.3.40 session host).exe --two-instances --join <front door>"
// (play_duskbloods.py -> tools/play_two_zerotier.py main(), join mode), which Windows Defender flags
// (Trojan:Win32/Bearfoos.B!ml, ML false positive). Same steps, same order, same environment:
//   job object (kill on close) -> game = DUSK_GAME -> address = DUSK_ZT_IP -> prepare(): nand / save / keys checks, load /
//   sdmc / online_profiles folders, 9 qt-config.ini keys -> run folder <ND>\user\duskbloods_test\runs\<time>-zt (+
//   server_data, two_instances.log) -> pki\ca.der check -> environment (inherited EDEN_NX2_* / EDEN_NATIVE_* removed, the
//   fixed list, BIND_IP, NSA_FROM_PROFILE, the outer EDEN_NX2_* not in the list, no SDL_AUDIODRIVER, DUSK_GDB_MAX_HITS)
//   -> "<ND>\eglantine-netpatch.exe -g <game>" in <ND>, output to run\P1\console.log -> wait -> eden_log.txt copied to
//   run\P1\emulator.log.
// ND = the package folder, or <package>\<test client> (v430 ...; its user\ is the junction to the package's user\).
// NOT ported (testers never use them): the servers of the one-PC two-console mode (no --join), the --gdb-* debugger
// helpers, --host. Errors: a message box, exit code 1 (as the original's tkinter box).
//   Duskbloods.exe --start-game --join <front door> [--root <package>] [--client v430]
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace DuskLauncher
{
    public static class GameStart
    {
        public const int Port = 18443;
        public const string Stamp = "yyyyMMdd_HHmmss";

        public sealed class Plan
        {
            public string Exe, Args, Cwd, Run, ConsoleLog, Error;
            public Dictionary<string, string> Env;
        }

        // -------- the command line form (PLAY-BETA.cmd, and the launcher's own PLAY) --------
        public static int FromCommandLine(string[] args)
        {
            string join = null, root = null, client = null;
            for (int i = 0; i + 1 < args.Length; i++)
            {
                if (args[i] == "--join") join = args[i + 1];
                else if (args[i] == "--root") root = args[i + 1];
                else if (args[i] == "--client") client = args[i + 1];
            }
            if (root == null) root = Program.PackageFolder(AppDomain.CurrentDomain.BaseDirectory);
            TieToJob();
            var plan = Prepare(root, client, join, Environment.GetEnvironmentVariables(), DateTime.Now);
            if (plan.Error != null) { Show(plan.Error); return 1; }
            try { return Run(plan); }
            catch (Exception e) { Show(e.GetType().Name + ": " + e.Message); return 1; }
        }

        static void Show(string text)
        {
            try { MessageBox.Show(text, "Duskbloods", MessageBoxButtons.OK, MessageBoxIcon.Error); } catch { Console.Error.WriteLine(text); }
        }

        // -------- everything up to the start; no process is started here (the parity test uses this) --------
        public static Plan Prepare(string root, string client, string join, IDictionary outerEnv, DateTime now)
        {
            var plan = new Plan();
            try
            {
                root = Path.GetFullPath(root).TrimEnd('\\');
                if (!string.IsNullOrEmpty(client) && !Regex.IsMatch(client, "^v[0-9]{1,4}$")) return Fail(plan, "Not a test client name: " + client);
                var nd = string.IsNullOrEmpty(client) ? root : Path.Combine(root, client);
                if (string.IsNullOrEmpty(join)) return Fail(plan, "No server given (--join).");
                if (!Launch.IsValidServerEndpoint(join)) return Fail(plan, "Invalid server endpoint (--join): " + join);
                // game_main(): DUSK_GAME, else the launcher's settings file, else <ND>\..\THE DUSKBLOODS NETWORK TEST VER
                var game = Env(outerEnv, "DUSK_GAME");
                if (string.IsNullOrEmpty(game)) game = GameFromSettings(nd) ?? Path.Combine(Path.GetDirectoryName(nd) ?? nd, "THE DUSKBLOODS NETWORK TEST VER", "base", "exefs", "main");
                if (!File.Exists(game) && !Directory.Exists(game)) return Fail(plan, "Game not found: " + game);
                var emulator = Pkg.FindEmulator(nd);
                if (emulator == null) return Fail(plan, "No official emulator (" + string.Join(", ", Pkg.EmulatorExeCandidates) + ") found in " + nd);
                var pluginDll = Pkg.FindPluginDll(nd) ?? Pkg.FindPluginDll(root);
                if (pluginDll == null)
                    return Fail(plan, "Required online plugin (" + Pkg.PluginDll + ") not found in " + nd + (nd != root ? " or " + root : "")
                        + ". Place " + Pkg.PluginDll + " next to " + Path.GetFileName(emulator) + " and try again.");
                // pick_addresses(): DUSK_ZT_IP first (PLAY-BETA.cmd sets it to this PC's address towards the server)
                var zt = Env(outerEnv, "DUSK_ZT_IP");
                if (string.IsNullOrEmpty(zt)) return Fail(plan, "No address for this PC (DUSK_ZT_IP is not set).");
                var err = PrepareFolder(nd);
                if (err != null) return Fail(plan, err);
                var run = Path.Combine(nd, "user", "duskbloods_test", "runs", now.ToString(Stamp) + "-zt");
                Directory.CreateDirectory(Path.Combine(run, "server_data"));
                plan.Run = run;
                Say(run, "Emulator: " + emulator + "   game: " + game);
                Say(run, "Addresses: ZeroTier " + zt);
                Say(run, "P1 host switch: off");
                var pki = Path.Combine(nd, "user", "duskbloods_test", "pki");
                var pkiCa = Path.Combine(pki, "ca.der");
                if (!File.Exists(pkiCa))
                {
                    var srcCa = File.Exists(Path.Combine(root, "beta", "ca.der")) ? Path.Combine(root, "beta", "ca.der") : Path.Combine(nd, "beta", "ca.der");
                    if (File.Exists(srcCa))
                    {
                        Directory.CreateDirectory(pki);
                        File.Copy(srcCa, pkiCa, false);
                    }
                }
                if (!File.Exists(pkiCa)) return Fail(plan, "Copy the host PC's " + pki + " folder (ca.der) here first.");
                plan.Env = GameEnv(outerEnv, join, pki, Path.Combine(nd, "user", "online_profiles"), Path.Combine(run, "P1"), zt, pluginDll);
                plan.Exe = emulator; plan.Args = "-g " + Quote(game); plan.Cwd = nd;
                Directory.CreateDirectory(Path.Combine(run, "P1"));
                plan.ConsoleLog = Path.Combine(run, "P1", "console.log");
            }
            catch (Exception e) { return Fail(plan, e.GetType().Name + ": " + e.Message); }
            return plan;
        }

        static Plan Fail(Plan p, string e) { p.Error = e; return p; }
        static string Env(IDictionary env, string k)
        {
            foreach (DictionaryEntry kv in env) if (string.Equals((string)kv.Key, k, StringComparison.OrdinalIgnoreCase)) return (string)kv.Value;
            return null;
        }
        static string Quote(string s) { return s.IndexOfAny(new[] { ' ', '\t', '"' }) >= 0 ? "\"" + s.Replace("\"", "\\\"") + "\"" : s; }

        static string GameFromSettings(string nd)
        {
            try
            {
                var j = J.TryRead(File.ReadAllText(Path.Combine(nd, "launcher_settings.json")));
                var folder = J.Str(j, "game");
                var main = folder == null ? null : Launch.GameMain(folder);
                return main != null && File.Exists(main) ? main : null;
            }
            catch { return null; }
        }

        static void Say(string run, string text)
        {
            try { File.AppendAllText(Path.Combine(run, "two_instances.log"), DateTime.Now.ToString("HH:mm:ss ") + text + "\n", new UTF8Encoding(false)); } catch { }
        }

        // prepare(folder): the checks, the folders and the 9 qt-config.ini keys (paths with forward slashes, as Python's as_posix())
        public static string PrepareFolder(string nd)
        {
            var test = Path.Combine(nd, "user", "duskbloods_test");
            string nand = Path.Combine(test, "nand"), save = Path.Combine(test, "save");
            if (!Directory.Exists(nand) || !Directory.Exists(save)) return "Missing " + nand + " or " + save + ".";
            if (!File.Exists(Path.Combine(nd, "user", "keys", "prod.keys"))) return "Put prod.keys and title.keys in " + Path.Combine(nd, "user", "keys");
            foreach (var part in new[] { "load", "sdmc", "online_profiles" }) Directory.CreateDirectory(Path.Combine(nd, "user", part));
            var config = Path.Combine(nd, "user", "config", "qt-config.ini");
            var keys = new[]
            {
                Tuple.Create("nand_directory", Posix(nand)), Tuple.Create("save_directory", Posix(save)),
                Tuple.Create("load_directory", Posix(Path.Combine(nd, "user", "load"))), Tuple.Create("sdmc_directory", Posix(Path.Combine(nd, "user", "sdmc"))),
                Tuple.Create("airplane_mode", "false"), Tuple.Create("use_gdbstub", "false"),
                Tuple.Create("pauseWhenInBackground", "false"), Tuple.Create("muteWhenInBackground", "false"),
            };
            Directory.CreateDirectory(Path.GetDirectoryName(config));
            string text;
            if (File.Exists(config))
            {
                var raw = File.ReadAllBytes(config);
                text = new UTF8Encoding(false).GetString(raw).Replace("\r\n", "\n").Replace("\r", "\n");   // Python read_text: universal newlines
            }
            else
            {
                text = "[Data%20Storage]\n"
                     + "nand_directory\\default=false\nnand_directory=\n"
                     + "save_directory\\default=false\nsave_directory=\n"
                     + "load_directory\\default=false\nload_directory=\n"
                     + "sdmc_directory\\default=false\nsdmc_directory=\n\n"
                     + "[System]\nuse_docked_mode\\default=false\nuse_docked_mode=1\n\n"
                     + "[Services]\nairplane_mode\\default=false\nairplane_mode=false\n\n"
                     + "[Debugging]\nuse_gdbstub\\default=false\nuse_gdbstub=false\n\n"
                     + "[UI]\npauseWhenInBackground\\default=false\npauseWhenInBackground=false\n"
                     + "muteWhenInBackground\\default=false\nmuteWhenInBackground=false\n";
            }
            foreach (var kv in keys) text = SetKey(text, kv.Item1, kv.Item2);
            text = EnsureKey(text, "Data%20Storage", "nand_directory", Posix(nand));
            text = EnsureKey(text, "Data%20Storage", "save_directory", Posix(save));
            text = EnsureKey(text, "Services", "airplane_mode", "false");
            File.WriteAllBytes(config, new UTF8Encoding(false).GetBytes(text.Replace("\n", "\r\n")));       // Python write_text on Windows: CRLF
            return null;
        }

        static string EnsureKey(string text, string section, string key, string value)
        {
            var k = Regex.Escape(key);
            if (Regex.IsMatch(text, "(?m)^" + k + "=[^\n]*$")) return text;
            var hdr = "[" + section + "]";
            var line = key + "\\default=false\n" + key + "=" + value + "\n";
            var idx = text.IndexOf(hdr + "\n", StringComparison.Ordinal);
            if (idx >= 0) return text.Insert(idx + hdr.Length + 1, line);
            return text.TrimEnd('\n') + "\n\n" + hdr + "\n" + line;
        }

        static string Posix(string p) { return p.Replace('\\', '/'); }

        // set_key(): replace every "key=..." line; when there is one, also every "key\default=true|false" -> false
        public static string SetKey(string text, string key, string value)
        {
            var k = Regex.Escape(key);
            if (Regex.IsMatch(text, "(?m)^" + k + "=[^\n]*$"))
            {
                text = Regex.Replace(text, "(?m)^" + k + "=[^\n]*$", m => key + "=" + value);
                text = Regex.Replace(text, "(?m)^" + k + @"\\default=(true|false)$", m => key + "\\default=false");
            }
            return text;
        }

        // start_game(): the emulator's environment
        public static Dictionary<string, string> GameEnv(IDictionary outerEnv, string join, string pki, string profiles, string crash, string bind, string pluginDll = null)
        {
            var outer = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (DictionaryEntry kv in outerEnv) outer[((string)kv.Key)] = (string)kv.Value;
            if (!outer.ContainsKey("DUSK_GDB_MAX_HITS")) outer["DUSK_GDB_MAX_HITS"] = "30";      // os.environ.setdefault at import
            var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in outer)
                if (!kv.Key.StartsWith("EDEN_NX2_", StringComparison.OrdinalIgnoreCase) && !kv.Key.StartsWith("EDEN_NATIVE_", StringComparison.OrdinalIgnoreCase)) env[kv.Key] = kv.Value;
            var fixedSet = new Dictionary<string, string>
            {
                { "EDEN_NX2_DIAG_CODEC_CLIENT_REPLY", "1" }, { "EDEN_NX2_EXPERIMENTAL_CODEC_DECODE", "1" },
                { "EDEN_NX2_EXPERIMENTAL_SYSMIX_OUTPUT", "1" }, { "EDEN_NX2_SYSMIX_DRAIN_MULTIPLIER", "1" },
                { "EDEN_NX2_APP_POOL_PROBE", "1152" }, { "EDEN_NX2_GPU_MAP_FLAG_PROBE", "1" },
                { "EDEN_NX2_SILENT_BAD_OPUS", "1" }, { "EDEN_NX2_UDP_TRACE", "all" },
                { "EDEN_NX2_ONLINE_HOSTS", "npln.srv.nintendo.net,npln.nintendo.net,n.n.srv.nintendo.net,p.srv.nintendo.net,fromsoftware-game.net" },
                { "EDEN_NX2_ONLINE_SERVER", join + ":" + Port }, { "EDEN_NX2_ONLINE_CA", Path.Combine(pki, "ca.der") },
                { "EDEN_NX2_ONLINE_PROFILES", profiles }, { "EDEN_NX2_CRASH_DUMP", crash }, { "EDEN_NX2_TRACE_TERMINATE", "1" },
            };
            foreach (var kv in fixedSet) env[kv.Key] = kv.Value;
            if (!string.IsNullOrEmpty(bind)) env["EDEN_NX2_BIND_IP"] = bind;
            env["EDEN_NX2_NSA_FROM_PROFILE"] = "1";
            foreach (var kv in outer)
                if (kv.Key.StartsWith("EDEN_NX2_", StringComparison.OrdinalIgnoreCase)
                    && !kv.Key.Equals("EDEN_NX2_PLUGIN", StringComparison.OrdinalIgnoreCase)
                    && !env.ContainsKey(kv.Key))
                    env[kv.Key] = kv.Value;
            // Only the launcher itself sets EDEN_NX2_PLUGIN to a verified local plugin DLL path (never from outerEnv or config)
            env.Remove("EDEN_NX2_PLUGIN");
            if (!string.IsNullOrEmpty(pluginDll)) env["EDEN_NX2_PLUGIN"] = pluginDll;
            env.Remove("SDL_AUDIODRIVER");
            return env;
        }

        // -------- the start itself --------
        static int Run(Plan plan)
        {
            var psi = new ProcessStartInfo(plan.Exe, plan.Args)
            { UseShellExecute = false, WorkingDirectory = plan.Cwd, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = false };
            psi.EnvironmentVariables.Clear();
            foreach (var kv in plan.Env) psi.EnvironmentVariables[kv.Key] = kv.Value;
            Say(plan.Run, "P1 started from " + plan.Cwd + " (address " + plan.Env["EDEN_NX2_BIND_IP"] + ")");
            using (var log = new StreamWriter(plan.ConsoleLog, false, new UTF8Encoding(false)) { AutoFlush = true })
            using (var p = new Process { StartInfo = psi })
            {
                object gate = new object();
                DataReceivedEventHandler sink = (s, e) => { if (e.Data != null) lock (gate) log.WriteLine(e.Data); };
                p.OutputDataReceived += sink; p.ErrorDataReceived += sink;
                p.Start();
                p.BeginOutputReadLine(); p.BeginErrorReadLine();
                Say(plan.Run, "In ALL games: go online and start the matchmaking search within a few seconds of each other. Close the game windows (or press Ctrl+C here) to stop.");
                WaitForEmulatorExit(p, plan.Run);
                int code = p.ExitCode;
                var logDir = Path.Combine(plan.Cwd, "user", "log");
                var emuLog = File.Exists(Path.Combine(logDir, "lichii_log.txt")) ? Path.Combine(logDir, "lichii_log.txt") : Path.Combine(logDir, "eden_log.txt");
                try { if (File.Exists(emuLog)) File.Copy(emuLog, Path.Combine(plan.Run, "P1", "emulator.log"), true); } catch { }
                Say(plan.Run, "Stopped. Logs in " + plan.Run);
                return 0;
            }
        }

        // Wait for emulator exit; if its main window was visible and later closed but the process hangs
        // in background teardown (e.g. Lichii v4.6.1 post-closeEvent hang), terminate cleanly after 4 s.
        static void WaitForEmulatorExit(Process p, string runDir)
        {
            bool sawWindow = false;
            DateTime windowGoneSince = DateTime.MinValue;
            while (!p.WaitForExit(500))
            {
                bool vis = HasVisibleGameWindow(p.Id);
                if (vis)
                {
                    sawWindow = true;
                    windowGoneSince = DateTime.MinValue;
                }
                else if (sawWindow)
                {
                    if (windowGoneSince == DateTime.MinValue) windowGoneSince = DateTime.UtcNow;
                    else if ((DateTime.UtcNow - windowGoneSince).TotalSeconds >= 4.0)
                    {
                        Say(runDir, "Emulator window closed but process hung in background teardown; terminating PID " + p.Id + ".");
                        try { p.Kill(); } catch { }
                        try { p.WaitForExit(3000); } catch { }
                        break;
                    }
                }
            }
        }

        public static bool HasVisibleGameWindow(int pid)
        {
            bool found = false;
            var cls = new StringBuilder(128);
            EnumWindows((hwnd, lParam) =>
            {
                uint wpid = 0;
                GetWindowThreadProcessId(hwnd, out wpid);
                if ((int)wpid != pid) return true;
                if (!IsWindowVisible(hwnd)) return true;
                cls.Clear();
                GetClassNameW(hwnd, cls, cls.Capacity);
                string c = cls.ToString();
                if (string.Equals(c, "DuskPluginChatWin", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(c, "DuskPluginCountdownWin", StringComparison.OrdinalIgnoreCase))
                    return true;
                found = true;
                return false;
            }, IntPtr.Zero);
            return found;
        }

        delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
        [DllImport("user32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("user32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        // kill_with_this_script(): this process and everything it starts in one job that closes with it
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern IntPtr CreateJobObject(IntPtr sec, string name);
        [DllImport("kernel32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern bool SetInformationJobObject(IntPtr job, int cls, IntPtr info, uint len);
        [DllImport("kernel32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr proc);
        [DllImport("kernel32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern IntPtr GetCurrentProcess();
        static IntPtr job;
        static void TieToJob()
        {
            try
            {
                job = CreateJobObject(IntPtr.Zero, null);
                if (job == IntPtr.Zero) return;
                int size = IntPtr.Size == 8 ? 144 : 112;                 // JOBOBJECT_EXTENDED_LIMIT_INFORMATION
                var info = Marshal.AllocHGlobal(size);
                try
                {
                    for (int i = 0; i < size; i++) Marshal.WriteByte(info, i, 0);
                    Marshal.WriteInt32(info, 16, 0x2000);                 // BasicLimitInformation.LimitFlags = KILL_ON_JOB_CLOSE
                    if (SetInformationJobObject(job, 9, info, (uint)size)) AssignProcessToJobObject(job, GetCurrentProcess());
                }
                finally { Marshal.FreeHGlobal(info); }
            }
            catch { }
        }
    }
}
