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
        // the game = the extracted folder (base\exefs\main or exefs\main), or a package file the emulator loads itself (.nup / .nsp / .xci)
        public static bool ValidGame(string g)
        {
            try
            {
                if (string.IsNullOrEmpty(g)) return false;
                g = g.Trim('"');
                if (Nup.IsPackageFile(g)) return true;
                return File.Exists(Path.Combine(g, "base", "exefs", "main"))
                    || File.Exists(Path.Combine(g, "exefs", "main"));
            }
            catch { return false; }
        }
        public static bool IsGameFile(string g) { return Nup.IsPackageFile(g); }
        // what the emulator is given with -g (DUSK_GAME)
        public static string GameMain(string g)
        {
            if (IsGameFile(g)) return g;
            var underBase = Path.Combine(g, "base", "exefs", "main");
            return File.Exists(underBase) ? underBase : Path.Combine(g, "exefs", "main");
        }
        // find regulation_nt.bin inside an extracted game folder (supports base\romfs, flat romfs, or root)
        public static string FindRegulationSource(string game)
        {
            foreach (var c in new[]
            {
                Path.Combine(game, "base", "romfs", "regulation_nt.bin"),
                Path.Combine(game, "romfs", "regulation_nt.bin"),
                Path.Combine(game, "regulation_nt.bin"),
            })
                if (File.Exists(c)) return c;
            return null;
        }
        // the user may pick the game folder itself, its parent, or base\ - find the folder that holds base\exefs\main (or exefs\main)
        public static string NormaliseGame(string picked)
        {
            var up = Path.GetDirectoryName(picked);
            if (Path.GetFileName(picked).Equals("base", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(up) && File.Exists(Path.Combine(up, "base", "exefs", "main"))) return up;
            if (ValidGame(picked)) return picked;
            try { foreach (var d in Directory.GetDirectories(picked)) if (ValidGame(d)) return d; } catch { }
            return null;
        }
        public Check Game() { return GameFolder != null ? Check.Good() : new Check { Problem = "Your game is not set.", Fix = "Pick your Network Test game folder or .nup file." }; }
        static string ExeOf(Process p) { try { return p.MainModule.FileName; } catch { return null; } }
        // true when a program file lies inside this package folder (the normal client or a test client)
        public static bool IsOurs(string exe, string folder)
        {
            if (string.IsNullOrEmpty(exe) || string.IsNullOrEmpty(folder)) return false;
            try { return Path.GetFullPath(exe).StartsWith(Path.GetFullPath(folder).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }
        // An emulator with a window blocks PLAY wherever it was started from. One WITHOUT a window is only ever closed when
        // it is this package's own; somebody else's emulator is never touched.
        public static bool EmulatorRunning(string folder)
        {
            foreach (var name in Pkg.EmulatorProcessNames)
            {
                foreach (var proc in Process.GetProcessesByName(name))
                {
                    try
                    {
                        // Reap lingering windowless zombie emulator processes (>10 s old with no visible game window)
                        // so players are never blocked from relaunching after a post-closeEvent teardown hang.
                        bool hasWin = GameStart.HasVisibleGameWindow(proc.Id);
                        if (!hasWin && !IsOurs(ExeOf(proc), folder)) continue;
                        if (!hasWin)
                        {
                            double ageSec = 0;
                            try { ageSec = (DateTime.Now - proc.StartTime).TotalSeconds; } catch { }
                            if (ageSec >= 10.0)
                            {
                                Log.Info("Reaping windowless zombie emulator process " + name + " (PID " + proc.Id + ", age " + (int)ageSec + "s).");
                                try { proc.Kill(); proc.WaitForExit(2000); } catch { }
                                continue;
                            }
                        }
                        return true;
                    }
                    catch { return true; }
                    finally { try { proc.Dispose(); } catch { } }
                }
            }
            return false;
        }
        public Check Package() { return Pkg.FindEmulator(pkg.Folder) != null ? Check.Good() : new Check { Problem = "The game files are not downloaded yet.", Fix = "They download by themselves after you connect." }; }
        public Check OnlinePlugin(string client = null)
        {
            var dir = string.IsNullOrEmpty(client) ? pkg.Folder : pkg.P(client);
            if (Pkg.FindPluginDll(dir) != null || Pkg.FindPluginDll(pkg.Folder) != null) return Check.Good();
            return new Check
            {
                Problem = "Required online plugin (" + Pkg.PluginDll + ") is missing.",
                Fix = "It downloads together with the game files."
            };
        }

        // Explicit allowlist for package template seeding into user\ (excludes scripts, executables, certs, and security-sensitive configs)
        static readonly HashSet<string> AllowedSeedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "config/qt-config.ini",
            "duskbloods_test/config.ini",
            "duskbloods_test/profile.json",
            "duskbloods_test/settings.ini",
        };
        static readonly HashSet<string> BlockedSeedExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".cmd", ".bat", ".ps1", ".psm1", ".psd1", ".exe", ".dll", ".vbs", ".vbe", ".js", ".jse",
            ".wsf", ".wsh", ".msi", ".scr", ".com", ".pif", ".hta", ".lnk", ".reg", ".pem", ".crt", ".cer", ".der", ".p7b", ".pfx"
        };
        static readonly HashSet<string> BlockedSeedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "nx2_switches.txt", "launch_env.txt", "launch_env.json", "beta_ca.pem", "ca.der",
            "pass.txt", "local.cmd", "local.env", "local.json", "server.txt", "relays.txt",
            "frontdoor.txt", "relay.txt", "channels.txt", "console.txt", "log_upload_on.txt", "no_log_upload.txt", "voice.ini"
        };

        public static bool IsAllowedSeedFile(string rel)
        {
            if (string.IsNullOrEmpty(rel)) return false;
            var norm = rel.Replace('\\', '/');
            if (!Files.SafeRelPath(norm)) return false;
            if (Files.IsProtectedTrustFile(norm)) return false;
            var name = Path.GetFileName(norm);
            var ext = Path.GetExtension(name);
            if (BlockedSeedNames.Contains(name) || BlockedSeedExts.Contains(ext)) return false;
            return AllowedSeedPaths.Contains(norm);
        }

        // ---- the steps between the checks and the start (all idempotent; nothing of the player's is overwritten) ----
        public void PrepareFolders(string game)
        {
            var seed = pkg.P("beta", "seed");
            if (Directory.Exists(seed) && !Files.IsReparsePoint(seed))
                foreach (var f in Directory.GetFiles(seed, "*", SearchOption.AllDirectories))
                {
                    if (!Files.ValidatePathNoReparse(seed, f)) continue;
                    var rel = f.Substring(seed.Length + 1);
                    if (!IsAllowedSeedFile(rel)) { Log.Detail("Seed file skipped (not in allowlist): " + rel); continue; }
                    var dst = pkg.P("user", rel);
                    if (!Files.ValidatePathNoReparse(pkg.User, dst)) continue;
                    if (File.Exists(dst)) continue;                     // only files that do not exist yet
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    File.Copy(f, dst);
                }
            foreach (var d in new[] { pkg.P("user", "duskbloods_test", "nand"), pkg.P("user", "duskbloods_test", "save"), pkg.P("user", "config"), pkg.P("user", "beta") })
                Directory.CreateDirectory(d);
            var bcat = pkg.P("user", "duskbloods_test", "nand", "system", "save", "bcat", "0400D1D02399A000", "Regulation");
            var reg = Path.Combine(bcat, "regulation_nt_1_0.bin");
            long regLen = 0;
            try { if (File.Exists(reg)) regLen = new FileInfo(reg).Length; } catch { regLen = 0; }
            bool validReg = regLen > 0;
            if (IsGameFile(game))
            {
                if (!validReg)
                {
                    Directory.CreateDirectory(bcat);
                    // a .nup stores regulation_nt.bin plainly; .nsp / .xci are encrypted (nothing to read here)
                    var isNup = Path.GetExtension(game).Equals(".nup", StringComparison.OrdinalIgnoreCase);
                    var data = isNup ? Nup.Extract(game, "regulation_nt.bin") : null;
                    if (data == null || data.Length == 0) throw new FileNotFoundException(isNup
                        ? "regulation_nt.bin could not be read from " + Path.GetFileName(game) + " - is it the Network Test .nup?"
                        : "A " + Path.GetExtension(game) + " file holds the game regulation encrypted. Start once with the extracted game folder or a .nup (it is kept afterwards).");
                    if (File.Exists(reg)) try { File.SetAttributes(reg, FileAttributes.Normal); } catch { }
                    File.WriteAllBytes(reg, data);
                }
            }
            else
            {
                var src = FindRegulationSource(game);
                if (src == null)
                {
                    if (!validReg) throw new FileNotFoundException("base\\romfs\\regulation_nt.bin is missing - is the game folder complete?");
                }
                else
                {
                    long srcLen = new FileInfo(src).Length;
                    if (!validReg || regLen != srcLen)
                    {
                        Directory.CreateDirectory(bcat);
                        if (File.Exists(reg)) try { File.SetAttributes(reg, FileAttributes.Normal); } catch { }
                        File.Copy(src, reg, true);
                    }
                }
            }
            // The game asks for regulation_nt_<its version>.bin. A bare game folder reports 1.0.0 (-> 1_0), a .nup / .nsp /
            // .xci or a folder with its control data reports 0.900.0 (-> 0_900): without that name, error 2122-0002.
            // Both names are kept, and also in the default portable user\nand\ (non-ASCII Windows paths fall back to it).
            if (File.Exists(reg))
            {
                var fbBcat = pkg.P("user", "nand", "system", "save", "bcat", "0400D1D02399A000", "Regulation");
                foreach (var copy in new[] { Path.Combine(bcat, "regulation_nt_0_900.bin"), Path.Combine(fbBcat, "regulation_nt_1_0.bin"), Path.Combine(fbBcat, "regulation_nt_0_900.bin") })
                    try
                    {
                        if (Files.Sha256(copy) == Files.Sha256(reg)) continue;
                        Directory.CreateDirectory(Path.GetDirectoryName(copy));
                        if (File.Exists(copy)) try { File.SetAttributes(copy, FileAttributes.Normal); } catch { }
                        File.Copy(reg, copy, true);
                    }
                    catch (Exception e) { Log.Info("Could not write " + Path.GetFileName(copy) + " (" + e.Message + "). The game may show error 2122-0002."); }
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

        // the game's environment: built from structured config (beta\launch_env.json / launch_env.txt + player overrides)
        // with an explicit allowlist of approved env vars (never executes PLAY-BETA.cmd or cmd.exe; blocks EDEN_NX2_PLUGIN).
        public Dictionary<string, string> GameEnv(string game, string server, string pass, string name, string lanIp, string client, string clientLabel, out string joinServer, out string source)
        {
            var vars = CmdVars(game, server, pass, name, lanIp, client, clientLabel);
            var env = BuildEnv(game, server, pass, name, lanIp, client, vars);
            var r = EnvParity.Run(pkg, vars);
            joinServer = server;
            source = "structured config";
            if (r != null)
            {
                foreach (var kv in r.Env)
                {
                    if (EnvParity.IsApprovedEnvVar(kv.Key)) env[kv.Key] = kv.Value;
                }
                if (!string.IsNullOrEmpty(r.Server) && IsValidServerEndpoint(r.Server)) joinServer = r.Server;
                source = r.Source + (r.Dropped > 0 ? " (" + r.Dropped + " disallowed entry(s) skipped)" : "");
            }
            env.Remove("EDEN_NX2_PLUGIN");
            return env;
        }

        // ---- environment: approved variables only, structured config (no cmd.exe execution) ----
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
            // package diagnostics from structured beta\launch_env.txt (allowlisted keys only, EDEN_NX2_PLUGIN blocked)
            int dropped;
            var diag = EnvParity.ParseKeyValueFile(pkg.P("beta", "launch_env.txt"), out dropped) ?? DefaultDiag();
            foreach (var kv in diag) if (EnvParity.IsApprovedEnvVar(kv.Key)) e[kv.Key] = kv.Value;
            var logMode = (pkg.ReadLine1("beta", "logging.txt") ?? "light").ToLowerInvariant();
            e["EDEN_NX2_LOG_SOCKETS"] = e["EDEN_NX2_DUSK_LOG_BYTES"] = e["EDEN_NX2_DUSK_LOG_RX"] = null;
            if (logMode == "full") { e["EDEN_NX2_LOG_SOCKETS"] = "1"; e["EDEN_NX2_DUSK_LOG_BYTES"] = "4096"; e["EDEN_NX2_DUSK_LOG_RX"] = "1"; }
            e["EDEN_NX2_DUSK_POS_LOG"] = null;
            if (logMode == "off") { foreach (var k in new[] { "EDEN_NX2_DUSK_CHR_WATCH", "EDEN_NX2_DUSK_ECHO_LOG", "EDEN_NX2_DUSK_PC_PROBE", "EDEN_NX2_DUSK_FORGE_WATCH" }) e[k] = null; e["EDEN_NX2_DUSK_POS_LOG"] = "0"; }
            // player overrides (structured local.json / local.env / plain set lines in local.cmd; NEVER invokes cmd.exe)
            string srvOut; int localDropped;
            foreach (var kv in EnvParity.ParsePlayerOverrides(pkg, server, out srvOut, out localDropped))
                if (EnvParity.IsApprovedEnvVar(kv.Key)) e[kv.Key] = kv.Value;
            e.Remove("EDEN_NX2_PLUGIN");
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

        public Dictionary<string, string> LocalCmd()
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var f = pkg.P("user", "beta", "local.cmd");
            if (!File.Exists(f) || Files.IsReparsePoint(f)) return d;
            foreach (var line in File.ReadAllLines(f))
            {
                var m = Regex.Match(line, "^\\s*set\\s+\"?([A-Za-z0-9_]+)=([^\"]*)\"?\\s*$", RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    var k = m.Groups[1].Value;
                    if (EnvParity.BlockedEnvVars.Contains(k)) continue;
                    if (EnvParity.IsApprovedEnvVar(k) || k.Equals("DUSK_LOBBY", StringComparison.OrdinalIgnoreCase) || k.Equals("DUSK_PARTY", StringComparison.OrdinalIgnoreCase))
                        d[k] = m.Groups[2].Value.Length == 0 ? null : m.Groups[2].Value;
                }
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
                if (!Regex.IsMatch(cn, "^v[0-9]+$") || l.Count >= 8 || Pkg.FindEmulator(pkg.P(cn)) == null) continue;
                l.Add(Tuple.Create(cn, pkg.ReadLine1(cn, "label.txt") ?? (cn + " (test)")));
            }
            return l;
        }

        // Strict validation of SERVER endpoint: host[:port] with no whitespace, quotes, or shell metacharacters
        public static bool IsValidServerEndpoint(string server)
        {
            if (string.IsNullOrEmpty(server) || server.Length > 255) return false;
            for (int i = 0; i < server.Length; i++)
            {
                char c = server[i];
                if (c <= 32 || c >= 127 || c == '"' || c == '\'' || c == '&' || c == '|' || c == ';'
                    || c == '<' || c == '>' || c == '%' || c == '^' || c == '!' || c == '$' || c == '`' || c == '\\' || c == '/')
                    return false;
            }
            string host = server;
            int port = -1;
            if (server.StartsWith("["))
            {
                int close = server.IndexOf(']');
                if (close <= 1) return false;
                host = server.Substring(1, close - 1);
                IPAddress ipv6;
                if (!IPAddress.TryParse(host, out ipv6) || ipv6.AddressFamily != AddressFamily.InterNetworkV6) return false;
                if (close + 1 < server.Length)
                {
                    if (server[close + 1] != ':' || !int.TryParse(server.Substring(close + 2), out port) || port < 1 || port > 65535) return false;
                }
                return true;
            }
            int colon = server.LastIndexOf(':');
            if (colon >= 0)
            {
                host = server.Substring(0, colon);
                var pStr = server.Substring(colon + 1);
                if (!int.TryParse(pStr, out port) || port < 1 || port > 65535) return false;
            }
            IPAddress ip;
            if (IPAddress.TryParse(host, out ip) && ip.AddressFamily == AddressFamily.InterNetwork) return true;
            return Regex.IsMatch(host, "^[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?(\\.[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?)*$");
        }

        // ---- the start: child process with strictly validated, properly quoted arguments ----
        public Process Start(Dictionary<string, string> env, string server, string client)
        {
            if (!IsValidServerEndpoint(server)) throw new ArgumentException("Invalid server endpoint: " + server, "server");
            if (client != null && !Regex.IsMatch(client, "^v[0-9]{1,4}$")) throw new ArgumentException("Invalid client name: " + client, "client");
            var self = Process.GetCurrentProcess().MainModule.FileName;
            var args = "--start-game --join \"" + server + "\" --root \"" + pkg.Folder + "\"" + (client == null ? "" : " --client \"" + client + "\"");
            var psi = new ProcessStartInfo(self, args) { UseShellExecute = false, WorkingDirectory = pkg.Folder };
            foreach (var kv in env)
            {
                if (!EnvParity.IsApprovedEnvVar(kv.Key)) continue;
                if (kv.Value == null) psi.EnvironmentVariables.Remove(kv.Key);
                else psi.EnvironmentVariables[kv.Key] = kv.Value;
            }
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

    // ---- Authenticode: self-update requires a valid Authenticode signature with revocation checking and pinned signer identity ----
    public static class Signature
    {
        [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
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
        const uint WTD_UI_NONE = 2;
        const uint WTD_REVOKE_WHOLECHAIN = 1;
        const uint WTD_CHOICE_FILE = 1;
        const uint WTD_STATEACTION_VERIFY = 1;
        const uint WTD_STATEACTION_CLOSE = 2;
        const uint WTD_REVOCATION_CHECK_CHAIN = 0x00000040;
        const uint WTD_LIFETIME_SIGNING_FLAG = 0x00000800;

        // Pinned SHA-256 hash of the expected Authenticode signing certificate's public key (SPKI / RawData).
        // Set to your release code-signing certificate's public key SHA-256 hex (64 lowercase hex chars).
        public static readonly string[] PinnedSignerPublicKeySha256 = new string[0];

        public static bool Valid(string file)
        {
            if (string.IsNullOrEmpty(file) || !File.Exists(file)) return false;
            var fi = new WINTRUST_FILE_INFO { cbStruct = (uint)Marshal.SizeOf(typeof(WINTRUST_FILE_INFO)), pcwszFilePath = file };
            var p = Marshal.AllocHGlobal(Marshal.SizeOf(fi));
            var d = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf(typeof(WINTRUST_DATA)),
                dwUIChoice = WTD_UI_NONE,
                fdwRevocationChecks = WTD_REVOKE_WHOLECHAIN,
                dwUnionChoice = WTD_CHOICE_FILE,
                pFile = p,
                dwStateAction = WTD_STATEACTION_VERIFY,
                dwProvFlags = WTD_REVOCATION_CHECK_CHAIN | WTD_LIFETIME_SIGNING_FLAG,
            };
            try
            {
                Marshal.StructureToPtr(fi, p, false);
                return WinVerifyTrust(new IntPtr(-1), GenericVerifyV2, ref d) == 0;
            }
            finally
            {
                d.dwStateAction = WTD_STATEACTION_CLOSE;
                try { WinVerifyTrust(new IntPtr(-1), GenericVerifyV2, ref d); } catch { }
                Marshal.FreeHGlobal(p);
            }
        }

        public static X509Certificate2 SignerCert(string f)
        {
            try { return new X509Certificate2(X509Certificate.CreateFromSignedFile(f)); } catch { return null; }
        }

        public static string PublicKeySha256(X509Certificate2 cert)
        {
            if (cert == null) return null;
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(cert.GetPublicKey())).Replace("-", "").ToLowerInvariant();
        }

        public static string CertSha256(X509Certificate2 cert)
        {
            if (cert == null) return null;
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(cert.RawData)).Replace("-", "").ToLowerInvariant();
        }

        // NEVER accepts an unsigned candidate even if the running executable is unsigned.
        // Verifies WinVerifyTrust (with chain revocation), X509Chain online revocation, and pinned signer identity (cert/key SHA-256).
        public static bool VerifyUpdateCandidate(string running, string candidate)
        {
            if (!Valid(candidate)) return false;
            using (var candCert = SignerCert(candidate))
            {
                if (candCert == null) return false;
                // Defense-in-depth online revocation check via X509Chain
                using (var chain = new X509Chain())
                {
                    chain.ChainPolicy.RevocationMode = X509RevocationMode.Online;
                    chain.ChainPolicy.RevocationFlag = X509RevocationFlag.EntireChain;
                    chain.ChainPolicy.UrlRetrievalTimeout = TimeSpan.FromSeconds(10);
                    if (!chain.Build(candCert)) return false;
                }
                var candKeyHash = PublicKeySha256(candCert);
                var candCertHash = CertSha256(candCert);
                // If explicit pinned signer key hashes are configured, candidate MUST match one of them
                if (PinnedSignerPublicKeySha256.Length > 0)
                {
                    if (!PinnedSignerPublicKeySha256.Any(h => string.Equals(h, candKeyHash, StringComparison.OrdinalIgnoreCase)
                                                            || string.Equals(h, candCertHash, StringComparison.OrdinalIgnoreCase)))
                        return false;
                }
                else
                {
                    // Otherwise require running exe to ALSO be signed and match its public key & cert SHA-256
                    using (var runCert = SignerCert(running))
                    {
                        if (runCert == null) return false;
                        if (!string.Equals(PublicKeySha256(runCert), candKeyHash, StringComparison.OrdinalIgnoreCase)) return false;
                        if (!string.Equals(CertSha256(runCert), candCertHash, StringComparison.OrdinalIgnoreCase)) return false;
                    }
                }
                return true;
            }
        }
    }
}
