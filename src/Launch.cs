// Launch.cs - everything PLAY-BETA.cmd does after the sign-in, without a console window:
// checks (path length, already running, keys, game folder, regulation cache), seed files, the beta certificate swap,
// the environment for the emulator, the start of the PyInstaller launcher, and the clean-up after the game closed.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;

namespace DuskLauncher
{
    public sealed class Check { public bool Ok; public string Problem, Fix; public static Check Good() { return new Check { Ok = true }; } }

    public sealed class Launch
    {
        readonly Pkg pkg;
        public Launch(Pkg p) { pkg = p; }

        // ---- checks the start screen shows as a list (each with a fix button) ----
        public Check PathLength()
        {
            int n = pkg.Folder.Length + 1;
            if (n > 80) return new Check { Problem = "This folder is too deep for the game (" + n + " characters): its save files would fail.", Fix = "Move the whole folder to a short path such as C:\\Games\\Duskbloods." };
            return Check.Good();
        }
        public Check Keys()
        {
            if (!File.Exists(pkg.P("user", "keys", "prod.keys")))
            {
                Directory.CreateDirectory(pkg.P("user", "keys"));
                return new Check { Problem = "Your own prod.keys and title.keys are missing.", Fix = "Put them into the keys folder (button below), then press Check again." };
            }
            return Check.Good();
        }
        public string GameFolder
        {
            get
            {
                var g = pkg.ReadLine1("user", "beta", "game.txt");
                if (g != null && ValidGame(g)) return g;
                var parent = Path.GetDirectoryName(pkg.Folder) ?? pkg.Folder;
                foreach (var c in new[] { Path.Combine(parent, "THE DUSKBLOODS NETWORK TEST VER"), pkg.P("THE DUSKBLOODS NETWORK TEST VER") })
                    if (ValidGame(c)) return c;
                // a Network Test .nup next to the package or next to its folder (as launcher 1.3.x found it)
                foreach (var dir in new[] { pkg.Folder, parent })
                    try { foreach (var f in Directory.GetFiles(dir, "*.nup")) if (Nup.IsNetworkTest(f)) return f; } catch { }
                return null;
            }
            set { Directory.CreateDirectory(pkg.UserBeta); File.WriteAllText(pkg.P("user", "beta", "game.txt"), value + "\r\n"); }
        }
        // the game = the extracted folder (base\exefs\main), or a package file the emulator loads itself (.nup / .nsp / .xci)
        public static bool ValidGame(string g)
        {
            try
            {
                if (string.IsNullOrEmpty(g)) return false;
                g = g.Trim('"');
                if (Nup.IsPackageFile(g)) return true;
                return File.Exists(Path.Combine(g, "base", "exefs", "main"));
            }
            catch { return false; }
        }
        public static bool IsGameFile(string g) { return Nup.IsPackageFile(g); }
        // what the emulator is given with -g (DUSK_GAME)
        public static string GameMain(string g) { return IsGameFile(g) ? g : Path.Combine(g, "base", "exefs", "main"); }
        // the user may pick the game folder itself, its parent, or base\ - find the folder that holds base\exefs\main
        public static string NormaliseGame(string picked)
        {
            if (ValidGame(picked)) return picked;
            var up = Path.GetDirectoryName(picked);
            if (Path.GetFileName(picked).Equals("base", StringComparison.OrdinalIgnoreCase) && ValidGame(up)) return up;
            try { foreach (var d in Directory.GetDirectories(picked)) if (ValidGame(d)) return d; } catch { }
            return null;
        }
        public Check Game() { return GameFolder != null ? Check.Good() : new Check { Problem = "Your game is not set.", Fix = "Choose \"THE DUSKBLOODS NETWORK TEST VER\" (the folder that holds base\\exefs\\main), or your Network Test .nup / .nsp / .xci file." }; }
        public static bool EmulatorRunning() { return Process.GetProcessesByName("eglantine-netpatch").Length > 0; }
        public Check Package() { return File.Exists(pkg.P(Pkg.EmulatorExe)) ? Check.Good() : new Check { Problem = "The game files are not downloaded yet.", Fix = "Sign in: the download starts by itself (about 300 MB)." }; }

