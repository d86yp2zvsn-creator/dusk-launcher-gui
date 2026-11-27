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

        public static int Run(string[] args = null)
        {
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
            T("lobby field sent as typed (server normalises)", api.Lobby == "night7");

            // party code: lobby-only request; without it the check-in fallback (only allowed with no game running)
            int checkins = api.Calls.Count(c => c == "POST /checkin");
            var lr = si.SetLobby("NIGHT7");
            T("party: /lobby supported + joined", lr.Supported && lr.Ok && lr.Lobby == "NIGHT7" && api.Lobby == "NIGHT7");
            T("party: /lobby sends no check-in (console ticket untouched)", api.Calls.Count(c => c == "POST /checkin") == checkins);
            api.LobbyEndpoint = false;
            T("party: a server without /lobby is detected", !si.SetLobby("NIGHT7").Supported);
            File.Delete(pkg.P("user", "beta", "relay.txt"));
            var ck2 = si.Checkin("NIGHT7", pickRelay: false);
            T("party: check-in fallback sets the party, no relay re-pick", ck2.Ok && ck2.Lobby == "NIGHT7" && !File.Exists(pkg.P("user", "beta", "relay.txt")));
            api.LobbyEndpoint = true;
            si.Checkin("night7");

            // updater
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

            T("scrub replaces user + PC names", !LogPoller.Scrub("C:\\Users\\" + Environment.UserName + "\\x " + Environment.MachineName).Contains(Environment.MachineName));
        }
    }
}
