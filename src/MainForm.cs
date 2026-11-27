// MainForm.cs - the launcher window: first start (invite code), the start screen (version, party code, news, checks, PLAY),
// progress of updates, and the "playing" state while the game runs.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DuskLauncher
{
    public sealed class Options
    {
        public string Folder;
        public bool Mock, DryRun = true, AfterUpdate;   // the PROTOTYPE never starts the game unless --really-launch
        public string ShotsDir;
        public string[] Args = new string[0];
    }

    public sealed class MainForm : Form
    {
        readonly Options opt;
        readonly Pkg pkg;
        IBetaApi api;
        Signin signin; Updater updater; Launch launch;
        readonly PartyPanel party = new PartyPanel();
        CheckinResult last;
        volatile bool busy, partyBusy, gameRunning;

        readonly Banner banner = new Banner();
        readonly Panel welcome = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
        readonly Panel main = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
        readonly Panel footer = new Panel { Dock = DockStyle.Bottom, Height = 92, BackColor = Theme.Bg };
        readonly Panel detailsPanel = new Panel { Dock = DockStyle.Bottom, Height = 150, BackColor = Theme.Bg, Visible = false };
        readonly TextBox details = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };
        readonly Label status = new Label { AutoSize = false, ForeColor = Theme.Muted, Font = Theme.Body };
        readonly DuskProgress progress = new DuskProgress();
        readonly DuskButton play = new DuskButton { Kind = DuskButton.Style.Play, Text = "PLAY", Font = Theme.Big, Size = new Size(210, 54) };
        readonly ComboBox version = new ComboBox();
        readonly FlowLayoutPanel news = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, BackColor = Theme.Panel, Padding = new Padding(10, 8, 6, 6) };
        readonly FlowLayoutPanel checks = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Panel, Padding = new Padding(10, 8, 6, 6) };
        // first start
        readonly TextBox code = new TextBox { Width = 320 };
        readonly TextBox uname = new TextBox { Width = 320, Visible = false };
        readonly Label unameLbl = new Label { Text = "This code lets you pick the name other players will see (letters, digits, - or _):", AutoSize = true, ForeColor = Theme.Muted, Font = Theme.Small, Visible = false };
        readonly Label welcomeErr = new Label { AutoSize = false, Width = 520, Height = 40, ForeColor = Theme.Bad, Font = Theme.Body };
        readonly DuskButton redeem = new DuskButton { Kind = DuskButton.Style.Play, Text = "CONTINUE", Font = Theme.Heading, Size = new Size(160, 42) };

        public MainForm(Options o)
        {
            opt = o; pkg = new Pkg(o.Folder);
            Text = "Duskbloods"; BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Body;
            ClientSize = new Size(900, 600); FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            BuildFooter(); BuildMain(); BuildWelcome();
            Controls.Add(main); Controls.Add(welcome); Controls.Add(detailsPanel); Controls.Add(footer); Controls.Add(banner);
            welcome.Visible = false;
            Log.Line += (t, imp) => Ui(() =>
            {
                details.AppendText(DateTime.Now.ToString("HH:mm:ss  ") + t + "\r\n");
                if (imp) status.Text = t;
            });
            HandleCreated += (s, e) => Theme.DarkTitleBar(this);
            FormClosing += (s, e) => { if (busy && e.CloseReason == CloseReason.UserClosing && MessageBox.Show(this, "An update is running. Close anyway? (It is tried again next start.)", "Duskbloods", MessageBoxButtons.YesNo) == DialogResult.No) e.Cancel = true; };
        }

        void Ui(Action a) { if (IsDisposed) return; if (InvokeRequired) { try { BeginInvoke(a); } catch { } } else a(); }

        // ---------------- layout ----------------
        void BuildFooter()
        {
            progress.SetBounds(28, 10, 600, 6);
            status.SetBounds(28, 22, 600, 22);
            play.Location = new Point(900 - 28 - 210, 14);
            play.Click += (s, e) => OnPlay();
            int x = 28;
            foreach (var l in new[] { Tuple.Create("Game folder", (Action)PickGame), Tuple.Create("Keys folder", (Action)(() => OpenFolder(pkg.P("user", "keys")))),
                                      Tuple.Create("Logs", (Action)(() => OpenFolder(pkg.P("user", "log")))), Tuple.Create("Details", (Action)(() => ShowDetails(!detailsPanel.Visible))) })
            {
                var b = new LinkLabel { Text = l.Item1, AutoSize = true, LinkColor = Theme.GoldDim, ActiveLinkColor = Theme.Gold, LinkBehavior = LinkBehavior.HoverUnderline, Font = Theme.Small, Location = new Point(x, 56) };
                var act = l.Item2; b.LinkClicked += (s, e) => act();
                footer.Controls.Add(b); x += TextRenderer.MeasureText(l.Item1, Theme.Small).Width + 18;
            }
            footer.Controls.Add(progress); footer.Controls.Add(status); footer.Controls.Add(play);
            Theme.Style(details); details.Font = new Font("Consolas", 8.5f); details.BackColor = Theme.Panel; details.ForeColor = Theme.Muted;
            detailsPanel.Padding = new Padding(28, 0, 28, 0); detailsPanel.Controls.Add(details);
        }

        void BuildMain()
        {
            var l0 = Theme.Section("Version"); l0.Location = new Point(28, 18);
            var l1 = Theme.Section("Party with friends"); l1.Location = new Point(28, 108);
            party.Location = new Point(28, 134);
            party.JoinRequested += c => SetParty(c);
            party.LeaveRequested += () => SetParty("");
            Theme.Style(version); version.DrawMode = DrawMode.OwnerDrawFixed; version.ItemHeight = 22;
            version.DrawItem += (s, e) =>
            {
                if (e.Index < 0) return;
                bool sel = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
                using (var b = new SolidBrush(sel ? Theme.Blood : Theme.PanelHi)) e.Graphics.FillRectangle(b, e.Bounds);
                TextRenderer.DrawText(e.Graphics, version.Items[e.Index].ToString(), Theme.Body, e.Bounds, version.Enabled ? Theme.Text : Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
            };
            version.SetBounds(28, 44, 500, 28);
            var vhint = new Label { Text = "The version is fixed while the game runs; close the game to switch.", ForeColor = Theme.Muted, Font = Theme.Small, AutoSize = true, Location = new Point(28, 76) };
            var l3 = Theme.Section("News"); l3.Location = new Point(560, 18);
            news.SetBounds(560, 44, 312, 170);
            var l4 = Theme.Section("Ready to play"); l4.Location = new Point(560, 228);
            checks.SetBounds(560, 254, 312, 140);
            main.Controls.AddRange(new Control[] { l0, version, vhint, l1, party, l3, news, l4, checks });
        }

        void ShowDetails(bool on)
        {
            if (detailsPanel.Visible == on) return;
            detailsPanel.Visible = on;
            ClientSize = new Size(ClientSize.Width, ClientSize.Height + (on ? detailsPanel.Height : -detailsPanel.Height));
        }

        // ---- party code: any time before the player presses search in the game (also while it runs) ----
        void SetParty(string code)
        {
            if (partyBusy || signin == null || signin.Pass == null) return;
            partyBusy = true; party.Working(true);
            Task.Run(() =>
            {
                string now = null, err = null;
                try { ChangeParty(code, out now, out err); }
                catch (Exception ex) { err = ex.Message; }
                finally { partyBusy = false; var n = now; var e = err; Ui(() => { party.Working(false); party.Show(n, e); }); if (now != null && last != null) ShowNews(); }
            });
        }

        // the party the server now has (null = unknown), or an error
        void ChangeParty(string code, out string now, out string err)
        {
            now = null; err = null;
            var r = signin.SetLobby(code);
            if (r.Supported)
            {
                if (!r.Ok) { err = r.Error; return; }
                now = r.Lobby; err = r.Error; if (last != null) { last.Lobby = now; last.LobbyError = r.Error; }
                Log.Info(now == "" ? "Left the party: normal matchmaking." : "Joined party " + now + ".");
                return;
            }
            // this server has no lobby-only request yet: a check-in also sets the party, but it replaces the console
            // ticket the running emulator uses - so only while no game runs
            if (gameRunning || Launch.EmulatorRunning()) { err = "This server cannot change the party while the game runs yet. Close the game, join, then press PLAY."; return; }
            var c = signin.Checkin(code, pickRelay: false);
            if (!c.Ok) { err = c.Error; return; }
            last = c; now = c.Lobby ?? ""; err = c.LobbyError;
            Log.Info(now == "" ? "Left the party: normal matchmaking." : "Joined party " + now + ".");
        }

        void BuildWelcome()
        {
            int y = 34;
            var h = new Label { Text = "Welcome, Bloodsworn.", Font = Theme.Big, ForeColor = Theme.Gold, AutoSize = true, Location = new Point(190, y) };
            var t = new Label { Text = "Type the invite code you were given (for example DUSK-ABCD-EFGH-JKMN).", AutoSize = true, ForeColor = Theme.Text, Location = new Point(190, y + 44) };
            Theme.Style(code); code.Font = new Font("Consolas", 14f); code.CharacterCasing = CharacterCasing.Upper; code.Location = new Point(190, y + 76);
            unameLbl.Location = new Point(190, y + 122);
            Theme.Style(uname); uname.Font = new Font("Consolas", 13f); uname.CharacterCasing = CharacterCasing.Lower; uname.Location = new Point(190, y + 144);
            welcomeErr.Location = new Point(190, y + 188);
            redeem.Location = new Point(190, y + 232);
            redeem.Click += (s, e) => OnRedeem();
            code.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; OnRedeem(); } };
            uname.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; OnRedeem(); } };
            var fine = new Label
            {
                Text = "Your personal pass is saved in this folder (user\\beta\\pass.txt) and only your Windows account can read it. Keep it to yourself.\r\n" +
                       "You need your OWN copy of the game and your OWN prod.keys / title.keys; nothing of that is downloaded.",
                AutoSize = false, Size = new Size(540, 60), ForeColor = Theme.Muted, Font = Theme.Small, Location = new Point(190, y + 300)
            };
            welcome.Controls.AddRange(new Control[] { h, t, code, unameLbl, uname, welcomeErr, redeem, fine });
        }

        void ShowWelcome(bool on) { Ui(() => { welcome.Visible = on; main.Visible = !on; play.Visible = !on; if (on) welcome.BringToFront(); }); }

        void SetNews(IEnumerable<Tuple<string, Color>> items)
        {
            Ui(() =>
            {
                news.Controls.Clear();
                foreach (var it in items)
                    news.Controls.Add(new Label { Text = "◆  " + it.Item1, ForeColor = it.Item2, AutoSize = false, Width = 288, Height = TextRenderer.MeasureText(it.Item1, Theme.Small, new Size(270, 400), TextFormatFlags.WordBreak).Height + 8, Font = Theme.Small });
            });
        }

        void SetChecks()
        {
            var rows = new List<Tuple<string, Check, Action, string>>
            {
                Tuple.Create("Game files", launch.Package(), (Action)null, (string)null),
                Tuple.Create("Your game folder", launch.Game(), (Action)PickGame, "Choose..."),
                Tuple.Create("Your keys", launch.Keys(), (Action)(() => OpenFolder(pkg.P("user", "keys"))), "Open folder"),
                Tuple.Create("Folder path", launch.PathLength(), (Action)null, (string)null),
            };
            Ui(() =>
            {
                checks.Controls.Clear();
                foreach (var r in rows)
                {
                    var p = new Panel { Width = 292, Height = r.Item2.Ok ? 24 : 58, BackColor = Theme.Panel, Margin = new Padding(0, 0, 0, 2) };
                    p.Controls.Add(new Label { Text = (r.Item2.Ok ? "✔  " : "✖  ") + r.Item1, ForeColor = r.Item2.Ok ? Theme.Good : Theme.Bad, Font = Theme.BodyBold, AutoSize = true, Location = new Point(0, 2) });
                    if (!r.Item2.Ok)
                    {
                        p.Controls.Add(new Label { Text = r.Item2.Fix, ForeColor = Theme.Muted, Font = Theme.Small, AutoSize = false, Size = new Size(r.Item3 != null ? 190 : 290, 32), Location = new Point(18, 24) });
                        if (r.Item3 != null) { var b = Theme.SmallButton(r.Item4); b.Size = new Size(88, 26); b.Location = new Point(204, 26); var a = r.Item3; b.Click += (s, e) => a(); p.Controls.Add(b); }
                    }
                    checks.Controls.Add(p);
                }
                bool ready = rows.All(r => r.Item2.Ok) && last != null && last.Ok && string.IsNullOrEmpty(last.UpdateRequired);
                play.Enabled = ready && !busy;
            });
        }

        void FillVersions()
        {
            var items = new List<Tuple<string, string>> { Tuple.Create((string)null, pkg.Release + " (normal)") };
            items.AddRange(launch.TestClients());
            Ui(() =>
            {
                version.Items.Clear();
                foreach (var it in items) version.Items.Add(new VersionItem { Client = it.Item1, Label = it.Item2 });
                version.SelectedIndex = 0;
                version.Enabled = items.Count > 1;
            });
        }
        sealed class VersionItem { public string Client, Label; public override string ToString() { return Label; } }

        // ---------------- start-up ----------------
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (opt.ShotsDir == null) Task.Run(() => Startup());
        }

        public void Startup()
        {
            busy = true;
            Ui(() => play.Enabled = false);
            try
            {
                Directory.CreateDirectory(pkg.UserBeta);
                Log.File = pkg.P("user", "beta", "launcher.log");
                if (opt.Mock) api = new MockApi(pkg);
                else
                {
                    if (!File.Exists(pkg.CaPem)) { Log.Info("beta\\beta_ca.pem is missing - the package is incomplete."); return; }
                    api = new BetaHttps(pkg.CaPem);
                }
                signin = new Signin(pkg, api) { SkipPing = opt.Mock };
                updater = new Updater(pkg, api); launch = new Launch(pkg);
                updater.Progress += (what, f) => Ui(() => { progress.Value = f; status.Text = what; });
                Log.Info("Connecting to the beta server...");
                if (!signin.SelectFrontDoor()) return;
                updater.UpdateStarter();
                if (signin.Pass == null) { busy = false; ShowWelcome(true); Ui(() => { status.Text = "First start: type your invite code."; code.Focus(); }); return; }
                ShowWelcome(false);
                SignedIn();
            }
            catch (Exception ex) { Log.Info("Start-up failed: " + ex.Message); }
            finally { busy = false; Ui(() => progress.Value = -1); if (launch != null) { SetChecks(); FillVersions(); } }
        }

        void SignedIn()
        {
            // opening the launcher = no party (as today: a start without a code leaves the lobby); join in the party box
            last = signin.Checkin("");
            if (!last.Ok)
            {
                Log.Info(last.Error);
                SetNews(new[] { Tuple.Create(last.Error, Theme.Bad) });
                if (signin.Pass == null) { ShowWelcome(true); }
                return;
            }
            banner.Right1 = last.Name; banner.Right2 = "Release " + pkg.Release; Ui(() => banner.Invalidate());
            Log.Info(last.UpdateRequired != null ? "The beta now runs release " + last.UpdateRequired + ". Updating..." : "Signed in as " + last.Name + ".");
            var pass = signin.Pass;
            updater.UpdateChannel(pass);
            updater.UpdateExtraClients(pass, last.Channels);
            if (last.UpdateRequired != null)
            {
                var again = signin.Checkin("");
                if (again.Ok && again.UpdateRequired == null) { last = again; Log.Info("Updated to release " + pkg.Release + "."); }
                else Log.Info("The update to release " + last.UpdateRequired + " did not finish. Close the launcher and start it again (it retries).");
            }
            if (SelfUpdate.Pending)
            {
                Log.Info("A new launcher was downloaded - restarting it...");
                if (SelfUpdate.Apply(opt.Args)) { Ui(Close); return; }
            }
            banner.Right2 = "Release " + pkg.Release; Ui(() => banner.Invalidate());
            ShowNews();
            Log.Info("Ready. Press PLAY (a party is optional).");
        }

        void ShowNews()
        {
            var n = new List<Tuple<string, Color>>();
            if (!string.IsNullOrEmpty(last.Notice)) n.Add(Tuple.Create(last.Notice, Theme.Gold));
            if (last.UpdateRequired != null) n.Add(Tuple.Create("This package must update to release " + last.UpdateRequired + " before it can join matches.", Theme.Bad));
            n.Add(Tuple.Create("Signed in as " + last.Name + " - valid for " + last.Hours.ToString("0") + " hours from this internet connection.", Theme.Text));
            n.Add(Tuple.Create("Release " + pkg.Release + (launch.TestClients().Count > 0 ? "; test clients for your pass are in the Version list." : "."), Theme.Text));
            if (!string.IsNullOrEmpty(last.Lobby)) n.Add(Tuple.Create("Party " + last.Lobby + ": press search in the game when everyone has joined.", Theme.Gold));
            n.Add(Tuple.Create("While you play, the organiser can ask for a copy of your log; the game keeps running.", Theme.Muted));
            SetNews(n);
        }

        void OnRedeem()
        {
            if (busy) return;
            var c = code.Text.Trim(); var u = uname.Visible ? uname.Text.Trim().ToLowerInvariant() : null;
            if (c.Length == 0) { welcomeErr.Text = "No code typed."; return; }
            if (u != null && !Signin.ValidName(u)) { welcomeErr.Text = "Use 1-24 letters, digits, - or _ (start with a letter or digit), no spaces."; return; }
            busy = true; welcomeErr.Text = ""; redeem.Enabled = false;
            Task.Run(() =>
            {
                try
                {
                    var r = signin.Redeem(c, u);
                    if (r.NeedName)
                    {
                        Ui(() => { unameLbl.Visible = uname.Visible = true; welcomeErr.Text = r.Error != null ? "Not accepted: " + r.Error + " (your code is not used up)." : ""; uname.Focus(); });
                        return;
                    }
                    if (!r.Ok) { Ui(() => welcomeErr.Text = "Not accepted: " + r.Error); return; }
                    Log.Info("Welcome, " + r.Name + ".");
                    Thread.Sleep(opt.Mock ? 0 : 6000);   // the relay re-reads its pass list every 5 s (seen 2026-11-19)
                    ShowWelcome(false);
                    busy = true; SignedIn();
                }
                catch (Exception ex) { Ui(() => welcomeErr.Text = ex.Message); }
                finally { busy = false; Ui(() => redeem.Enabled = true); if (signin.Pass != null) { SetChecks(); FillVersions(); } }
            });
        }

        // ---------------- PLAY ----------------
        void OnPlay()
        {
            if (busy) return;
            var client = (version.SelectedItem as VersionItem) != null ? ((VersionItem)version.SelectedItem).Client : null;
            var clientLabel = version.SelectedItem != null ? version.SelectedItem.ToString() : "";
            busy = true; play.Enabled = false;
            Task.Run(() =>
            {
                try { PlayFlow(client, clientLabel); }
                catch (Exception ex) { Log.Info("Could not start: " + ex.Message); }
                finally { busy = false; gameRunning = false; SetChecks(); Ui(() => { WindowState = FormWindowState.Normal; Activate(); play.Text = "PLAY"; version.Enabled = version.Items.Count > 1; }); }
            });
        }

        void PlayFlow(string client, string clientLabel)
        {
            // a code typed in the party box but not joined yet: join it now (before the start, so the check-in fallback is safe)
            var typed = party.Code;
            if (Signin.ValidLobby(typed) && typed != party.Current)
            {
                string now, err; ChangeParty(typed, out now, out err);
                Ui(() => party.Show(now, err));
                if (now == null) { Log.Info("Party: " + err); return; }
            }
            if (last.UpdateRequired != null) { Log.Info("This package is not on the current release yet - start the launcher again to finish the update."); return; }
            if (Launch.EmulatorRunning()) { Log.Info("A Duskbloods emulator is already running. Close it first."); return; }
            var game = launch.GameFolder;
            var server = api.Door.Addr;
            var lan = opt.Mock ? "192.0.2.10" : Launch.LocalAddressTowards(server);
            var env = launch.BuildEnv(game, server, signin.Pass, pkg.ReadLine1("user", "beta", "name.txt"), lan);
            if (opt.DryRun)
            {
                // the PROTOTYPE: show what would start; nothing is changed, nothing is started
                var lines = new List<string> { "WOULD START (prototype, nothing was started):", "  " + (client == null ? "" : client + "\\") + Pkg.LauncherExe + " --two-instances --join <front door>", "  version: " + clientLabel + ", party: " + (party.Current == "" ? "none" : party.Current), "  environment:" };
                foreach (var kv in env.OrderBy(k => k.Key))
                    lines.Add("    " + kv.Key + " = " + (kv.Value == null ? "(removed)" : kv.Key == "EDEN_NX2_DUSK_TOKEN" ? "<your pass>" : kv.Key == "EDEN_NX2_DUSK_SHARE" ? "net://<relay>/..." : kv.Key == "DUSK_ZT_IP" ? "<this PC>" : kv.Key == "DUSK_GAME" ? @"<your game folder>\base\exefs\main" : kv.Value));
                foreach (var l in lines) Log.Detail(l);
                Log.Info("Prototype: the start was only simulated (see Details).");
                Ui(() => ShowDetails(true));
                return;
            }
            launch.PrepareFolders(game);
            launch.SwapPki();
            try
            {
                if (client != null && !launch.ClientPrepare(client, "prepare")) { Log.Info("Test client " + client + " could not be set up - starting the normal client instead."); client = null; }
                SaveName.Apply(pkg);
                Log.Info("Playing as " + last.Name + ". In the game: go online and search for a match.");
                gameRunning = true;
                // the window stays open (behind the game): the party box works until the player presses search
                Ui(() => { play.Text = "PLAYING"; version.Enabled = false; });
                using (var p = launch.Start(env, server, client))
                using (var stop = new CancellationTokenSource())
                {
                    var poller = new LogPoller(pkg, api, signin.Pass);
                    poller.Sent += t => Log.Info(t);
                    var pt = Task.Run(() => poller.Run(stop.Token));
                    p.WaitForExit();
                    stop.Cancel();
                }
                if (client != null) launch.ClientPrepare(client, "cleanup");
                Log.Info("Game closed. Press PLAY to play again.");
            }
            finally { launch.RestorePki(); }
        }

        void PickGame()
        {
            using (var d = new FolderBrowserDialog { Description = "Choose \"THE DUSKBLOODS NETWORK TEST VER\" (the folder that holds base\\exefs\\main).", ShowNewFolderButton = false })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                var g = Launch.NormaliseGame(d.SelectedPath);
                if (g == null) { MessageBox.Show(this, "That folder does not hold base\\exefs\\main. Choose \"THE DUSKBLOODS NETWORK TEST VER\".", "Duskbloods"); return; }
                launch.GameFolder = g; SetChecks();
            }
        }

        static void OpenFolder(string f) { Directory.CreateDirectory(f); Process.Start("explorer.exe", "\"" + f + "\""); }

        // ---------------- screenshots of the prototype (mock mode only) ----------------
        public void Shot(string file) { using (var b = new Bitmap(Width, Height)) { DrawToBitmap(b, new Rectangle(0, 0, Width, Height)); b.Save(file, System.Drawing.Imaging.ImageFormat.Png); } }
        public void ShotScenes(string dir)
        {
            Directory.CreateDirectory(dir);
            Startup(); Application.DoEvents();
            Shot(Path.Combine(dir, "1_start_screen.png"));
            party.Code = "NIGHT7"; string pn, pe; ChangeParty("NIGHT7", out pn, out pe); party.Show(pn, pe); ShowNews();
            if (version.Items.Count > 1) version.SelectedIndex = 1;
            Application.DoEvents(); Shot(Path.Combine(dir, "2_party_and_test_client.png"));
            // the window while the game runs (simulated): version locked, party box still live
            gameRunning = true; play.Text = "PLAYING"; play.Enabled = false; version.Enabled = false; status.Text = "Playing as nightwalker. In the game: go online and search for a match.";
            Application.DoEvents(); Shot(Path.Combine(dir, "2b_while_playing.png"));
            gameRunning = false; play.Text = "PLAY"; version.Enabled = true; SetChecks();
            ChangeParty("", out pn, out pe); party.Show(pn, pe); party.Code = ""; ShowNews(); version.SelectedIndex = 0;
            OnPlayDrySync(); ShowDetails(true); Application.DoEvents(); Shot(Path.Combine(dir, "3_play_simulated_details.png"));
            ShowDetails(false);
            progress.Value = 0.42; status.Text = "Package: updating 3 file(s), 212.4 MB...  eglantine-netpatch.exe"; play.Enabled = false; Application.DoEvents();
            Shot(Path.Combine(dir, "4_updating.png"));
            progress.Value = -1; ShowWelcome(true); Application.DoEvents(); Shot(Path.Combine(dir, "5_first_start_code.png"));
            unameLbl.Visible = uname.Visible = true; code.Text = "DUSK-ABCD-EFGH-JKMN"; uname.Text = "nightwalker"; Application.DoEvents();
            Shot(Path.Combine(dir, "6_first_start_name.png"));
        }
        void OnPlayDrySync() { PlayFlow(null, version.SelectedItem.ToString()); Application.DoEvents(); }
    }
}
