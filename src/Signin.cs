// Signin.cs - front door choice, first-start redeem, check-in, relay pick. Same requests, fields and files as
// beta\beta_signin.ps1 (2026-11-27), so the GUI and PLAY-BETA.cmd can live in one package side by side.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;

namespace DuskLauncher
{
    public sealed class CheckinResult
    {
        public bool Ok;
        public int Status;
        public string Name, Error, UpdateRequired, Lobby, LobbyError, Notice;
        public double Hours;
        public List<string> Channels = new List<string>();
        public PartyState Party = new PartyState();
        public Dictionary<string, object> Raw;
    }

    public sealed class Signin
    {
        static readonly Regex Ipv4 = new Regex(@"^[0-9]{1,3}(\.[0-9]{1,3}){3}$");
        readonly Pkg pkg;
        readonly IBetaApi api;
        public bool SkipPing;   // mock mode
        public Signin(Pkg p, IBetaApi a) { pkg = p; api = a; }

        // ---- front doors: user\beta\server.txt (a forwarder copy) first, beta\relays.txt in order, then the SERVER
        //      line PLAY-BETA.cmd carries. The GUI exe itself holds NO address: it only reads what the package has.
        public List<FrontDoor> FrontDoors(int defPort = 18443)
        {
            var list = new List<FrontDoor>();
            string own = pkg.ReadLine1("user", "beta", "server.txt");
            string cmdServer = ServerFromCmd();
            if (own != null && Ipv4.IsMatch(own)) list.Add(new FrontDoor(own, defPort));
            var rf = pkg.P("beta", "relays.txt");
            if (File.Exists(rf))
                foreach (var line in File.ReadAllLines(rf))
                {
                    var t = line.Trim();
                    if (t.Length == 0 || t.StartsWith("#")) continue;
                    var w = Regex.Split(t, @"\s+");
                    if (!Ipv4.IsMatch(w[0])) continue;
                    int p = defPort;
                    if (w.Length > 1) { if (!int.TryParse(w[1], out p) || p < 1 || p > 65535) continue; }
                    list.Add(new FrontDoor(w[0], p));
                }
            if (cmdServer != null) list.Add(new FrontDoor(cmdServer, defPort));
            var seen = new HashSet<string>(); var outl = new List<FrontDoor>();
            foreach (var fd in list) if (seen.Add(fd.Addr + ":" + fd.Port)) { fd.Index = outl.Count; outl.Add(fd); }
            return outl;
        }

        string ServerFromCmd()
        {
            var f = pkg.P("PLAY-BETA.cmd");
            if (!File.Exists(f)) return null;
            foreach (var line in File.ReadLines(f))
            {
                var m = Regex.Match(line, "^\\s*set \"SERVER=([0-9.]+)\"");
                if (m.Success && Ipv4.IsMatch(m.Groups[1].Value)) return m.Groups[1].Value;
            }
            return null;
        }

        public bool SelectFrontDoor()
        {
            var doors = FrontDoors();
            if (doors.Count == 0) { Log.Info("This package names no beta server (beta\\relays.txt missing)."); return false; }
            api.Door = doors[0];
            if (doors.Count == 1) return true;
            foreach (var fd in doors)
            {
                api.Door = fd;
                if (api.Get("/hello", 8).Status == 200) { Log.Detail("using " + fd); return true; }
            }
            api.Door = doors[0];
            return true;
        }

