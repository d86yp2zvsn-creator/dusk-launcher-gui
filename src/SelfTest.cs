// SelfTest.cs - offline checks (Duskbloods.exe --selftest): updater safety rules, sign-in files, env, save name.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace DuskLauncher
{
    static class SelfTest
    {
        static int fails, passes;
        // a minimal .nup in the container format Nup.cs reads: header "NUP\x01", toc_offset / toc_size at 8 / 16; TOC magic
        // "TOC\x01", 0 packages, 0 dirs, 2 files, name pool; records 0x50 bytes (name_at, name_len, size, offset, stored, sha256, codec)
        static byte[] MockNup(byte[] reg, string mainSha)
        {
            var main = Encoding.ASCII.GetBytes("not the real game code");
            var names = Encoding.UTF8.GetBytes("mainregulation_nt.bin");
            long dataAt = 0x80, regAt = dataAt + main.Length, tocAt = regAt + reg.Length;
            int count = 2, pool = 0x30 + count * 0x50;
            var toc = new byte[pool + names.Length];
            Array.Copy(BitConverter.GetBytes(0x01434F54u), 0, toc, 0, 4);
            Array.Copy(BitConverter.GetBytes((ulong)count), 0, toc, 16, 8);
            Array.Copy(BitConverter.GetBytes((ulong)pool), 0, toc, 24, 8);
            Array.Copy(names, 0, toc, pool, names.Length);
            Action<int, int, int, long, long, byte[]> rec = (i, nameAt, nameLen, size, off, sha) =>
            {
                int r = 0x30 + i * 0x50;
                Array.Copy(BitConverter.GetBytes((uint)nameAt), 0, toc, r, 4); Array.Copy(BitConverter.GetBytes((uint)nameLen), 0, toc, r + 4, 4);
                Array.Copy(BitConverter.GetBytes((ulong)size), 0, toc, r + 8, 8); Array.Copy(BitConverter.GetBytes((ulong)off), 0, toc, r + 16, 8);
                Array.Copy(BitConverter.GetBytes((ulong)size), 0, toc, r + 24, 8); Array.Copy(sha, 0, toc, r + 0x20, 32);
            };
            Func<string, byte[]> hex = h => Enumerable.Range(0, 32).Select(k => Convert.ToByte(h.Substring(k * 2, 2), 16)).ToArray();
            byte[] regSha; using (var h = SHA256.Create()) regSha = h.ComputeHash(reg);
            rec(0, 0, 4, main.Length, dataAt, hex(mainSha));
            rec(1, 4, names.Length - 4, reg.Length, regAt, regSha);
            var head = new byte[0x80];
            head[0] = (byte)'N'; head[1] = (byte)'U'; head[2] = (byte)'P'; head[3] = 1;
            Array.Copy(BitConverter.GetBytes((ulong)tocAt), 0, head, 8, 8); Array.Copy(BitConverter.GetBytes((ulong)toc.Length), 0, head, 16, 8);
            return head.Concat(main).Concat(reg).Concat(toc).ToArray();
        }

        static void T(string what, bool ok) { if (ok) passes++; else fails++; Console.WriteLine((ok ? "PASS " : "FAIL ") + what); }

        // DuskSelftest.exe tls <right-ca.pem> <wrong-ca.pem> <port>: a local TLS test server (127.0.0.1) only
        static void Tls(string ca, string wrong, int port)
        {
            var api = new BetaHttps(ca) { Door = new FrontDoor("127.0.0.1", port) };
            var r = api.Post("/checkin", new Dictionary<string, object> { { "pass", "p\"q" } });
            T("tls: pinned CA accepted, chunked JSON read (" + r.Error + ")", r.Ok && J.Str(r.Json, "name") == "tlstest");
            T("tls: Host header carries the SNI name + port", J.Str(r.Json, "host_seen") == BetaHttps.Sni + ":" + port);
            T("tls: JSON body escaped correctly", J.Str(r.Json, "pass_seen") == "p\"q");
            T("tls: GET /hello", api.Get("/hello").Status == 200);
            var f = Path.Combine(Path.GetTempPath(), "dusk_tls_dl.bin");
            int code = api.Download("/update/file", new Dictionary<string, object> { { "path", "x" } }, f, 30);
            T("tls: 1 MB download with Content-Length", code == 200 && new FileInfo(f).Length == 1048576);
            File.Delete(f);
            var bad = new BetaHttps(wrong) { Door = new FrontDoor("127.0.0.1", port) };
            var rb = bad.Post("/checkin", new Dictionary<string, object>());
            T("tls: a server under ANOTHER CA is refused (" + rb.Error + ")", rb.Status == 0);
        }

        static bool ReadPreset(Pkg pkg, string localCmd)
        {
            File.WriteAllText(pkg.P("user", "beta", "local.cmd"), localCmd);
            var d = new Launch(pkg).LocalCmd();
            string a, b;
            return d.TryGetValue("DUSK_LOBBY", out a) && a == "night7" && d.TryGetValue("DUSK_PARTY", out b) && b == "duo,fill";
        }

        // DuskSelftest.exe verify <package folder>: READ-ONLY check against the real front door with the package's own
        // pass: /hello, /starter/manifest, /update/manifest (package channel + the v<n> channels in channels.txt).
        // No check-in, no download, no file written. Prints no pass and no address (front doors by number only).
        static void Verify(string folder)
        {
            var pkg = new Pkg(folder);
            var api = new BetaHttps(pkg.CaPem);
            var si = new Signin(pkg, api);
            var doors = si.FrontDoors();
            T("verify: package names " + doors.Count + " front door(s)", doors.Count > 0);
            foreach (var d in doors) { api.Door = d; var h = api.Get("/hello"); Console.WriteLine("     " + d + ": /hello answer " + h.Status + (h.Status == 0 ? " (" + (h.Error ?? "").Split(':')[0] + ")" : "")); }
            si.SelectFrontDoor();
            T("verify: TLS to the beta server with the pinned CA (" + api.Door + ")", api.Get("/hello").Status == 200);
            var sm = api.Post("/starter/manifest", new Dictionary<string, object>());
            T("verify: starter manifest", sm.Ok);
            if (sm.Ok)
                foreach (var kv in J.Dict(sm.Json, "files") ?? new Dictionary<string, object>())
                {
                    var sha = J.Str(kv.Value as Dictionary<string, object>, "sha256");
                    Console.WriteLine("     starter " + kv.Key + (Files.Sha256(pkg.P(kv.Key.Replace('/', '\\'))) == sha ? " = same" : " - differs (would update)"));
                }
            var pass = File.Exists(pkg.PassFile) ? File.ReadAllText(pkg.PassFile).Trim() : null;
            T("verify: the package has a pass (not shown)", !string.IsNullOrEmpty(pass));
            if (string.IsNullOrEmpty(pass)) return;
            var chans = new List<Tuple<string, string>>();
            var own = pkg.ReadLine1("beta", "channel.txt");
            if (!string.IsNullOrEmpty(own)) chans.Add(Tuple.Create(own, pkg.Folder));
            var chf = pkg.P("user", "beta", "channels.txt");
            if (File.Exists(chf))
                foreach (var c in File.ReadAllLines(chf).Select(x => x.Trim().ToLowerInvariant()).Distinct())
                    if (System.Text.RegularExpressions.Regex.IsMatch(c, "^v[0-9]{1,4}$")) chans.Add(Tuple.Create(c, pkg.P(c)));
            foreach (var ch in chans)
            {
                var m = api.Post("/update/manifest", new Dictionary<string, object> { { "pass", pass }, { "channel", ch.Item1 } });
                T("verify: update manifest of channel " + ch.Item1 + " (answer " + m.Status + ")", m.Ok);
                if (!m.Ok) continue;
                int same = 0, differ = 0, unsafeRel = 0; long bytes = 0; var names = new List<string>();
                foreach (var kv in J.Dict(m.Json, "files") ?? new Dictionary<string, object>())
                {
                    if (!Files.SafeRel(kv.Key)) { unsafeRel++; continue; }
                    var meta = kv.Value as Dictionary<string, object>;
                    var local = Path.Combine(ch.Item2, kv.Key.Replace('/', '\\'));
                    if (ch.Item2 == pkg.Folder && kv.Key == "PLAY-BETA.cmd" && File.Exists(local + ".new")) local += ".new";
                    if (Files.Sha256(local) == J.Str(meta, "sha256")) same++; else { differ++; bytes += J.Long(meta, "size"); if (names.Count < 12) names.Add(kv.Key); }
                }
                Console.WriteLine(string.Format("     {0}: {1} file(s) up to date, {2} would update ({3:0.0} MB){4}; {5} removed listed; {6} refused path(s)",
                    ch.Item1, same, differ, bytes / 1048576.0, names.Count > 0 ? ": " + string.Join(", ", names) : "", J.List(m.Json, "removed").Count, unsafeRel));
            }
            var la = new Launch(pkg);
            Console.WriteLine("     checks: package " + la.Package().Ok + ", game folder " + la.Game().Ok + ", keys " + la.Keys().Ok + ", path " + la.PathLength().Ok + ", test clients " + la.TestClients().Count + ", local.cmd plain " + la.LocalCmdIsPlain());
        }

        // DuskSelftest.exe parity <PLAY-BETA.cmd>: the game environment the launcher builds == what that cmd sets, on a
        // mock package (documentation addresses, fake pass). Covers the owner's bug of 2026-11-27 (net://:27030/lab).
        static void Parity(string playBeta)
        {
            var dir = MockApi.MakeMockPackage(signedIn: true);
            var pkg = new Pkg(dir);
            File.Copy(playBeta, pkg.P("PLAY-BETA.cmd"), true);
            File.WriteAllText(pkg.P("user", "beta", "relay.txt"), "192.0.2.1 27030 str:mock-a");
            File.WriteAllText(pkg.P("user", "beta", "console.txt"), "0123456789abcdef0123456789abcdef");
            File.WriteAllText(pkg.P("v42", "client_env.cmd"), "set \"EDEN_NX2_DUSK_VOICE=1\"\r\necho v42 test client\r\n");
            var la = new Launch(pkg);
            string game = la.GameFolder, srv = "192.0.2.9", join, src;
            Func<string, Dictionary<string, string>> builtIn = client =>
                la.BuildEnv(game, srv, "mock-pass-0000", "nightwalker", "192.0.2.10", client, la.CmdVars(game, srv, "mock-pass-0000", "nightwalker", "192.0.2.10", client, client));
            Func<Dictionary<string, string>, string> share = e => { string v; return e.TryGetValue("EDEN_NX2_DUSK_SHARE", out v) ? v : null; };

            // 1. no local.cmd: the package's cmd and the built-in copy agree on every DUSK_* / EDEN_* variable
            var pe = la.GameEnv(game, srv, "mock-pass-0000", "nightwalker", "192.0.2.10", null, null, out join, out src);
            T("parity: env taken from the package's PLAY-BETA.cmd (" + src + ")", src.StartsWith("PLAY-BETA.cmd"));
            T("parity: share = the picked relay, host not empty (" + share(pe) + ")", share(pe) == "net://192.0.2.1:27030/lab");
            var be = builtIn(null);
            var keys = new HashSet<string>(pe.Keys.Concat(be.Keys).Where(EnvParity.IsGameVar), StringComparer.OrdinalIgnoreCase);
            var diff = new List<string>();
            foreach (var k in keys.OrderBy(k => k))
            {
                string a, b; pe.TryGetValue(k, out a); be.TryGetValue(k, out b);
                if (a != b) diff.Add(k + ": cmd=" + (a ?? "(unset)") + " | built-in=" + (b ?? "(unset)"));
            }
            foreach (var d in diff) Console.WriteLine("     differs " + d);
            T("parity: built-in fallback == PLAY-BETA.cmd (" + diff.Count + " difference(s))", diff.Count == 0);
            T("parity: token + self key + console ticket", pe["EDEN_NX2_DUSK_TOKEN"] == "mock-pass-0000" && pe["EDEN_NX2_DUSK_SELF_KEY"] == "nightwalker" && pe["EDEN_NX2_DUSK_CONSOLE"] == "0123456789abcdef0123456789abcdef");
            T("parity: join = front door", join == srv);

            // 2. the owner's local.cmd: %SERVER% in the share line + client_env.cmd of the picked client
            File.WriteAllText(pkg.P("user", "beta", "local.cmd"), "@rem mine\r\nset \"EDEN_NX2_DUSK_SHARE=net://%SERVER%:27030/lab\"\r\n" +
                "if defined CLIENT if exist \"%~dp0..\\..\\%CLIENT%\\client_env.cmd\" call \"%~dp0..\\..\\%CLIENT%\\client_env.cmd\"\r\n");
            var oe = la.GameEnv(game, srv, "mock-pass-0000", "nightwalker", "192.0.2.10", "v42", "v42 test", out join, out src);
            T("owner local.cmd: share uses SERVER = the front door (" + share(oe) + ")", share(oe) == "net://192.0.2.9:27030/lab");
            string voice; T("owner local.cmd: client_env.cmd of the picked client applied", oe.TryGetValue("EDEN_NX2_DUSK_VOICE", out voice) && voice == "1");
            var oe2 = la.GameEnv(game, srv, "mock-pass-0000", "nightwalker", "192.0.2.10", null, null, out join, out src);
            T("owner local.cmd: normal client gets no test-client settings", !oe2.ContainsKey("EDEN_NX2_DUSK_VOICE") || oe2["EDEN_NX2_DUSK_VOICE"] == null);
            var ob = builtIn("v42");
            T("owner local.cmd, built-in fallback: same share + client setting (" + share(ob) + ")", share(ob) == "net://192.0.2.9:27030/lab" && ob.ContainsKey("EDEN_NX2_DUSK_VOICE") && ob["EDEN_NX2_DUSK_VOICE"] == "1");
            T("no pass in the temp folder", !Directory.GetFiles(Path.GetTempPath(), "dusk_env_*.cmd").Any());
        }

        // DuskSelftest.exe startplan <root> <join> [client] <out.json>: GameStart.Prepare only (no process started); the
        // parity test (tests\start_parity.py) compares this with the original play_two_zerotier.py
        static int StartPlan(string root, string join, string client, string outFile)
        {
            var plan = GameStart.Prepare(root, client, join, Environment.GetEnvironmentVariables(), DateTime.Now);
            var o = new Dictionary<string, object> { { "error", plan.Error } };
            if (plan.Error == null)
            {
                o["argv"] = new object[] { plan.Exe, "-g", plan.Args.Substring(3).Trim('"') };
                o["cwd"] = plan.Cwd; o["run"] = plan.Run; o["env"] = plan.Env;
                o["stdout"] = plan.ConsoleLog;
            }
            File.WriteAllText(outFile, J.Write(o));
            return plan.Error == null ? 0 : 1;
        }

        public static int Run(string[] args = null)
        {
            if (args != null && args.Length >= 4 && args[0] == "startplan")
                return StartPlan(args[1], args[2], args.Length == 5 ? args[3] : null, args[args.Length - 1]);
            if (args != null && args.Length == 2 && args[0] == "parity")
            {
                try { Parity(args[1]); } catch (Exception e) { fails++; Console.WriteLine("FAIL " + e); }
                Console.WriteLine(passes + " passed, " + fails + " failed");
                return fails == 0 ? 0 : 1;
            }
            if (args != null && args.Length == 2 && args[0] == "verify")
            {
                try { Verify(args[1]); } catch (Exception e) { fails++; Console.WriteLine("FAIL " + e.GetType().Name); }
                Console.WriteLine(passes + " passed, " + fails + " failed");
                return fails == 0 ? 0 : 1;
            }
            if (args != null && args.Length == 4 && args[0] == "tls")
            {
                try { Tls(args[1], args[2], int.Parse(args[3])); } catch (Exception e) { fails++; Console.WriteLine("FAIL " + e); }
                Console.WriteLine(passes + " passed, " + fails + " failed");
                return fails == 0 ? 0 : 1;
            }
            try { Body(); } catch (Exception e) { fails++; Console.WriteLine("FAIL exception: " + e); }
            Console.WriteLine(passes + " passed, " + fails + " failed");
            return fails == 0 ? 0 : 1;
        }

        static void Body()
        {
            // manifest path rules (= beta_signin.ps1)
            T("SafeRel normal file", Files.SafeRel("beta/relays.txt"));
            T("SafeRel refuses ..", !Files.SafeRel("beta/../user/pass.txt") && !Files.SafeRel("../x"));
            T("SafeRel refuses user/", !Files.SafeRel("user/beta/pass.txt") && !Files.SafeRel("USER/x") && !Files.SafeRel("user"));
            T("SafeRel refuses drive / rooted", !Files.SafeRel("C:/Windows/x") && !Files.SafeRel("/etc/x"));
            T("SafeRel allows userdata-like names", Files.SafeRel("users.txt") && Files.SafeRel("beta/user.txt"));

            var dir = MockApi.MakeMockPackage(signedIn: true);
            var pkg = new Pkg(dir);
            var api = new MockApi(pkg);
            var si = new Signin(pkg, api) { SkipPing = true };
            File.WriteAllText(pkg.P("PLAY-BETA.cmd"), "@echo off\r\nset \"SERVER=192.0.2.9\"\r\n");
            var doors = si.FrontDoors();
            T("front doors: relays.txt first, PLAY-BETA.cmd SERVER last", doors.Count == 2 && doors[0].Addr == "192.0.2.1" && doors[1].Addr == "192.0.2.9");
            T("front door names carry no address", !doors[0].ToString().Contains("192."));
            si.SelectFrontDoor();

            // check-in writes the same files beta_signin.ps1 writes
            var ck = si.Checkin("night7");
            T("checkin ok + name", ck.Ok && ck.Name == "nightwalker");
            T("frontdoor.txt / console.txt / channels.txt / relay.txt written",
              File.Exists(pkg.P("user", "beta", "frontdoor.txt")) && File.ReadAllText(pkg.P("user", "beta", "console.txt")) == "0123456789abcdef0123456789abcdef"
              && File.ReadAllLines(pkg.P("user", "beta", "channels.txt")).Contains("v42") && File.ReadAllText(pkg.P("user", "beta", "relay.txt")).StartsWith("192.0.2.1 27030 str:mock-a"));
            si.Checkin("");
            T("setup only: the launcher's check-in carries no lobby code", api.Lobby == "");

            // Voice & Audio: voice.ini -> the voice engine's variables (formats of dusk_voice_engine.cpp)
            var vs0 = VoiceSettings.Load(pkg);
            var e0 = new Dictionary<string, string>(); vs0.AddEnv(e0, false);
            T("voice: nothing passed before the player saved the page", !vs0.Saved && e0.Count == 0);
            new VoiceSettings { On = true, In = "Microphone (USB Headset)", Out = "", MicVolume = 250, Volume = 80, Ptt = "f5", Mode = "vad", SysProc = false, Pan = -1, MicTest = true }.Save(pkg);
            var vs = VoiceSettings.Load(pkg); var ev = new Dictionary<string, string>(); vs.AddEnv(ev, false);
            var iniText = File.ReadAllText(pkg.P("user", "beta", "voice.ini"));
            T("voice: file in the game's format ([voice] enabled / mode / ptt_key / volume / mic_volume / input / output / system_processing / pan / mic_test)",
              iniText.StartsWith("[voice]\r\n") && iniText.Contains("enabled=1\r\n") && iniText.Contains("mode=vad\r\n") && iniText.Contains("ptt_key=F5\r\n")
              && iniText.Contains("volume=80\r\n") && iniText.Contains("mic_volume=250\r\n") && iniText.Contains("input=Microphone (USB Headset)\r\n")
              && iniText.Contains("output=\r\n") && iniText.Contains("system_processing=0\r\n") && iniText.Contains("pan=-1\r\n") && iniText.Contains("mic_test=1\r\n")
              && !File.Exists(pkg.P("user", "beta", "voice.ini.tmp")));
            T("voice: saved + read back", vs.Saved && vs.In == "Microphone (USB Headset)" && vs.MicVolume == 250 && vs.Ptt == "F5" && vs.Mode == "vad" && !vs.SysProc && vs.Pan == -1 && vs.MicTest);
            T("voice: env as the engine reads it", ev["EDEN_NX2_DUSK_VOICE"] == "1" && ev["EDEN_NX2_DUSK_VOICE_IN"] == "Microphone (USB Headset)" && ev["EDEN_NX2_DUSK_VOICE_OUT"] == null
              && ev["EDEN_NX2_DUSK_VOICE_MIC_VOLUME"] == "250" && ev["EDEN_NX2_DUSK_VOICE_VOLUME"] == "80" && ev["EDEN_NX2_DUSK_VOICE_PTT"] == "F5"
              && ev["EDEN_NX2_DUSK_VOICE_MODE"] == "vad" && ev["EDEN_NX2_DUSK_VOICE_SYSPROC"] == "0" && ev["EDEN_NX2_DUSK_VOICE_PAN"] == "-1" && ev["EDEN_NX2_DUSK_VOICE_MICTEST"] == "1");
            File.WriteAllText(pkg.P("user", "beta", "voice.ini"), "voice=0\r\nmic_volume=999\r\nvolume=-5\r\nptt=ESC\r\nmode=xyz\r\npan=7\r\n");
            var vb = VoiceSettings.Load(pkg); var eb = new Dictionary<string, string>(); vb.AddEnv(eb, false);
            T("voice: launcher 0.2.1 file still read; out-of-range clamped, bad values keep the default, an unknown mode is kept", !vb.On && eb["EDEN_NX2_DUSK_VOICE"] == "0" && vb.MicVolume == 400 && vb.Volume == 0 && vb.Ptt == "B" && vb.Mode == "xyz" && vb.Pan == 1);
            // the game's own rewrite (after /vol etc.): comments after values, unknown keys, a bad value
            foreach (var m in new[] { "toggle", "hold", "ptt", "vad", "future_mode" })
            {
                File.WriteAllText(pkg.P("user", "beta", "voice.ini"), "[voice]\r\nenabled=1\r\nmode=" + m + "\r\nptt_key=F5\r\n");
                var vm = VoiceSettings.Load(pkg); var em = new Dictionary<string, string>(); vm.AddEnv(em, true);
                vm.Volume = 77; vm.Save(pkg);   // a change of something else (as the window does)
                T("voice: game-written mode=" + m + " kept on save + passed as it is", File.ReadAllText(pkg.P("user", "beta", "voice.ini")).Contains("\r\nmode=" + m + "\r\n") && em["EDEN_NX2_DUSK_VOICE_MODE"] == m);
            }
            T("voice: talk mode kinds (hold = ptt, toggle, vad, unknown = none)", VoiceSettings.ModeKind("hold") == "ptt" && VoiceSettings.ModeKind("PTT") == "ptt" && VoiceSettings.ModeKind("toggle") == "toggle" && VoiceSettings.ModeKind("vad") == "vad" && VoiceSettings.ModeKind("future_mode") == null);
            File.WriteAllText(pkg.P("user", "beta", "voice.ini"), "[voice]\r\nenabled=0\r\nmode=ptt\r\nptt_key=MOUSE4\r\nvolume=150   (voice output 0..200)\r\nmic_volume=abc\r\ninput=Realtek\r\nfuture_key=7\r\n");
            var vg = VoiceSettings.Load(pkg);
            T("voice: the game's file read (comment after a value, unknown key ignored, bad value keeps the old one)", !vg.On && vg.Ptt == "MOUSE4" && vg.Volume == 150 && vg.MicVolume == 100 && vg.In == "Realtek");
            var eg = new Dictionary<string, string>(); vg.AddEnv(eg, true);
            T("voice: off + client reads voice.ini -> the engine is NOT switched off at start (can be turned on in the game)", !eg.ContainsKey("EDEN_NX2_DUSK_VOICE"));
            var eo = new Dictionary<string, string>(); vg.AddEnv(eo, false);
            T("voice: off + older client -> EDEN_NX2_DUSK_VOICE=0", eo["EDEN_NX2_DUSK_VOICE"] == "0");
            T("voice: game keys flagged (A, 7), free keys not (B, F5, MOUSE4)", VoiceSettings.IsGameKey("a") && VoiceSettings.IsGameKey("7") && !VoiceSettings.IsGameKey("B") && !VoiceSettings.IsGameKey("F5") && !VoiceSettings.IsGameKey("MOUSE4"));
            // atomic save while the "game" holds the file open for reading (shared, like its 2 s re-read)
            using (var hold = new FileStream(pkg.P("user", "beta", "voice.ini"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                bool saved = true; try { new VoiceSettings { Volume = 42 }.Save(pkg); } catch { saved = false; }
                T("voice: atomic save works while the game has the file open", saved && VoiceSettings.Load(pkg).Volume == 42);
            }
            // the window, live: write on change, show the game's rewrite, Undo (no microphone opened)
            new VoiceSettings { Volume = 90, Ptt = "B" }.Save(pkg);
            var before = File.ReadAllText(pkg.P("user", "beta", "voice.ini"));
            string vcheck;
            using (var vfm = new VoiceForm(pkg, "test") { StartMeter = false }) vcheck = vfm.SelfCheck();
            T("voice window: change written at once, game's rewrite shown, Undo restores (" + (vcheck ?? "ok") + ")", vcheck == null && File.ReadAllText(pkg.P("user", "beta", "voice.ini")) == before);
            var iniProbe = Path.Combine(Path.GetTempPath(), "dusk_voiceini_probe.bin");
            File.WriteAllBytes(iniProbe, Enumerable.Repeat((byte)0, 4096).Concat(Encoding.Unicode.GetBytes("user/beta/voice.ini")).ToArray());
            T("voice: a client that reads voice.ini is recognised (UTF-16 name)", VoiceSettings.ClientReadsVoiceIni(iniProbe) == true);
            File.Delete(iniProbe);
            File.Delete(pkg.P("user", "beta", "voice.ini"));
            var hasVoiceExe = Path.Combine(Path.GetTempPath(), "dusk_voice_probe.bin");
            File.WriteAllBytes(hasVoiceExe, Enumerable.Repeat((byte)7, (1 << 20) - 5).Concat(Encoding.ASCII.GetBytes("xxEDEN_NX2_DUSK_VOICE_PTT")).ToArray());   // across a 1 MB read boundary
            T("voice: a client with voice is recognised (name across a read boundary)", VoiceSettings.ClientHasVoice(hasVoiceExe) == true);
            File.WriteAllBytes(hasVoiceExe, Enumerable.Repeat((byte)7, 3 << 20).ToArray());
            T("voice: a client without voice is recognised", VoiceSettings.ClientHasVoice(hasVoiceExe) == false);
            File.Delete(hasVoiceExe);
            var mics = Audio.Devices(1); var outs = Audio.Devices(0);
            Console.WriteLine("     audio devices here: " + mics.Count + " microphone(s), " + outs.Count + " output(s); defaults marked: " + (mics.Count(d => d.IsDefault) + outs.Count(d => d.IsDefault)));
            T("audio: Windows device list works (outputs found)", outs.Count > 0 && outs.All(d => !string.IsNullOrEmpty(d.Name)));
            T("audio: WinMM buffer ring works (200 ms of silence, no sound)", Audio.SilentOutputCheck() == null);
            if (outs.Count > 0) T("audio: the WinMM output of a listed device is found by name", Audio.WinMmOut(outs[0].Name) != 0xFFFFFFFF);

            // updater (the launcher's own file is handled beside the RUNNING exe: here the package folder)
            SelfUpdate.ExePath = pkg.P(SelfUpdate.ExeName);
            var up = new Updater(pkg, api);
            api.ChannelFiles["beta/new.txt"] = Encoding.UTF8.GetBytes("new file");
            api.ChannelFiles["PLAY-BETA.cmd"] = Encoding.UTF8.GetBytes("@echo off\r\nrem new\r\n");
            api.ChannelFiles[SelfUpdate.ExeName] = Encoding.UTF8.GetBytes("new launcher");
            api.ChannelFiles["user/beta/pass.txt"] = Encoding.UTF8.GetBytes("EVIL");
            api.ChannelFiles["beta/../user/beta/pass.txt"] = Encoding.UTF8.GetBytes("EVIL");
            File.WriteAllText(pkg.P("beta", "old.txt"), "old");
            api.Removed.Add("beta/old.txt"); api.Removed.Add("user/beta/pass.txt");
            var ok = up.UpdateChannel("mock-pass-0000");
            T("update: new file placed", File.ReadAllText(pkg.P("beta", "new.txt")) == "new file");
            T("update: running PLAY-BETA.cmd -> .new", File.Exists(pkg.P("PLAY-BETA.cmd.new")) && File.ReadAllText(pkg.P("PLAY-BETA.cmd")).Contains("SERVER"));
            T("update: launcher exe -> .new", File.Exists(pkg.P(SelfUpdate.ExeName + ".new")) && !File.Exists(pkg.P(SelfUpdate.ExeName)));
            T("update: user\\ never written", File.ReadAllText(pkg.PassFile) == "mock-pass-0000");
            T("update: no removals while a .new waits", File.Exists(pkg.P("beta", "old.txt")));
            File.Delete(pkg.P("PLAY-BETA.cmd.new")); File.Delete(pkg.P(SelfUpdate.ExeName + ".new"));
            api.ChannelFiles.Remove("PLAY-BETA.cmd"); api.ChannelFiles.Remove(SelfUpdate.ExeName);
            up.UpdateChannel("mock-pass-0000");
            T("update: removed file deleted, user\\ kept", !File.Exists(pkg.P("beta", "old.txt")) && File.Exists(pkg.PassFile));
            int calls = api.Calls.Count(c => c.StartsWith("DL "));
            up.UpdateChannel("mock-pass-0000");
            T("update: nothing downloaded when up to date", api.Calls.Count(c => c.StartsWith("DL ")) == calls);
            up.UpdateExtraClients("mock-pass-0000", new[] { "v42", "testers", "V42", "../x" });
            T("extra client: channel_files.txt in <pkg>\\v42 only", File.Exists(pkg.P("v42", "channel_files.txt")) && !Directory.Exists(pkg.P("testers")));

            // redeem: the name is asked only when the code has none
            File.Delete(pkg.PassFile);
            var r1 = si.Redeem("DUSK-AAAA-BBBB-CCCC", null);
            T("redeem without name -> NeedName, code not used", r1.NeedName && !File.Exists(pkg.PassFile));
            var r2 = si.Redeem("DUSK-AAAA-BBBB-CCCC", "nightwalker");
            T("redeem with name -> pass saved", r2.Ok && File.ReadAllText(pkg.PassFile) == "mock-pass-0000");
            var acl = File.GetAccessControl(pkg.PassFile);
            T("pass file: inheritance cut (only this user / SYSTEM / Administrators)", acl.AreAccessRulesProtected);
            T("name rules", Signin.ValidName("night_walker-2") && !Signin.ValidName("Night") && !Signin.ValidName("-x") && !Signin.ValidName(""));
            T("lobby rules", Signin.ValidLobby("NIGHT7") && !Signin.ValidLobby("abc") && !Signin.ValidLobby("TOOLONG99"));

            // environment (= PLAY-BETA.cmd)
            var la = new Launch(pkg);
            File.WriteAllText(pkg.P("user", "beta", "local.cmd"), "rem mine\r\nset \"EDEN_NX2_DUSK_PLAYERS=1\"\r\nset PATH=C:\\evil\r\nif x==y echo\r\n");
            File.WriteAllText(pkg.P("beta", "logging.txt"), "off");
            var env = la.BuildEnv(la.GameFolder, "192.0.2.1", "mock-pass-0000", "nightwalker", "192.0.2.10");
            T("env: share via picked relay", env["EDEN_NX2_DUSK_SHARE"] == "net://192.0.2.1:27030/lab");
            T("env: relay server id wins", env["EDEN_NX2_DUSK_SERVER_ID"] == "str:mock-a");
            T("env: token + self key", env["EDEN_NX2_DUSK_TOKEN"] == "mock-pass-0000" && env["EDEN_NX2_DUSK_SELF_KEY"] == "nightwalker");
            T("env: logging off clears diagnostics", env["EDEN_NX2_DUSK_CHR_WATCH"] == null && env["EDEN_NX2_DUSK_POS_LOG"] == "0");
            T("env: local.cmd set lines apply, PATH refused", env["EDEN_NX2_DUSK_PLAYERS"] == "1" && !env.ContainsKey("PATH"));
            T("test clients from channels.txt", la.TestClients().Count == 1 && la.TestClients()[0].Item1 == "v42");
            T("game folder from game.txt", Launch.ValidGame(la.GameFolder));
            T("NormaliseGame from parent", Launch.NormaliseGame(Path.Combine(dir, "game")) == la.GameFolder);

            // the game as a FILE (.nup / .nsp / .xci): mock .nup = NUP header + TOC with 'main' (claims the Network Test hash)
            // and a stored regulation_nt.bin (checked by its real sha256)
            var regBytes = Encoding.ASCII.GetBytes("mock regulation " + Guid.NewGuid());
            var nupDir = Path.Combine(dir, "nupgame"); Directory.CreateDirectory(nupDir);
            var nup = Path.Combine(nupDir, "Duskbloods NT.nup");
            File.WriteAllBytes(nup, MockNup(regBytes, Nup.GameSha));
            var wrongNup = Path.Combine(nupDir, "other.nup");
            File.WriteAllBytes(wrongNup, MockNup(regBytes, new string('0', 64)));
            var nsp = Path.Combine(nupDir, "game.nsp"); File.WriteAllText(nsp, "nsp");
            T("nup: package file accepted as the game", Launch.ValidGame(nup) && Launch.ValidGame(nsp) && !Launch.ValidGame(Path.Combine(nupDir, "x.zip")));
            T("nup: Network Test recognised by its main hash, another .nup not", Nup.IsNetworkTest(nup) && !Nup.IsNetworkTest(wrongNup) && !Nup.IsNetworkTest(nsp));
            T("nup: regulation read back exactly", (Nup.Extract(nup, "regulation_nt.bin") ?? new byte[0]).SequenceEqual(regBytes));
            T("nup: GameMain = the file itself; folder = base\\exefs\\main", Launch.GameMain(nup) == nup && Launch.GameMain(la.GameFolder) == Path.Combine(la.GameFolder, "base", "exefs", "main"));
            var envN = la.BuildEnv(nup, "192.0.2.1", "mock-pass-0000", "nightwalker", "192.0.2.10");
            T("nup: DUSK_GAME = the .nup path", envN["DUSK_GAME"] == nup);
            T("nup: cmd variables carry GAMEMAIN", la.CmdVars(nup, "s", "p", "n", "l", null, null)["GAMEMAIN"] == nup);
            var regCache = pkg.P("user", "duskbloods_test", "nand", "system", "save", "bcat", "0400D1D02399A000", "Regulation", "regulation_nt_1_0.bin");
            var regKeep = File.Exists(regCache) ? File.ReadAllBytes(regCache) : null;
            if (File.Exists(regCache)) File.Delete(regCache);
            la.PrepareFolders(nup);
            T("nup: regulation cache written from the .nup", File.Exists(regCache) && File.ReadAllBytes(regCache).SequenceEqual(regBytes));
            File.Delete(regCache);
            string nspErr = null; try { la.PrepareFolders(nsp); } catch (FileNotFoundException e) { nspErr = e.Message; }
            T("nsp without a cached regulation: clear stop", nspErr != null && nspErr.Contains("encrypted") && !File.Exists(regCache));
            var cmdOut = Path.Combine(nupDir, "out", "reg.bin");
            T("--extract-regulation writes the file (exit 0), refuses a non-nup (exit 1)",
                Nup.ExtractRegulationCommand(new[] { "--extract-regulation", nup, cmdOut }) == 0 && File.ReadAllBytes(cmdOut).SequenceEqual(regBytes)
                && Nup.ExtractRegulationCommand(new[] { "--extract-regulation", nsp, cmdOut + "2" }) == 1);
            var savedGame = pkg.ReadLine1("user", "beta", "game.txt");
            la.GameFolder = nup;
            T("nup: chosen file kept in game.txt and accepted", la.GameFolder == nup);
            File.Delete(pkg.P("user", "beta", "game.txt"));
            if (savedGame != null) la.GameFolder = savedGame;
            if (regKeep != null) File.WriteAllBytes(regCache, regKeep);

            // save name (port of set_name.ps1) on a synthetic save
            var sdir = pkg.P("user", "duskbloods_test", "nand", "user", "save", "0000000000000000", "ABCDEF0123456789", "0400D1D02399A000");
            Directory.CreateDirectory(sdir);
            var save = new byte[1048592];
            var old = Encoding.Unicode.GetBytes("Spirit"); Array.Copy(old, 0, save, 0x2271c, old.Length);
            using (var md5 = MD5.Create()) Array.Copy(md5.ComputeHash(save, 0, save.Length - 16), 0, save, save.Length - 16, 16);
            var sf = Path.Combine(sdir, "S______0000_userdata0000");
            File.WriteAllBytes(sf, save);
            SaveName.Apply(pkg);
            var after = File.ReadAllBytes(sf);
            bool md5ok; using (var md5 = MD5.Create()) md5ok = md5.ComputeHash(after, 0, after.Length - 16).SequenceEqual(after.Skip(after.Length - 16));
            T("save name written + MD5 fixed + backup kept", Encoding.Unicode.GetString(after, 0x2271c, 22) == "nightwalker" && md5ok && Directory.GetFiles(pkg.P("user", "beta", "save_backup")).Length == 1);
            after[100] ^= 1; File.WriteAllBytes(sf, after); SaveName.Apply(pkg);
            T("save with a wrong checksum left alone", File.ReadAllBytes(sf)[100] == after[100] && Directory.GetFiles(pkg.P("user", "beta", "save_backup")).Length == 1);
            // names outside plain ASCII (2026-11-29): readable ones are replaced, broken fields left alone
            Func<byte[], bool> nameCase = field =>
            {
                var sv = new byte[1048592]; for (int i = 0; i < 4096; i++) sv[i] = (byte)(i * 7 + 3);
                Array.Copy(field, 0, sv, 0x2271c, field.Length);
                using (var md5 = MD5.Create()) Array.Copy(md5.ComputeHash(sv, 0, sv.Length - 16), 0, sv, sv.Length - 16, 16);
                File.WriteAllBytes(sf, sv); SaveName.Apply(pkg);
                var r = File.ReadAllBytes(sf);
                bool changed = !r.SequenceEqual(sv);
                if (!changed) return false;
                bool sumOk; using (var md5 = MD5.Create()) sumOk = md5.ComputeHash(r, 0, r.Length - 16).SequenceEqual(r.Skip(r.Length - 16));
                var exp = (byte[])sv.Clone(); Array.Clear(exp, 0x2271c, 34); var nb2 = Encoding.Unicode.GetBytes("nightwalker"); Array.Copy(nb2, 0, exp, 0x2271c, nb2.Length);
                return sumOk && r.Take(r.Length - 16).SequenceEqual(exp.Take(exp.Length - 16));
            };
            Func<int[], byte[]> units = us => { var b = new byte[34]; for (int i = 0; i < us.Length; i++) { b[2 * i] = (byte)us[i]; b[2 * i + 1] = (byte)(us[i] >> 8); } return b; };
            T("save name: Japanese / Cyrillic / emoji / max-length ASCII names replaced, MD5 valid, rest byte-identical",
                nameCase(units(new[] { 0x591c, 0x884c, 0x8005 })) && nameCase(units(new[] { 0x0418, 0x0432, 0x0430, 0x043d }))
                && nameCase(units(new[] { 0x41, 0xd83d, 0xde00, 0x42 })) && nameCase(units(Enumerable.Repeat(0x5a, 17).ToArray())));
            T("save name: control char / C1 char / 0xffff / lone or end high surrogate / lone low surrogate / data after the zero left alone",
                !nameCase(units(new[] { 0x41, 0x09, 0x42 })) && !nameCase(units(new[] { 0x41, 0x85 })) && !nameCase(units(new[] { 0x41, 0xffff }))
                && !nameCase(units(new[] { 0xd83d, 0x41 })) && !nameCase(units(new[] { 0x41, 0xd83d })) && !nameCase(units(new[] { 0xde00, 0x41 }))
                && !nameCase(units(new[] { 0x41, 0, 0x42 })));
            T("save name: empty field (first start) and the same name left alone",
                !nameCase(units(new int[0])) && !nameCase(Encoding.Unicode.GetBytes("nightwalker")));

            // test client set-up (port of client_prepare.ps1): hard links, one backup, junction to user\
            File.WriteAllText(pkg.P("some.dll"), "dll"); File.WriteAllText(pkg.P("qt.conf"), "conf");
            Directory.CreateDirectory(pkg.P("plugins", "platforms")); File.WriteAllText(pkg.P("plugins", "platforms", "q.dll"), "q");
            File.WriteAllText(pkg.P("v42", "channel_files.txt"), Pkg.EmulatorExe + "\r\nqt.conf\r\n");
            File.WriteAllText(pkg.P("v42", "qt.conf"), "own conf");
            Directory.CreateDirectory(pkg.P("user", "config")); File.WriteAllText(pkg.P("user", "config", "qt-config.ini"), "cfg");
            T("client prep: prepare ok", ClientPrep.Prepare(pkg, "v42"));
            T("client prep: dll + plugin linked, the PyInstaller launcher NOT linked any more, channel's own qt.conf kept",
              File.ReadAllText(pkg.P("v42", "some.dll")) == "dll" && File.Exists(pkg.P("v42", "plugins", "platforms", "q.dll"))
              && !File.Exists(pkg.P("v42", Pkg.LauncherExe)) && File.ReadAllText(pkg.P("v42", "qt.conf")) == "own conf");
            T("client prep: backup made once", File.ReadAllText(pkg.P("user", "beta", "backup_before_v42", "config", "qt-config.ini")) == "cfg");
            T("client prep: v42\\user is a junction to user\\", ClientPrep.IsJunction(pkg.P("v42", "user")) && File.Exists(pkg.P("v42", "user", "beta", "pass.txt")));
            File.WriteAllText(pkg.P("user", "config", "qt-config.ini"), "cfg2");
            T("client prep: second prepare ok, backup not redone", ClientPrep.Prepare(pkg, "v42") && File.ReadAllText(pkg.P("user", "beta", "backup_before_v42", "config", "qt-config.ini")) == "cfg");
            T("client prep: cleanup removes only the link", ClientPrep.Cleanup(pkg, "v42") && !Directory.Exists(pkg.P("v42", "user")) && File.Exists(pkg.PassFile) && File.Exists(pkg.P("user", "config", "qt-config.ini")));
            T("client prep: bad client name refused", !ClientPrep.Prepare(pkg, "..\\x") && !ClientPrep.Prepare(pkg, "v99"));

            // log upload opt-in (port of log_upload.ps1): only with user\beta\log_upload_on.txt
            T("log upload: off by default", !LogPoller.SessionUploadWanted(pkg));
            File.WriteAllText(pkg.P("user", "beta", "log_upload_on.txt"), "");
            T("log upload: on with the opt-in file", LogPoller.SessionUploadWanted(pkg));
            File.WriteAllText(pkg.P("user", "beta", "no_log_upload.txt"), "");
            T("log upload: no_log_upload.txt wins", !LogPoller.SessionUploadWanted(pkg));
            File.Delete(pkg.P("user", "beta", "no_log_upload.txt"));
            Directory.CreateDirectory(pkg.P("user", "log"));
            File.WriteAllText(pkg.P("user", "log", "eden_log.txt"), "log of C:\\Users\\" + Environment.UserName + "\\x on " + Environment.MachineName);
            Directory.CreateDirectory(pkg.P("user", "duskbloods_test", "runs", "20261127_010000-zt"));
            File.WriteAllText(pkg.P("user", "duskbloods_test", "runs", "20261127_010000-zt", "server.log"), "run log");
            var lp = new LogPoller(pkg, api, "mock-pass-0000");
            T("log upload: session log + run sent as eden / run", lp.UploadSession() && api.Uploads.Any(u => u.StartsWith("eden eden_log.txt.gz")) && api.Uploads.Any(u => u.StartsWith("run run.zip")));
            // a local.cmd with call / if lines (as the owner's): run through cmd.exe, CLIENT set like PLAY-BETA.cmd
            File.WriteAllText(pkg.P("v42", "client_env.cmd"), "set \"EDEN_NX2_DUSK_SMOOTH=7\"\r\n");
            File.WriteAllText(pkg.P("user", "beta", "local.cmd"), "@rem mine\r\nset \"EDEN_NX2_DUSK_PLAYERS=1\"\r\nset \"EDEN_NX2_DUSK_ECHO_LOG=\"\r\nset PATH=C:\\evil\r\n" +
                "if defined CLIENT if exist \"%~dp0..\\..\\%CLIENT%\\client_env.cmd\" call \"%~dp0..\\..\\%CLIENT%\\client_env.cmd\"\r\n");
            File.WriteAllText(pkg.P("beta", "logging.txt"), "light");
            T("local.cmd with call / if lines is not read as plain", !la.LocalCmdIsPlain());
            var env2 = la.BuildEnv(la.GameFolder, "192.0.2.1", "mock-pass-0000", "nightwalker", "192.0.2.10", "v42");
            T("local.cmd via cmd.exe: set, unset, client_env.cmd applied; PATH not taken",
              env2["EDEN_NX2_DUSK_PLAYERS"] == "1" && env2["EDEN_NX2_DUSK_ECHO_LOG"] == null && J.Str(env2.ToDictionary(k => k.Key, k => (object)k.Value), "EDEN_NX2_DUSK_SMOOTH") == "7"
              && !(env2.ContainsKey("PATH") && env2["PATH"] == "C:\\evil"));
            var env3 = la.BuildEnv(la.GameFolder, "192.0.2.1", "mock-pass-0000", "nightwalker", "192.0.2.10", null);
            T("local.cmd via cmd.exe: client_env.cmd only for that client", !env3.ContainsKey("EDEN_NX2_DUSK_SMOOTH"));
            T("DUSK_LOBBY / DUSK_PARTY in local.cmd are still readable (the launcher only reports + ignores them)", ReadPreset(pkg, "set \"DUSK_LOBBY=night7\"\r\nset \"DUSK_PARTY=duo,fill\"\r\n"));

            // new starter layout: Duskbloods.exe at the top, the package in game\
            var top = Path.Combine(Path.GetTempPath(), "dusk-launcher-layout-test");
            if (Directory.Exists(top)) Directory.Delete(top, true);
            Directory.CreateDirectory(Path.Combine(top, "game", "beta"));
            File.Copy(pkg.P("beta", "relays.txt"), Path.Combine(top, "game", "beta", "relays.txt"));
            File.WriteAllText(Path.Combine(top, "game", "beta", "beta_ca.pem"), "x");
            File.WriteAllText(Path.Combine(top, "game", "beta", "channel.txt"), "testers");
            File.WriteAllText(Path.Combine(top, "Duskbloods.exe"), "running launcher (old)");
            T("layout: top level finds game\\", Program.PackageFolder(top) == Path.Combine(top, "game"));
            T("layout: old layout (beside PLAY-BETA.cmd) stays", Program.PackageFolder(dir) == dir);
            var tp = new Pkg(Program.PackageFolder(top));
            Directory.CreateDirectory(tp.UserBeta); File.WriteAllText(tp.PassFile, "mock-pass-0000");
            var tapi = new MockApi(tp); new Signin(tp, tapi).SelectFrontDoor();
            tapi.ChannelFiles[SelfUpdate.ExeName] = Encoding.UTF8.GetBytes("new launcher");
            SelfUpdate.ExePath = Path.Combine(top, "Duskbloods.exe");
            new Updater(tp, tapi).UpdateChannel("mock-pass-0000");
            T("layout: launcher update lands beside the running top-level exe, not in game\\",
              File.ReadAllText(Path.Combine(top, "Duskbloods.exe.new")) == "new launcher" && !File.Exists(tp.P("Duskbloods.exe")) && !File.Exists(tp.P("Duskbloods.exe.new")));
            T("layout: game folder auto-found next to the top folder", Path.GetDirectoryName(tp.Folder) == top);
            SelfUpdate.ExePath = pkg.P(SelfUpdate.ExeName);
            T("art: background drawn in code, NO image resource in the exe", Art.Compose(new System.Drawing.Size(900, 600), 104) != null && typeof(Art).Assembly.GetManifestResourceNames().Length == 0);

            T("scrub replaces user + PC names", !LogPoller.Scrub("C:\\Users\\" + Environment.UserName + "\\x " + Environment.MachineName).Contains(Environment.MachineName));
        }
    }
}