        // ---- the steps between the checks and the start (all idempotent; nothing of the player's is overwritten) ----
        public void PrepareFolders(string game)
        {
            var seed = pkg.P("beta", "seed");
            if (Directory.Exists(seed))
                foreach (var f in Directory.GetFiles(seed, "*", SearchOption.AllDirectories))
                {
                    var dst = pkg.P("user", f.Substring(seed.Length + 1));
                    if (File.Exists(dst)) continue;                     // only files that do not exist yet (robocopy /xc /xn /xo)
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    File.Copy(f, dst);
                }
            foreach (var d in new[] { pkg.P("user", "duskbloods_test", "nand"), pkg.P("user", "duskbloods_test", "save"), pkg.P("user", "config"), pkg.P("user", "beta") })
                Directory.CreateDirectory(d);
            var bcat = pkg.P("user", "duskbloods_test", "nand", "system", "save", "bcat", "0400D1D02399A000", "Regulation");
            var reg = Path.Combine(bcat, "regulation_nt_1_0.bin");
            if (!File.Exists(reg))
            {
                Directory.CreateDirectory(bcat);
                if (IsGameFile(game))
                {
                    // a .nup stores regulation_nt.bin plainly; .nsp / .xci are encrypted (nothing to read here)
                    var isNup = Path.GetExtension(game).Equals(".nup", StringComparison.OrdinalIgnoreCase);
                    var data = isNup ? Nup.Extract(game, "regulation_nt.bin") : null;
                    if (data == null) throw new FileNotFoundException(isNup
                        ? "regulation_nt.bin could not be read from " + Path.GetFileName(game) + " - is it the Network Test .nup?"
                        : "A " + Path.GetExtension(game) + " file holds the game regulation encrypted. Start once with the extracted game folder or a .nup (it is kept afterwards).");
                    File.WriteAllBytes(reg, data);
                }
                else
                {
                    var src = Path.Combine(game, "base", "romfs", "regulation_nt.bin");
                    if (!File.Exists(src)) throw new FileNotFoundException("base\\romfs\\regulation_nt.bin is missing - is the game folder complete?");
                    File.Copy(src, reg, true);
                }
            }
        }

        // the beta certificate for this session; the player's own is put back afterwards (RestorePki)
        public void SwapPki()
        {
            var pki = pkg.P("user", "duskbloods_test", "pki");
            Directory.CreateDirectory(pki);
            string ca = Path.Combine(pki, "ca.der"), bak = ca + ".local-backup";
            if (File.Exists(bak)) File.Copy(bak, ca, true);
            if (File.Exists(ca)) File.Copy(ca, bak, true);
            File.Copy(pkg.P("beta", "ca.der"), ca, true);
        }
        public void RestorePki()
        {
            var ca = pkg.P("user", "duskbloods_test", "pki", "ca.der"); var bak = ca + ".local-backup";
            if (File.Exists(bak)) { File.Copy(bak, ca, true); File.Delete(bak); }
        }

        // this PC's address towards the server = the one Windows routes to it (a UDP "connect" sends nothing)
        public static string LocalAddressTowards(string server)
        {
            using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            {
                s.Connect(IPAddress.Parse(server), 9);
                return ((IPEndPoint)s.LocalEndPoint).Address.ToString();
            }
        }