        // ---- first start ----
        public sealed class RedeemResult { public bool Ok, NeedName; public string Error, Name; }
        public RedeemResult Redeem(string code, string username)
        {
            var body = new Dictionary<string, object> { { "code", code.Trim() } };
            if (!string.IsNullOrEmpty(username)) body["username"] = username;
            var r = api.Post("/redeem", body);
            var res = new RedeemResult();
            if ((r.Status == 409 || r.Status == 400) && J.Str(r.Json, "need") == "username")
            { res.NeedName = true; res.Error = string.IsNullOrEmpty(username) ? null : J.Str(r.Json, "error"); return res; }
            if (!r.Ok)
            {
                res.Error = r.Status == 0 ? "The beta server did not answer. Check your internet connection and try again."
                          : (J.Str(r.Json, "error") ?? ("answer " + r.Status));
                return res;
            }
            Files.WritePrivate(pkg.PassFile, J.Str(r.Json, "pass"));
            File.WriteAllText(pkg.NameFile, J.Str(r.Json, "name"));
            res.Ok = true; res.Name = J.Str(r.Json, "name");
            return res;
        }
        public static bool ValidName(string n) { return Regex.IsMatch(n ?? "", "^[a-z0-9][a-z0-9_-]{0,23}$"); }
        public static bool ValidLobby(string c) { return Regex.IsMatch(c ?? "", "^[A-Z0-9]{4,8}$"); }

        public string Pass { get { return File.Exists(pkg.PassFile) ? File.ReadAllText(pkg.PassFile).Trim() : null; } }

        // ---- check-in: opens the game port for this connection; carries release + lobby code ----
        public CheckinResult Checkin(string lobby, bool pickRelay = true, Dictionary<string, object> partyChoice = null)
        {
            var res = new CheckinResult();
            var pass = Pass;
            if (string.IsNullOrEmpty(pass)) { res.Error = "no pass"; return res; }
            var body = new Dictionary<string, object> { { "pass", pass }, { "release", pkg.Release }, { "lobby", lobby ?? "" } };
            if (partyChoice != null) body["party"] = partyChoice;          // party session's leader choice (mode, fill)
            var r = api.Post("/checkin", body);
            res.Status = r.Status; res.Raw = r.Json;
            if (!r.Ok)
            {
                if (r.Status == 403)
                {
                    try { File.Delete(pkg.PassFile); } catch { }
                    res.Error = "Your pass is no longer accepted (switched off by the organiser). Ask them for a new invite code.";
                }
                else res.Error = r.Status == 0 ? "The beta server did not answer. Check your internet connection and try again."
                                               : "Sign-in failed: " + (J.Str(r.Json, "error") ?? ("answer " + r.Status));
                return res;
            }
            res.Ok = true;
            res.Name = J.Str(r.Json, "name");
            res.UpdateRequired = J.Str(r.Json, "update_required");
            res.Lobby = J.Str(r.Json, "lobby");
            res.LobbyError = J.Str(r.Json, "lobby_error");
            res.Notice = J.Str(r.Json, "notice");          // proposed server field (plan section 6); absent today
            double h; double.TryParse(J.Str(r.Json, "hours") ?? "0", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out h); res.Hours = h;
            res.Party = PartyState.FromReply(r.Json, res.Lobby);
            foreach (var c in J.List(r.Json, "channels")) { var s = Convert.ToString(c); if (Regex.IsMatch(s, "^[A-Za-z0-9_-]{1,32}$")) res.Channels.Add(s); }
            UseCheckin(r.Json, res, pickRelay);
            return res;
        }

        void UseCheckin(Dictionary<string, object> reply, CheckinResult res, bool pickRelay)
        {
            Directory.CreateDirectory(pkg.UserBeta);
            File.WriteAllText(pkg.NameFile, res.Name ?? "");
            File.WriteAllText(pkg.P("user", "beta", "frontdoor.txt"), api.Door.Addr + " " + api.Door.Port);
            var console = J.Str(reply, "console");
            var cf = pkg.P("user", "beta", "console.txt");
            if (console != null && Regex.IsMatch(console, "^[0-9a-f]{32}$")) File.WriteAllText(cf, console);
            else if (File.Exists(cf)) File.Delete(cf);
            var chf = pkg.P("user", "beta", "channels.txt");
            if (res.Channels.Count > 0) File.WriteAllLines(chf, res.Channels.ToArray());
            else if (File.Exists(chf)) File.Delete(chf);
            if (pickRelay) PickRelay(J.List(reply, "relays"));
        }

