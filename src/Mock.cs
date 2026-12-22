#if DEBUG || SELFTEST
// Mock.cs - an in-process stand-in for the beta front door (prototype screenshots + self-test). Talks to nobody.
// Addresses are documentation addresses (192.0.2.x, RFC 5737).
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace DuskLauncher
{
    public sealed class MockApi : IBetaApi
    {
        readonly Pkg pkg;
        public FrontDoor Door { get; set; }
        public Dictionary<string, byte[]> ChannelFiles = new Dictionary<string, byte[]>();   // what /update/manifest lists
        public List<string> Removed = new List<string>();
        public List<string> Calls = new List<string>();
        public string Lobby, LastLauncher;
        public bool LobbyEndpoint = true;   // false = a server without the proposed POST /lobby
        public bool Parties = true;         // the party session's "party" reply block (DUSK_PARTIES=1 on the server)
        public string PartyMode, PartyFill = "closed";
        public Dictionary<string, object> LastPartyChoice;
        public List<string> Uploads = new List<string>();
        public bool SignManifests = true;
        public static ApiReply FailManifest, FailCheckin;   // when set: the answer given instead
        public int FailDownload;                            // when set: every download answers this
        static readonly RSACryptoServiceProvider TestSigner;

        static MockApi()
        {
            TestSigner = new RSACryptoServiceProvider(2048);
            TestSigner.PersistKeyInCsp = false;
            ManifestSignature.TestPublicKeyXml = TestSigner.ToXmlString(false);
        }

        public static void SignManifest(Dictionary<string, object> manifest, string kind, string channel)
        {
            var payload = ManifestSignature.CanonicalPayload(manifest, kind, channel);
            using (var sha = SHA256.Create())
                manifest["signature"] = Convert.ToBase64String(TestSigner.SignData(payload, sha));
        }

        void AddParty(Dictionary<string, object> rep, Dictionary<string, object> body)
        {
            var choice = J.Get(body, "party") as Dictionary<string, object>;
            LastPartyChoice = choice;
            if (choice != null) { var m = J.Str(choice, "mode"); PartyMode = string.IsNullOrEmpty(m) ? null : m; var f = J.Str(choice, "fill"); if (!string.IsNullOrEmpty(f)) PartyFill = f; }
            if (!Parties || !Signin.ValidLobby(Lobby)) return;
            rep["party"] = new Dictionary<string, object> { { "leader", "nightwalker" }, { "you_lead", true }, { "mode", PartyMode }, { "fill", PartyFill }, { "members", 3 } };
        }
        public MockApi(Pkg p) { pkg = p; }

        static string Sha(byte[] b) { using (var h = System.Security.Cryptography.SHA256.Create()) return BitConverter.ToString(h.ComputeHash(b)).Replace("-", "").ToLowerInvariant(); }
        static ApiReply R(int st, Dictionary<string, object> j) { return new ApiReply { Status = st, Json = j }; }

        public ApiReply Get(string path, int maxSeconds = 8) { Calls.Add("GET " + path); return R(200, new Dictionary<string, object> { { "ok", true } }); }

        public ApiReply Post(string path, Dictionary<string, object> body, int maxSeconds = 15)
        {
            Calls.Add("POST " + path);
            switch (path)
            {
                case "/starter/manifest":
                    var sm = new Dictionary<string, object> { { "ok", true }, { "files", new Dictionary<string, object>() } };
                    if (SignManifests) SignManifest(sm, "starter", null);
                    return R(200, sm);
                case "/redeem":
                    if (!body.ContainsKey("username")) return R(409, new Dictionary<string, object> { { "ok", false }, { "need", "username" }, { "error", "pick a name" } });
                    return R(200, new Dictionary<string, object> { { "ok", true }, { "pass", "mock-pass-0000" }, { "name", Convert.ToString(body["username"]) } });
                case "/guest":
                    var gu = body.ContainsKey("username") ? Convert.ToString(body["username"]) : "";
                    if (gu == "taken") return R(409, new Dictionary<string, object> { { "ok", false }, { "need", "username" }, { "error", "name taken, pick another" } });
                    return R(200, new Dictionary<string, object> { { "ok", true }, { "pass", "mock-guest-0000" }, { "name", string.IsNullOrEmpty(gu) ? "guest-mock01" : gu }, { "guest", true } });
                case "/checkin":
                    if (FailCheckin != null) return FailCheckin;
                    Lobby = Convert.ToString(body["lobby"]); LastLauncher = J.Str(body, "launcher");
                    var rep = new Dictionary<string, object> { { "ok", true }, { "name", "nightwalker" }, { "hours", 12 }, { "channels", new object[] { "testers", "v42" } },
                        { "console", "0123456789abcdef0123456789abcdef" },
                        { "relays", new object[] {
                            new Dictionary<string, object> { { "name", "atlanta" }, { "address", "192.0.2.1" }, { "port", 27030 }, { "server_id", "str:mock-a" } },
                            new Dictionary<string, object> { { "name", "frankfurt" }, { "address", "192.0.2.2" }, { "port", 27030 }, { "server_id", "str:mock-b" } } } },
                        { "notice", "Server update 21:00 UTC: trespassers return after a phase change - try it now." } };
                    rep["lobby"] = Signin.ValidLobby(Lobby) ? Lobby : null;
                    AddParty(rep, body);
                    return R(200, rep);
                case "/lobby":
                    if (!LobbyEndpoint) return R(404, null);
                    Lobby = Convert.ToString(body["lobby"]);
                    var lr = new Dictionary<string, object> { { "ok", true }, { "lobby", Signin.ValidLobby(Lobby) ? Lobby : "" } };
                    AddParty(lr, body);
                    return R(200, lr);
                case "/update/manifest":
                    if (FailManifest != null) return FailManifest;
                    var files = new Dictionary<string, object>();
                    foreach (var kv in ChannelFiles) files[kv.Key] = new Dictionary<string, object> { { "sha256", Sha(kv.Value) }, { "size", kv.Value.Length } };
                    var um = new Dictionary<string, object> { { "ok", true }, { "files", files }, { "removed", Removed.ToArray() } };
                    if (SignManifests) SignManifest(um, "channel", J.Str(body, "channel"));
                    return R(200, um);
                default: return R(200, new Dictionary<string, object> { { "ok", true } });
            }
        }

        public int Download(string path, Dictionary<string, object> body, string outFile, int maxSeconds, Action<long> progress = null)
        {
            Calls.Add("DL " + body["path"]);
            if (FailDownload != 0) return FailDownload;
            byte[] b;
            if (!ChannelFiles.TryGetValue(Convert.ToString(body["path"]), out b)) return 404;
            File.WriteAllBytes(outFile, b);
            if (progress != null) progress(b.Length);
            return 200;
        }

        public int Upload(string path, Dictionary<string, string> headers, string file, int maxSeconds) { Calls.Add("UP " + path); Uploads.Add(headers["X-Dusk-Kind"] + " " + Path.GetFileName(file) + " " + new FileInfo(file).Length); return 200; }

        // a throw-away package folder with dummy files (no game data, no keys, no exe that runs anything)
        public static string MakeMockPackage(bool signedIn)
        {
            var d = Path.Combine(Path.GetTempPath(), "dusk-launcher-mock");
            if (Directory.Exists(d)) Directory.Delete(d, true);
            Action<string, string> w = (rel, text) => { var f = Path.Combine(d, rel); Directory.CreateDirectory(Path.GetDirectoryName(f)); File.WriteAllText(f, text); };
            w("beta\\channel.txt", "testers"); w("beta\\release.txt", "T21"); w("beta\\relays.txt", "192.0.2.1 18443\r\n"); w("beta\\host_share.txt", "27030 lab");
            w("beta\\ca.der", "dummy"); w("beta\\server_id.txt", "str:mock-a");
            w(Pkg.LauncherExe, "dummy - not a program");
            w(Pkg.EmulatorExe, "dummy"); w(Pkg.PluginDll, "dummy");
            w("user\\keys\\prod.keys", "dummy"); w("game\\THE DUSKBLOODS NETWORK TEST VER\\base\\exefs\\main", "dummy");
            w("user\\beta\\game.txt", Path.Combine(d, "game\\THE DUSKBLOODS NETWORK TEST VER"));
            w("v42\\" + Pkg.EmulatorExe, "dummy"); w("v42\\label.txt", "v4.2 perf T21p (test client)");
            w("user\\beta\\channels.txt", "testers\r\nv42");
            if (signedIn) w("user\\beta\\pass.txt", "mock-pass-0000");
            return d;
        }
    }
}
#endif