        // ---- the variables PLAY-BETA.cmd itself holds when its env block and user\beta\local.cmd run (local.cmd may
        //      use them, e.g. the owner's `set "EDEN_NX2_DUSK_SHARE=net://%SERVER%:27030/lab"`) ----
        public Dictionary<string, string> CmdVars(string game, string server, string pass, string name, string lanIp, string client, string clientLabel)
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "SERVER", server }, { "ROOM", "beta" }, { "PKGDIR", pkg.Folder + "\\" }, { "EXE", Pkg.LauncherExe },
                { "PKI", pkg.P("user", "duskbloods_test", "pki") }, { "DUSKPASS", pass }, { "DUSKNAME", name }, { "REL", pkg.Release },
                { "CLIENT", client }, { "CLABEL", client == null ? null : clientLabel }, { "GAME", game }, { "GAMEMAIN", game == null ? null : GameMain(game) }, { "LANIP", lanIp },
                { "BCAT", pkg.P("user", "duskbloods_test", "nand", "system", "save", "bcat", "0400D1D02399A000", "Regulation") },
            };
        }

        // the game's environment: from the package's own PLAY-BETA.cmd (EnvParity: exactly what this release's cmd sets);
        // the built-in copy below only when that cmd has no recognisable env block. joinServer = SERVER after local.cmd.
        public Dictionary<string, string> GameEnv(string game, string server, string pass, string name, string lanIp, string client, string clientLabel, out string joinServer, out string source)
        {
            var vars = CmdVars(game, server, pass, name, lanIp, client, clientLabel);
            var r = EnvParity.Run(pkg, vars);
            if (r != null && r.Env.Count > 0)
            {
                joinServer = string.IsNullOrEmpty(r.Server) ? server : r.Server;
                source = "PLAY-BETA.cmd of this package" + (r.Dropped > 0 ? " (" + r.Dropped + " line(s) skipped)" : "");
                return r.Env;
            }
            source = "built-in copy (PLAY-BETA.cmd env block not found)";
            joinServer = server;
            return BuildEnv(game, server, pass, name, lanIp, client, vars);
        }

        // ---- environment: the same variables, in the same order, as PLAY-BETA.cmd lines 133-202 ----
        public Dictionary<string, string> BuildEnv(string game, string server, string pass, string name, string lanIp, string client = null, Dictionary<string, string> cmdVars = null)
        {
            var e = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string hostPort = "27030", hostRoom = "lab";
            var hs = pkg.ReadLine1("beta", "host_share.txt");
            if (hs != null) { var w = Regex.Split(hs, @"\s+"); hostPort = w[0]; if (w.Length > 1 && w[1] != "") hostRoom = w[1]; }
            e["DUSK_GAME"] = GameMain(game);
            e["DUSK_ZT_IP"] = lanIp;
            foreach (var k in new[] { "DUSK_INSTANCES", "DUSK_GDB_PATCH", "DUSK_GDB_PATCH_6544", "DUSK_LEAVE_BREAKS", "DUSK_GDB_WATCH", "EDEN_NX2_DUSK_HOST" }) e[k] = null;
            string relayAddr = server, relayId = null;
            var rl = pkg.ReadLine1("user", "beta", "relay.txt");
            if (rl != null) { var w = Regex.Split(rl, @"\s+"); if (w.Length >= 3) { relayAddr = w[0]; hostPort = w[1]; relayId = w[2]; } }
            e["EDEN_NX2_DUSK_SHARE"] = "net://" + relayAddr + ":" + hostPort + "/" + hostRoom;
            e["EDEN_NX2_DUSK_TOKEN"] = pass;
            e["EDEN_NX2_DUSK_SERVER_ID"] = pkg.ReadLine1("beta", "server_id.txt");
            if (!string.IsNullOrEmpty(relayId)) e["EDEN_NX2_DUSK_SERVER_ID"] = relayId;
            e["EDEN_NX2_DUSK_SELF_KEY"] = name;
            e["EDEN_NX2_DUSK_PEER_RELAY"] = "1";
            e["EDEN_NX2_DUSK_CONSOLE"] = pkg.ReadLine1("user", "beta", "console.txt");
            e["EDEN_NX2_DUSK_PLAYERS"] = null;
            e["EDEN_NX2_DUSK_PEER_NOSELF"] = pkg.ReadLine1("beta", "peer_noself.txt") == "1" ? "1" : null;
            // package diagnostics: the release decides them (beta\launch_env.txt, KEY=VALUE per line, comes with the
            // channel). Without that file: the T21 values PLAY-BETA.cmd carries today.
            var diag = LoadEnvFile(pkg.P("beta", "launch_env.txt")) ?? DefaultDiag();
            foreach (var kv in diag) e[kv.Key] = kv.Value;
            var logMode = (pkg.ReadLine1("beta", "logging.txt") ?? "light").ToLowerInvariant();
            e["EDEN_NX2_LOG_SOCKETS"] = e["EDEN_NX2_DUSK_LOG_BYTES"] = e["EDEN_NX2_DUSK_LOG_RX"] = null;
            if (logMode == "full") { e["EDEN_NX2_LOG_SOCKETS"] = "1"; e["EDEN_NX2_DUSK_LOG_BYTES"] = "4096"; e["EDEN_NX2_DUSK_LOG_RX"] = "1"; }
            e["EDEN_NX2_DUSK_POS_LOG"] = null;
            if (logMode == "off") { foreach (var k in new[] { "EDEN_NX2_DUSK_CHR_WATCH", "EDEN_NX2_DUSK_ECHO_LOG", "EDEN_NX2_DUSK_PC_PROBE", "EDEN_NX2_DUSK_FORGE_WATCH" }) e[k] = null; e["EDEN_NX2_DUSK_POS_LOG"] = "0"; }
            // the player's own settings (user\beta\local.cmd): plain `set "NAME=VALUE"` lines only
            // local.cmd with only set / rem lines: read directly; anything else (call, if ...): run it through cmd.exe
            // the way PLAY-BETA.cmd does (CLIENT = the chosen test client) and take what it changed
            if (LocalCmdIsPlain()) foreach (var kv in LocalCmd()) e[kv.Key] = kv.Value;
            else RunLocalCmd(e, cmdVars ?? CmdVars(game, server, pass, name, lanIp, client, null));
            return e;
        }

        static Dictionary<string, string> DefaultDiag()
        {
            return new Dictionary<string, string>
            {
                { "EDEN_NX2_DUSK_CHR_WATCH", "6d,6e,4dd-4e8,5d4-5f6,5f9-5fc,5ff-605,607-609,60b-617,619,61d,89e-8a1,8a6-8c8,8d5-8f4" },
                { "EDEN_NX2_DUSK_ECHO_LOG", "1" },
                { "EDEN_NX2_DUSK_PC_PROBE", "0x172f9dc!200@chr;0x108c0a4!200@chr;0x17e0d20!40;0x10206c0!40@chr;0x101b804!20" },
                { "EDEN_NX2_DUSK_FORGE_WATCH", "1" },
            };
        }

        static Dictionary<string, string> LoadEnvFile(string f)
        {
            if (!File.Exists(f)) return null;
            var d = new Dictionary<string, string>();
            foreach (var line in File.ReadAllLines(f))
            {
                var t = line.Trim(); if (t.Length == 0 || t.StartsWith("#")) continue;
                int eq = t.IndexOf('='); if (eq <= 0) continue;
                var k = t.Substring(0, eq).Trim();
                if (!Regex.IsMatch(k, "^(EDEN_NX2_|DUSK_)[A-Z0-9_]+$")) continue;   // never PATH or anything else
                var v = t.Substring(eq + 1); d[k] = v.Length == 0 ? null : v;
            }
            return d;
        }

        public bool LocalCmdIsPlain()
        {
            var f = pkg.P("user", "beta", "local.cmd");
            if (!File.Exists(f)) return true;
            foreach (var line in File.ReadAllLines(f))
            {
                var t = line.Trim();
                if (t.Length == 0 || t.StartsWith("::") || Regex.IsMatch(t, "^@?rem(\\s|$)", RegexOptions.IgnoreCase) || t.Equals("@echo off", StringComparison.OrdinalIgnoreCase)) continue;
                if (!Regex.IsMatch(t, "^set\\s+\"?[A-Za-z0-9_]+=[^\"%!]*\"?$", RegexOptions.IgnoreCase)) return false;
            }
            return true;
        }

        static readonly HashSet<string> NeverFromLocal = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "PATH", "PATHEXT", "COMSPEC", "SYSTEMROOT", "WINDIR", "CLIENT", "PROMPT", "TEMP", "TMP" };

        // runs user\beta\local.cmd in cmd.exe with the environment built so far and applies the variables it changed
        public void RunLocalCmd(Dictionary<string, string> e, Dictionary<string, string> cmdVars)
        {
            var f = pkg.P("user", "beta", "local.cmd");
            if (!File.Exists(f)) return;
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /s /c \"call \"" + f + "\" >nul 2>&1 & set\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, WorkingDirectory = pkg.Folder, StandardOutputEncoding = Encoding.Default };
            foreach (var kv in e) { if (kv.Value == null) psi.EnvironmentVariables.Remove(kv.Key); else psi.EnvironmentVariables[kv.Key] = kv.Value; }
            foreach (var kv in cmdVars) { if (kv.Value == null) psi.EnvironmentVariables.Remove(kv.Key); else psi.EnvironmentVariables[kv.Key] = kv.Value; }
            var before = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (System.Collections.DictionaryEntry kv in psi.EnvironmentVariables) before[(string)kv.Key] = (string)kv.Value;
            var after = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (var p = Process.Start(psi))
            {
                var outText = p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(15000)) { try { p.Kill(); } catch { } Log.Info("local.cmd did not finish - your own settings were not applied."); return; }
                foreach (var line in outText.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
                {
                    int eq = line.IndexOf('='); if (eq <= 0) continue;
                    after[line.Substring(0, eq)] = line.Substring(eq + 1);
                }
            }
            if (!after.ContainsKey("COMSPEC") && !after.ContainsKey("SystemRoot")) { Log.Info("local.cmd could not be read - your own settings were not applied."); return; }
            int n = 0;
            foreach (var kv in after)
            {
                if (NeverFromLocal.Contains(kv.Key) || cmdVars.ContainsKey(kv.Key)) continue;
                string old; if (before.TryGetValue(kv.Key, out old) && old == kv.Value) continue;
                e[kv.Key] = kv.Value; n++;
            }
            foreach (var k in before.Keys) if (!after.ContainsKey(k) && !NeverFromLocal.Contains(k) && !cmdVars.ContainsKey(k)) { e[k] = null; n++; }
            Log.Detail("local.cmd (run through cmd.exe): " + n + " setting(s) applied.");
        }

        public Dictionary<string, string> LocalCmd()
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var f = pkg.P("user", "beta", "local.cmd");
            if (!File.Exists(f)) return d;
            foreach (var line in File.ReadAllLines(f))
            {
                var m = Regex.Match(line, "^\\s*set\\s+\"?([A-Za-z0-9_]+)=([^\"]*)\"?\\s*$", RegexOptions.IgnoreCase);
                if (m.Success && !m.Groups[1].Value.Equals("PATH", StringComparison.OrdinalIgnoreCase)) d[m.Groups[1].Value] = m.Groups[2].Value.Length == 0 ? null : m.Groups[2].Value;
                else if (line.Trim().Length > 0 && !line.TrimStart().StartsWith("rem", StringComparison.OrdinalIgnoreCase) && !line.TrimStart().StartsWith("::"))
                    { }   // other lines (call, if ...) are run through cmd.exe at the start (GameEnv), not read here
            }
            return d;
        }

        // ---- test clients: v<number> channels whose exe is in <package>\<name> (label.txt = menu text) ----
        public List<Tuple<string, string>> TestClients()
        {
            var l = new List<Tuple<string, string>>();
            var f = pkg.P("user", "beta", "channels.txt");
            if (!File.Exists(f)) return l;
            foreach (var cn in File.ReadAllLines(f).Select(x => x.Trim().ToLowerInvariant()).Distinct())
            {
                if (!Regex.IsMatch(cn, "^v[0-9]+$") || l.Count >= 8 || !File.Exists(pkg.P(cn, Pkg.EmulatorExe))) continue;
                l.Add(Tuple.Create(cn, pkg.ReadLine1(cn, "label.txt") ?? (cn + " (test)")));
            }
            return l;
        }

        // ---- the start: the PyInstaller launcher with --two-instances --join <server>, environment as above ----
        public Process Start(Dictionary<string, string> env, string server, string client)
        {
            // 0.3.0: no PyInstaller launcher any more (Defender: Bearfoos.B!ml) - this exe starts the game itself
            // (GameStart, the same steps), as a child process exactly like PLAY-BETA.cmd calls it
            var self = Process.GetCurrentProcess().MainModule.FileName;
            var args = "--start-game --join " + server + " --root \"" + pkg.Folder + "\"" + (client == null ? "" : " --client " + client);
            var psi = new ProcessStartInfo(self, args) { UseShellExecute = false, WorkingDirectory = pkg.Folder };
            foreach (var kv in env) { if (kv.Value == null) psi.EnvironmentVariables.Remove(kv.Key); else psi.EnvironmentVariables[kv.Key] = kv.Value; }
            return Process.Start(psi);
        }
    }

    // ---- player name into the save: port of beta\set_name.ps1 (same checks: size, MD5, plain name field, backup) ----
    public static class SaveName
    {
        const int Off = 0x2271c, Len = 34, Size = 1048592;
        public static void Apply(Pkg pkg)
        {
            try
            {
                if (File.Exists(pkg.P("user", "beta", "no_set_name.txt"))) return;
                var name = pkg.ReadLine1("user", "beta", "name.txt");
                if (name == null || !Regex.IsMatch(name, "^[A-Za-z0-9_-]{1,24}$")) return;
                if (name.Length > 16) name = name.Substring(0, 16);
                var nw = new byte[Len]; var nb = Encoding.Unicode.GetBytes(name); Array.Copy(nb, nw, nb.Length);
                using (var md5 = MD5.Create())
                    foreach (var s in Directory.GetFiles(pkg.User, "S______0000_userdata0000", SearchOption.AllDirectories))
                    {
                        if (new FileInfo(s).Length != Size) continue;
                        var d = File.ReadAllBytes(s); int body = d.Length - 16;
                        var sum = md5.ComputeHash(d, 0, body);
                        bool ok = true; for (int i = 0; i < 16; i++) if (sum[i] != d[body + i]) { ok = false; break; }
                        if (!ok) { Log.Detail("Player name: save checksum unexpected - save left unchanged."); continue; }
                        // 2026-11-29 (as set_name.ps1): any readable UTF-16 name counts (Japanese, Cyrillic, emoji - before,
                        // only printable ASCII did, and those players showed as *** to others). Still "not a name field":
                        // a control char, 0xfffe / 0xffff, a non-zero unit after the terminator, a broken surrogate pair.
                        var cur = new StringBuilder(); bool end = false, hi = false;
                        for (int i = 0; i < Len; i += 2)
                        {
                            int c = d[Off + i] + 256 * d[Off + i + 1];
                            if (c == 0) { if (hi) { ok = false; break; } end = true; continue; }
                            if (end || c < 32 || (c >= 0x7f && c < 0xa0) || c >= 0xfffe) { ok = false; break; }
                            if (c >= 0xd800 && c <= 0xdbff) { if (hi) { ok = false; break; } hi = true; }
                            else if (c >= 0xdc00 && c <= 0xdfff) { if (!hi) { ok = false; break; } hi = false; }
                            else if (hi) { ok = false; break; }
                            cur.Append((char)c);
                        }
                        if (ok && hi) ok = false;
                        if (!ok) { Log.Detail("Player name: save layout unexpected - save left unchanged."); continue; }
                        if (cur.Length == 0 || cur.ToString() == name) continue;
                        var bdir = pkg.P("user", "beta", "save_backup"); Directory.CreateDirectory(bdir);
                        var prof = new DirectoryInfo(Path.GetDirectoryName(s)).Parent.Name; if (prof.Length > 8) prof = prof.Substring(0, 8);
                        File.Copy(s, Path.Combine(bdir, prof + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + Path.GetFileName(s)));
                        foreach (var old in new DirectoryInfo(bdir).GetFiles().OrderByDescending(f => f.LastWriteTime).Skip(10)) old.Delete();
                        Array.Copy(nw, 0, d, Off, Len);
                        sum = md5.ComputeHash(d, 0, body); Array.Copy(sum, 0, d, body, 16);
                        File.WriteAllBytes(s + ".tmp", d);
                        File.Copy(s + ".tmp", s, true); File.Delete(s + ".tmp");
                        Log.Info("Player name in game: " + name + " (was " + cur + ")");
                    }
            }
            catch (Exception e) { Log.Detail("Player name: not changed (" + e.Message + ")"); }
        }
    }

    // ---- Authenticode: the self-update only accepts a new exe signed like the running one (when the running one is signed)
    public static class Signature
    {
        [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
        static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid action, ref WINTRUST_DATA data);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WINTRUST_FILE_INFO { public uint cbStruct; public string pcwszFilePath; public IntPtr hFile; public IntPtr pgKnownSubject; }
        [StructLayout(LayoutKind.Sequential)]
        struct WINTRUST_DATA
        {
            public uint cbStruct; public IntPtr pPolicyCallbackData, pSIPClientData; public uint dwUIChoice, fdwRevocationChecks, dwUnionChoice;
            public IntPtr pFile; public uint dwStateAction; public IntPtr hWVTStateData, pwszURLReference; public uint dwProvFlags, dwUIContext; public IntPtr pSignatureSettings;
        }
        static readonly Guid GenericVerifyV2 = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        public static bool Valid(string file)
        {
            var fi = new WINTRUST_FILE_INFO { cbStruct = (uint)Marshal.SizeOf(typeof(WINTRUST_FILE_INFO)), pcwszFilePath = file };
            var p = Marshal.AllocHGlobal(Marshal.SizeOf(fi));
            try
            {
                Marshal.StructureToPtr(fi, p, false);
                var d = new WINTRUST_DATA { cbStruct = (uint)Marshal.SizeOf(typeof(WINTRUST_DATA)), dwUIChoice = 2 /* none */, dwUnionChoice = 1 /* file */, pFile = p, dwProvFlags = 0x40 /* cache only url retrieval */ };
                return WinVerifyTrust(new IntPtr(-1), GenericVerifyV2, ref d) == 0;
            }
            finally { Marshal.FreeHGlobal(p); }
        }
        static string Signer(string f) { try { return new X509Certificate2(X509Certificate.CreateFromSignedFile(f)).Subject; } catch { return null; } }
        public static bool SameSignerOrUnsigned(string running, string candidate)
        {
            var mine = Signer(running);
            if (mine == null) return true;                       // unsigned prototype: the SHA-256 from the pinned manifest is the check
            return Valid(candidate) && Signer(candidate) == mine;
        }
    }
}