        // ---- party code only (proposed server endpoint POST /lobby {pass, lobby} -> {ok, lobby, lobby_error}; plan 6).
        //      Unlike /checkin it issues NO new console ticket, so it is safe while the game runs: a check-in replaces the
        //      pass's console ticket (beta_access._new_console) and the running emulator still uses the old one.
        //      Optional "party" {mode, fill}: the party session's leader choice, same as in the check-in.
        public sealed class LobbyResult { public bool Supported; public PartyState State; }
        public LobbyResult SetLobby(string lobby, Dictionary<string, object> partyChoice = null)
        {
            var res = new LobbyResult();
            var body = new Dictionary<string, object> { { "pass", Pass ?? "" }, { "lobby", lobby ?? "" } };
            if (partyChoice != null) body["party"] = partyChoice;
            var r = api.Post("/lobby", body);
            if (r.Status == 404 || r.Status == 405 || r.Status == 501) return res;          // this server has no /lobby yet
            res.Supported = true;
            if (r.Status == 0) { res.State = new PartyState { Error = "The beta server did not answer. Try again." }; return res; }
            if (!r.Ok) { res.State = new PartyState { Error = J.Str(r.Json, "error") ?? ("answer " + r.Status) }; return res; }
            res.State = PartyState.FromReply(r.Json, J.Str(r.Json, "lobby") ?? "");
            res.State.Error = J.Str(r.Json, "lobby_error");
            return res;
        }

        // fastest relay by median of 5 pings, unless < 10 ms better than the first entry (the match server itself)
        void PickRelay(List<object> relays)
        {
            var relayFile = pkg.P("user", "beta", "relay.txt");
            if (File.Exists(relayFile)) File.Delete(relayFile);
            if (relays.Count == 0) return;
            var rows = new List<Tuple<string, string, int, string, int, int>>(); // name addr port id ms ok
            using (var ping = new Ping())
                foreach (var o in relays)
                {
                    var rl = o as Dictionary<string, object>; if (rl == null) continue;
                    string addr = J.Str(rl, "address"); if (string.IsNullOrEmpty(addr)) addr = api.Door.Addr;
                    string id = J.Str(rl, "server_id") ?? ""; int port = J.Int(rl, "port");
                    if (!Ipv4.IsMatch(addr) || !Regex.IsMatch(id, "^str:[A-Za-z0-9_.-]{1,64}$") || port < 1 || port > 65535) continue;
                    var times = new List<int>();
                    if (!SkipPing)
                        for (int k = 0; k < 5; k++) { try { var p = ping.Send(addr, 1000); if (p.Status == IPStatus.Success) times.Add((int)p.RoundtripTime); } catch { } }
                    else times.Add(20 + rows.Count * 15);
                    int med = 9999;
                    if (times.Count > 0) { times.Sort(); med = times[(times.Count - 1) / 2]; }
                    rows.Add(Tuple.Create(J.Str(rl, "name") ?? "?", addr, port, id, med, times.Count));
                }
            if (rows.Count == 0) return;
            var best = rows[0];
            foreach (var row in rows) if (row.Item5 < best.Item5 - 10) best = row;
            var lines = new List<string> { DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss") + " UTC" };
            foreach (var row in rows) lines.Add(string.Format("{0} {1} ms ({2} of 5 answered){3}", row.Item1, row.Item5, row.Item6, row == best ? " <- picked" : ""));
            File.WriteAllText(pkg.P("user", "beta", "relay_pick.txt"), string.Join("\r\n", lines) + "\r\n");
            try
            {
                var pings = new Dictionary<string, object>();
                foreach (var row in rows) pings[row.Item1] = row.Item5;
                api.Post("/relaypick", new Dictionary<string, object> { { "pass", Pass }, { "pings", pings }, { "picked", best.Item5 < 9999 ? best.Item1 : null } });
            }
            catch { }
            if (best.Item5 >= 9999) return;
            File.WriteAllText(relayFile, string.Format("{0} {1} {2}", best.Item2, best.Item3, best.Item4));
            Log.Info("Relay: " + best.Item1 + " (" + best.Item5 + " ms)");
        }
    }
}
