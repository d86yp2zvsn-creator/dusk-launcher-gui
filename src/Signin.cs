// Signin.cs - front door choice, first-start redeem, check-in, relay pick. Same requests, fields and files as
// beta\beta_signin.ps1 (2026-11-27), so the GUI and PLAY-BETA.cmd can live in one package side by side.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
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
        public RedeemResult Guest(string username)
        {
            var body = new Dictionary<string, object>();
            if (!string.IsNullOrEmpty(username)) body["username"] = username.Trim();
            var r = api.Post("/guest", body);
            var res = new RedeemResult();
            if ((r.Status == 409 || r.Status == 400) && J.Str(r.Json, "need") == "username")
            { res.NeedName = true; res.Error = J.Str(r.Json, "error"); return res; }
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
        public CheckinResult Checkin(string lobby, bool pickRelay = true)
        {
            var res = new CheckinResult();
            var pass = Pass;
            if (string.IsNullOrEmpty(pass)) { res.Error = "no pass"; return res; }
            var body = new Dictionary<string, object> { { "pass", pass }, { "release", pkg.Release }, { "launcher", Program.Version }, { "lobby", lobby ?? "" } };
            var r = api.Post("/checkin", body);
            res.Status = r.Status; res.Raw = r.Json;
            if (!r.Ok)
            {
                if (r.Status == 403)
                {
                    try { File.Delete(pkg.PassFile); } catch { }
                    res.Error = "Your saved sign-in is no longer accepted. Pick a name and press CONNECT to sign in again. If that fails, ask for help on the Discord.";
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

        // Reject loopback, RFC1918 private, link-local, CGNAT, ULA, multicast, broadcast, unspecified, and reserved IP ranges.
        public static bool IsPublicRoutableIp(string addr, bool allowDocRangesForMock = false)
        {
            IPAddress ip;
            if (string.IsNullOrWhiteSpace(addr) || !IPAddress.TryParse(addr.Trim(), out ip)) return false;
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (IPAddress.IsLoopback(ip) || IPAddress.Any.Equals(ip) || IPAddress.IPv6Any.Equals(ip) || IPAddress.Broadcast.Equals(ip)) return false;

            if (ip.AddressFamily == AddressFamily.InterNetwork)
            {
                var b = ip.GetAddressBytes();
                if (b[0] == 0) return false;                                     // 0.0.0.0/8 (this network)
                if (b[0] == 10) return false;                                    // 10.0.0.0/8 (RFC1918)
                if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return false;      // 100.64.0.0/10 (CGNAT RFC6598)
                if (b[0] == 127) return false;                                   // 127.0.0.0/8 (loopback)
                if (b[0] == 169 && b[1] == 254) return false;                    // 169.254.0.0/16 (link-local)
                if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return false;       // 172.16.0.0/12 (RFC1918)
                if (b[0] == 192 && b[1] == 168) return false;                    // 192.168.0.0/16 (RFC1918)
                if (b[0] == 192 && b[1] == 0 && b[2] == 0) return false;         // 192.0.0.0/24 (IETF protocol)
                if (!allowDocRangesForMock)
                {
                    if (b[0] == 192 && b[1] == 0 && b[2] == 2) return false;     // 192.0.2.0/24 (TEST-NET-1)
                    if (b[0] == 198 && b[1] == 51 && b[2] == 100) return false;  // 198.51.100.0/24 (TEST-NET-2)
                    if (b[0] == 203 && b[1] == 0 && b[2] == 113) return false;   // 203.0.113.0/24 (TEST-NET-3)
                }
                if (b[0] == 198 && (b[1] == 18 || b[1] == 19)) return false;     // 198.18.0.0/15 (benchmark)
                if (b[0] >= 224) return false;                                   // 224.0.0.0/4 multicast + 240.0.0.0/4 reserved
                return true;
            }
            if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            {
                if (ip.IsIPv6LinkLocal || ip.IsIPv6Multicast || ip.IsIPv6SiteLocal || ip.IsIPv6Teredo) return false;
                var b = ip.GetAddressBytes();
                if ((b[0] & 0xfe) == 0xfc) return false;                         // fc00::/7 (ULA)
                if (b[0] == 0xfe && (b[1] & 0xc0) == 0x80) return false;         // fe80::/10 (link-local)
                if (b[0] == 0xff) return false;                                  // ff00::/8 (multicast)
                if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0d && b[3] == 0xb8) return false; // 2001:db8::/32 (doc)
                return true;
            }
            return false;
        }

        // Approved service endpoints for relay pings: addresses listed in beta\relays.txt, optional beta\approved_relays.txt, and active front door
        HashSet<string> ApprovedRelayHosts()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (api != null && api.Door != null && !string.IsNullOrEmpty(api.Door.Addr)) set.Add(api.Door.Addr);
            foreach (var fd in FrontDoors()) set.Add(fd.Addr);
            var af = pkg.P("beta", "approved_relays.txt");
            if (File.Exists(af) && Files.ValidatePathNoReparse(pkg.Folder, af))
            {
                foreach (var line in File.ReadAllLines(af))
                {
                    var t = line.Trim();
                    if (t.Length == 0 || t.StartsWith("#")) continue;
                    var w = Regex.Split(t, @"\s+");
                    if (w.Length > 0 && w[0].Length > 0) set.Add(w[0]);
                }
            }
            return set;
        }

        public static bool IsAllowedPingTarget(string addr, HashSet<string> approvedHosts, bool allowDocRangesForMock = false)
        {
            if (!IsPublicRoutableIp(addr, allowDocRangesForMock)) return false;
            if (approvedHosts == null || approvedHosts.Count == 0) return false;
            return approvedHosts.Contains(addr.Trim());
        }

        // fastest relay by median of 5 pings, unless < 10 ms better than the first entry (the match server itself)
        void PickRelay(List<object> relays)
        {
            var relayFile = pkg.P("user", "beta", "relay.txt");
            if (File.Exists(relayFile)) File.Delete(relayFile);
            if (relays.Count == 0) return;
            var approved = ApprovedRelayHosts();
            var rows = new List<Tuple<string, string, int, string, int, int>>(); // name addr port id ms ok
            const int MaxRelays = 16;
            using (var ping = new Ping())
                foreach (var o in relays)
                {
                    if (rows.Count >= MaxRelays) break;
                    var rl = o as Dictionary<string, object>; if (rl == null) continue;
                    string addr = J.Str(rl, "address"); if (string.IsNullOrEmpty(addr)) addr = api.Door.Addr;
                    string id = J.Str(rl, "server_id") ?? ""; int port = J.Int(rl, "port");
                    if (!Ipv4.IsMatch(addr) || !Regex.IsMatch(id, "^str:[A-Za-z0-9_.-]{1,64}$") || port < 1 || port > 65535) continue;
                    if (!IsAllowedPingTarget(addr, approved, SkipPing))
                    {
                        Log.Detail("Relay ping skipped for unapproved or non-public address.");
                        continue;
                    }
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
