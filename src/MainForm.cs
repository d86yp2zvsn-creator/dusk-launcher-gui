// MainForm.cs - the launcher window = SETUP ONLY (owner 2026-11-27): first start (player name), version, Voice & Audio,
// news, ready checks, PLAY. Lobbies / parties are joined IN THE GAME (overlay), never here: the launcher checks in without a code.
//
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
        public bool Mock, DryRun, AfterUpdate;   // DryRun = --simulate (and always with --mock / screenshots): PLAY only shows the plan
        public string ShotsDir;
        public string[] Args = new string[0];
    }

    public sealed class MainForm : Form
    {
        readonly Options opt;
        readonly Pkg pkg;
        IBetaApi api;
        Signin signin; Updater updater; Launch launch;
        readonly Label voiceSummary = new Label { AutoSize = false, ForeColor = Theme.Text, Font = Theme.Small, BackColor = Color.Transparent };
        readonly Label voiceSupport = new Label { AutoSize = false, ForeColor = Theme.Muted, Font = Theme.Small, BackColor = Color.Transparent };
        readonly DuskButton voiceBtn = new DuskButton { Kind = DuskButton.Style.Plain, Text = "Voice && Audio settings...", Font = Theme.Body };
        readonly CheckBox diagUploadOptIn = new CheckBox { Text = "Allow diagnostic log uploads (opt-in, excludes crash dumps)", ForeColor = Theme.Muted, Font = Theme.Small, AutoSize = true, BackColor = Color.Transparent };
        readonly LinkLabel previewLogsLink = new LinkLabel { Text = "Preview logs...", AutoSize = true, LinkColor = Theme.GoldDim, ActiveLinkColor = Theme.Gold, LinkBehavior = LinkBehavior.HoverUnderline, Font = Theme.Small, BackColor = Color.Transparent };
        CheckinResult last;
        volatile bool busy, gameRunning;

        readonly Banner banner = new Banner();
        readonly Panel welcome = new Panel { Dock = DockStyle.Fill, BackColor = Color.Transparent };
        readonly Panel main = new Panel { Dock = DockStyle.Fill, BackColor = Color.Transparent };
        readonly Panel footer = new Panel { Dock = DockStyle.Bottom, Size = new Size(900, 92), BackColor = Color.Transparent };   // design width BEFORE anchoring (else Right-anchored PLAY lands off-screen)
        readonly Panel detailsPanel = new Panel { Dock = DockStyle.Bottom, Height = 150, BackColor = Theme.Bg, Visible = false };
        readonly TextBox details = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };
        readonly Label status = new Label { AutoSize = false, AutoEllipsis = true, ForeColor = Theme.Muted, Font = Theme.Body };
        readonly DuskProgress progress = new DuskProgress();
        readonly DuskButton play = new DuskButton { Kind = DuskButton.Style.Play, Text = "PLAY", Font = Theme.Big, Size = new Size(210, 54) };
        readonly ComboBox version = new ComboBox();
        readonly FlowLayoutPanel news = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, BackColor = Theme.Panel, Padding = new Padding(10, 8, 6, 6) };
        readonly FlowLayoutPanel checks = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, BackColor = Theme.Panel, Padding = new Padding(10, 8, 6, 6) };
        // first start (defaults to no-code guest connect; optional toggle for Discord invite codes)
        bool useInviteCode;
        readonly Label welcomePrompt = new Label { AutoSize = true, ForeColor = Theme.Text };
        readonly TextBox code = new TextBox { Width = 320, Visible = false };
        readonly TextBox uname = new TextBox { Width = 320, Visible = true };
        readonly Label unameLbl = new Label { Text = "Player name (optional — leave blank for a guest name; letters, digits, - or _):", AutoSize = true, ForeColor = Theme.Muted, Font = Theme.Small, Visible = true };
        readonly Label welcomeErr = new Label { AutoSize = false, Width = 520, Height = 40, ForeColor = Theme.Bad, Font = Theme.Body };
        readonly DuskButton redeem = new DuskButton { Kind = DuskButton.Style.Play, Text = "CONNECT", Font = Theme.Heading, Size = new Size(160, 42) };
        readonly LinkLabel modeToggle = new LinkLabel { Text = "Have an invite code?", AutoSize = true, LinkColor = Theme.Gold, ActiveLinkColor = Theme.Text, Font = Theme.Small, BackColor = Color.Transparent };

        public MainForm(Options o)
        {
            opt = o; pkg = new Pkg(o.Folder);
            Text = "Duskbloods launcher " + Program.Version; BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Body;
            // designed at 96 DPI as 900x680; Dpi.Fit below scales it to the display, makes it resizable and fits it on screen
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(900, 680); FormBorderStyle = FormBorderStyle.Sizable; MaximizeBox = true; StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            BuildFooter(); BuildMain(); BuildWelcome();
            Controls.Add(main); Controls.Add(welcome); Controls.Add(detailsPanel); Controls.Add(footer); Controls.Add(banner);
            // the owner's game art behind everything (embedded); translucent cards keep the text readable
            DoubleBuffered = true; BackgroundImageLayout = ImageLayout.None;
            Resize += (s, e) => SetArt(); SetArt();
            news.BackColor = checks.BackColor = Color.FromArgb(200, 18, 13, 15);
            // content scrolls when the window is smaller than the layout (small screens / big scaling): nothing unreachable
            main.AutoScroll = welcome.AutoScroll = true;
            main.AutoScrollMargin = welcome.AutoScrollMargin = new Size(16, 16);
            main.Paint += (s, e) => { var r = Dpi.R(16, 8, 528, 340); r.Offset(main.AutoScrollPosition); Art.Card(e.Graphics, r, 165); };
            welcome.Paint += (s, e) => { var r = Dpi.R(170, 18, 580, 380); r.Offset(welcome.AutoScrollPosition); Art.Card(e.Graphics, r, 190); };
            foreach (var pnl in new[] { main, welcome }) { var q = pnl; q.Scroll += (s, e) => q.Invalidate(true); q.MouseWheel += (s, e) => q.Invalidate(true); }
            welcome.Visible = false;
            Log.Line += (t, imp) => Ui(() =>
            {
                details.AppendText(DateTime.Now.ToString("HH:mm:ss  ") + t + "\r\n");
                if (imp) status.Text = t;
            });
            HandleCreated += (s, e) => Theme.DarkTitleBar(this);
            // the ready checks follow the folder (keys put in, game folder chosen) without a restart
            var recheck = new System.Windows.Forms.Timer { Interval = 3000 };
            recheck.Tick += (s, e) => { if (!busy && launch != null && main.Visible && opt.ShotsDir == null) SetChecks(); };
            recheck.Start();
            Dpi.Fit(this, new Size(600, 420));
            FormClosing += (s, e) => { if (busy && e.CloseReason == CloseReason.UserClosing && MessageBox.Show(this, "An update is running. Close anyway? (It is tried again next start.)", "Duskbloods", MessageBoxButtons.YesNo) == DialogResult.No) e.Cancel = true; };
        }

        void Ui(Action a) { if (IsDisposed) return; if (InvokeRequired) { try { BeginInvoke(a); } catch { } } else a(); }

        // ---------------- layout ----------------
        void BuildFooter()
        {
            progress.SetBounds(28, 10, 600, 6);
            status.SetBounds(28, 22, 600, 22);
            play.Location = new Point(900 - 28 - 210, 14);
            play.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            progress.Anchor = status.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            play.Click += (s, e) => OnPlay();
            int x = 28;
            foreach (var l in new[] { Tuple.Create("Game (folder or file)", (Action)PickGame), Tuple.Create("Keys folder", (Action)(() => OpenFolder(pkg.P("user", "keys")))),
                                      Tuple.Create("Logs", (Action)(() => OpenFolder(pkg.P("user", "log")))), Tuple.Create("Details", (Action)(() => ShowDetails(!detailsPanel.Visible))) })
            {
                var b = new LinkLabel { Text = l.Item1, AutoSize = true, LinkColor = Theme.GoldDim, ActiveLinkColor = Theme.Gold, LinkBehavior = LinkBehavior.HoverUnderline, Font = Theme.Small, Location = new Point(x, 56) };
                var act = l.Item2; b.LinkClicked += (s, e) => act();
                footer.Controls.Add(b); x += TextRenderer.MeasureText(l.Item1, Theme.Small).Width + 18;
            }
            footer.Controls.Add(progress); footer.Controls.Add(status); footer.Controls.Add(play);
            Theme.Style(details); details.Font = new Font("Consolas", Dpi.Pt(8.5f)); details.BackColor = Theme.Panel; details.ForeColor = Theme.Muted;
            detailsPanel.Padding = new Padding(28, 0, 28, 0); detailsPanel.Controls.Add(details);
        }

        void BuildMain()
        {
            var l0 = Theme.Section("Version"); l0.Location = new Point(28, 18);
            var l1 = Theme.Section("Voice & Audio"); l1.Location = new Point(28, 108);
            voiceSummary.SetBounds(28, 136, 500, 36);
            voiceSupport.SetBounds(28, 174, 500, 20);
            voiceBtn.SetBounds(28, 200, 220, 32);
            voiceBtn.Click += (s, e) => OpenVoice();
            diagUploadOptIn.Location = new Point(28, 246);
            diagUploadOptIn.Checked = LogPoller.DiagnosticUploadEnabled(pkg);
            diagUploadOptIn.CheckedChanged += (s, e) =>
            {
                try { LogPoller.SetDiagnosticUploadEnabled(pkg, diagUploadOptIn.Checked); Log.Info("Diagnostic log uploads: " + (diagUploadOptIn.Checked ? "enabled (opt-in, crash dumps excluded)." : "disabled.")); }
                catch (Exception ex) { Log.Detail("Could not save log upload preference: " + ex.Message); }
            };
            previewLogsLink.Location = new Point(28, 270);
            previewLogsLink.LinkClicked += (s, e) => PreviewLogs(false);
            var lobbyNote = new Label { Text = "Playing with friends? Lobbies and parties are joined in the game.", ForeColor = Theme.Muted, Font = Theme.Small, AutoSize = true, BackColor = Color.Transparent, Location = new Point(28, 300) };
            version.SelectedIndexChanged += (s, e) => ShowVoice();
            Theme.Style(version); version.DrawMode = DrawMode.OwnerDrawFixed; version.ItemHeight = Dpi.I(22);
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
            checks.SetBounds(560, 254, 312, 212);
            main.Controls.AddRange(new Control[] { l0, version, vhint, l1, voiceSummary, voiceSupport, voiceBtn, diagUploadOptIn, previewLogsLink, lobbyNote, l3, news, l4, checks });
        }

        void SetArt()
        {
            var old = BackgroundImage;
            BackgroundImage = Art.Compose(ClientSize, banner.Height);
            banner.Invalidate();
            if (old != null) old.Dispose();
        }

        void ShowDetails(bool on)
        {
            if (detailsPanel.Visible == on) return;
            detailsPanel.Visible = on;
            if (WindowState != FormWindowState.Normal) return;
            // grow / shrink by the details height, never past the bottom of the screen (the content scrolls instead)
            var wa = Dpi.WorkArea(this);
            int h = Height + (on ? detailsPanel.Height : -detailsPanel.Height);
            h = Math.Max(MinimumSize.Height, Math.Min(h, wa.Bottom - Top));
            Height = h;
        }

        // ---- Voice & Audio ----
        void ShowVoice()
        {
            var vs = VoiceSettings.Load(pkg);
            voiceSummary.Text = vs.Saved ? vs.Summary() : "Not set yet: the game uses its own defaults (Windows default devices, push-to-talk B).";
            var it = version.SelectedItem as VersionItem;
            var exe = it == null || it.Client == null ? (Pkg.FindEmulator(pkg.Folder) ?? pkg.P(Pkg.EmulatorExe)) : (Pkg.FindEmulator(pkg.P(it.Client)) ?? pkg.P(it.Client, Pkg.EmulatorExe));
            voiceSupport.Text = "";
            System.Threading.Tasks.Task.Run(() =>
            {
                var has = VoiceSettings.ClientHasVoice(exe);
                Ui(() => voiceSupport.Text = has == null ? "" : has.Value ? "This version has voice chat." : "This version has no voice chat yet - the settings wait for one that has.");
            });
        }

        // Preview scrubbed diagnostic logs and optionally confirm upload
        bool PreviewLogs(bool confirmMode, List<Tuple<string, string>> items = null)
        {
            string runName = null;
            if (items == null) items = LogPoller.CollectScrubbedLogs(pkg, signin != null ? signin.Pass : null, null, out runName);
            var sb = new System.Text.StringBuilder();
            if (items.Count == 0)
            {
                sb.AppendLine("No allowlisted diagnostic log files found yet.");
            }
            else
            {
                sb.AppendLine("Files included (crash dumps .dmp are NEVER collected):");
                foreach (var it in items) sb.AppendLine("  - " + it.Item1 + " (" + it.Item2.Length + " chars, scrubbed)");
                sb.AppendLine();
                foreach (var it in items)
                {
                    sb.AppendLine("=== " + it.Item1 + " ===");
                    var snippet = it.Item2.Length > 4000 ? it.Item2.Substring(it.Item2.Length - 4000) : it.Item2;
                    sb.AppendLine(snippet);
                    sb.AppendLine();
                }
            }
            bool approved = false;
            Action show = () =>
            {
                using (var dlg = new Form { Text = confirmMode ? "Confirm diagnostic log upload" : "Diagnostic log preview", Size = new Size(680, 480), StartPosition = FormStartPosition.CenterParent, BackColor = Theme.Bg, ForeColor = Theme.Text })
                {
                    var tb = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, Dock = DockStyle.Fill, Font = new Font("Consolas", 9f), BackColor = Theme.Panel, ForeColor = Theme.Text, Text = sb.ToString() };
                    var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8), BackColor = Theme.Bg };
                    var closeBtn = new Button { Text = confirmMode ? "Cancel" : "Close", DialogResult = DialogResult.Cancel, AutoSize = true };
                    bar.Controls.Add(closeBtn);
                    if (confirmMode)
                    {
                        var sendBtn = new Button { Text = "Send scrubbed logs", DialogResult = DialogResult.OK, AutoSize = true };
                        bar.Controls.Add(sendBtn);
                        dlg.AcceptButton = sendBtn;
                    }
                    dlg.CancelButton = closeBtn;
                    dlg.Controls.Add(tb); dlg.Controls.Add(bar);
                    approved = dlg.ShowDialog(this) == DialogResult.OK;
                }
            };
            if (InvokeRequired) { try { Invoke(show); } catch { approved = false; } } else show();
            return approved;
        }
        void OpenVoice()
        {
            using (var f = new VoiceForm(pkg, voiceSupport.Text))
                if (f.ShowDialog(this) == DialogResult.OK) { ShowVoice(); Log.Info("Voice & Audio settings saved (used from the next game start)."); }
        }

        // a preset from the environment or user\beta\local.cmd (plain set "NAME=VALUE" lines), null = none
        string Preset(string name)
        {
            var v = Environment.GetEnvironmentVariable(name);
            if (v != null) return v;
            string lv; return launch != null && launch.LocalCmd().TryGetValue(name, out lv) ? (lv ?? "") : null;
        }

        void BuildWelcome()
        {
            int y = 34;
            var h = new Label { Text = "Welcome, Bloodsworn.", Font = Theme.Big, ForeColor = Theme.Gold, AutoSize = true, Location = new Point(190, y) };
            welcomePrompt.Text = "No invite code required — pick a player name and connect straight to the server.";
            welcomePrompt.Location = new Point(190, y + 44);
            Theme.Style(code); code.Font = new Font("Consolas", Dpi.Pt(14f)); code.CharacterCasing = CharacterCasing.Upper; code.Location = new Point(190, y + 76);
            unameLbl.Location = new Point(190, y + 74);
            Theme.Style(uname); uname.Font = new Font("Consolas", Dpi.Pt(13f)); uname.CharacterCasing = CharacterCasing.Lower; uname.Location = new Point(190, y + 98);
            welcomeErr.Location = new Point(190, y + 188);
            redeem.Location = new Point(190, y + 232);
            modeToggle.Location = new Point(370, y + 244);
            redeem.Click += (s, e) => OnRedeem();
            modeToggle.Click += (s, e) => ToggleWelcomeMode(!useInviteCode);
            code.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; OnRedeem(); } };
            uname.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; OnRedeem(); } };
            var fine = new Label
            {
                Text = "Your personal pass is saved in this folder (user\\beta\\pass.txt) and only your Windows account can read it. Keep it to yourself.\r\n" +
                       "You need your OWN copy of the game and your OWN prod.keys / title.keys; nothing of that is downloaded.",
                AutoSize = false, Size = new Size(540, 84), ForeColor = Theme.Muted, Font = Theme.Small, Location = new Point(190, y + 300)
            };
            welcome.Controls.AddRange(new Control[] { h, welcomePrompt, code, unameLbl, uname, welcomeErr, redeem, modeToggle, fine });
        }

        void ToggleWelcomeMode(bool inviteMode)
        {
            useInviteCode = inviteMode;
            welcomeErr.Text = "";
            if (inviteMode)
            {
                welcomePrompt.Text = "Type the invite code you were given (for example DUSK-ABCD-EFGH-JKMN).";
                code.Visible = true;
                unameLbl.Text = "This code lets you pick the name other players will see (letters, digits, - or _):";
                unameLbl.Location = new Point(Dpi.I(190), Dpi.I(34 + 122));
                uname.Location = new Point(Dpi.I(190), Dpi.I(34 + 144));
                unameLbl.Visible = uname.Visible = false;
                redeem.Text = "CONTINUE";
                modeToggle.Text = "Connect without a code";
                code.Focus();
            }
            else
            {
                welcomePrompt.Text = "No invite code required — pick a player name and connect straight to the server.";
                code.Visible = false;
                unameLbl.Text = "Player name (optional — leave blank for a guest name; letters, digits, - or _):";
                unameLbl.Location = new Point(Dpi.I(190), Dpi.I(34 + 74));
                uname.Location = new Point(Dpi.I(190), Dpi.I(34 + 98));
                unameLbl.Visible = uname.Visible = true;
                redeem.Text = "CONNECT";
                modeToggle.Text = "Have an invite code?";
                uname.Focus();
            }
        }

        void ShowWelcome(bool on) { Ui(() => { welcome.Visible = on; main.Visible = !on; play.Visible = !on; if (on) welcome.BringToFront(); }); }

        void SetNews(IEnumerable<Tuple<string, Color>> items)
        {
            Ui(() =>
            {
                news.Controls.Clear();
                foreach (var it in items)
                    news.Controls.Add(new Label { Text = "\u25C6  " + it.Item1, BackColor = Color.Transparent, ForeColor = it.Item2, AutoSize = false, Width = Dpi.I(288), Height = TextRenderer.MeasureText("\u25C6  " + it.Item1, Theme.Small, new Size(Dpi.I(282), 2000), TextFormatFlags.WordBreak).Height + Dpi.I(8), Font = Theme.Small });
            });
        }

        // Everything the start does, once more: connection, check-in, downloads. For the Retry buttons.
        void Retry()
        {
            if (busy || gameRunning) return;
            busy = true; checksSig = null; play.Enabled = false;
            foreach (Control c in checks.Controls) c.Enabled = false;
            status.Text = "Trying again...";
            Task.Run(() => Startup());
        }

        // The files are in order only when they are all there AND the last download finished for the release in use.
        Check FilesCheck()
        {
            var c = launch.Package();
            var why = updater != null ? updater.LastError : null;
            bool old = last != null && last.Ok && !string.IsNullOrEmpty(last.UpdateRequired);
            if (c.Ok && !old && launch.OnlinePlugin().Ok) return c;
            if (why != null) return new Check { Problem = "The download did not finish.", Fix = why };
            if (old) return new Check { Problem = "An update is needed.", Fix = "The update to release " + last.UpdateRequired + " did not finish." };
            return c;
        }
        // the connection row: shown only when there is a problem to fix
        string signinError;

        Control pickAt;
        string checksSig;
        void SetChecks()
        {
            var rows = new List<Tuple<string, Check, Action, string>>
            {
                Tuple.Create("Game files", FilesCheck(), (Action)Retry, "Retry"),
                Tuple.Create("Online plugin", launch.OnlinePlugin(), (Action)null, (string)null),
                Tuple.Create("Your game", launch.Game(), (Action)PickGame, "Choose..."),
                Tuple.Create("Your keys", launch.Keys(), (Action)(() => OpenFolder(pkg.P("user", "keys"))), "Open folder"),
                Tuple.Create("Folder path", launch.PathLength(), (Action)null, (string)null),
            };
            if (signinError != null) rows.Insert(0, Tuple.Create("Connection", new Check { Problem = "Not connected.", Fix = signinError }, (Action)Retry, "Retry"));
            var sig = string.Join("|", rows.Select(r => r.Item2.Ok ? "1" : r.Item2.Fix));
            Ui(() =>
            {
                bool ready0 = rows.All(r => r.Item2.Ok) && last != null && last.Ok && string.IsNullOrEmpty(last.UpdateRequired);
                if (sig == checksSig) { if (!gameRunning) play.Enabled = ready0 && !busy; return; }   // nothing changed: no redraw
                checksSig = sig;
                checks.Controls.Clear();
                foreach (var r in rows)
                {
                    // a row is as tall as its text: a reason from the server or Windows can be long
                    int textW = Dpi.I(r.Item3 != null ? 172 : 262);
                    int textH = r.Item2.Ok ? 0 : Math.Max(Dpi.I(r.Item3 != null ? 30 : 16), TextRenderer.MeasureText(r.Item2.Fix, Theme.Small, new Size(textW, 4000), TextFormatFlags.WordBreak).Height + Dpi.I(2));
                    var p = new Panel { Width = Dpi.I(282), Height = r.Item2.Ok ? Dpi.I(24) : Dpi.I(26) + textH, BackColor = Color.Transparent, Margin = new Padding(0, 0, 0, 2) };
                    p.Controls.Add(new Label { Text = (r.Item2.Ok ? "\u2714  " : "\u2716  ") + r.Item1, ForeColor = r.Item2.Ok ? Theme.Good : Theme.Bad, Font = Theme.BodyBold, AutoSize = true, Location = new Point(0, Dpi.I(2)) });
                    if (!r.Item2.Ok)
                    {
                        p.Controls.Add(new Label { Text = r.Item2.Fix, ForeColor = Theme.Muted, Font = Theme.Small, AutoSize = false, Size = new Size(textW, textH), Location = Dpi.R(18, 24, 0, 0).Location });
                        if (r.Item3 != null) { var b = Theme.SmallButton(r.Item4); b.Size = Dpi.Sz(88, 26); b.Location = Dpi.R(192, 26, 0, 0).Location; var a = r.Item3; b.Click += (s, e) => { pickAt = b; a(); }; p.Controls.Add(b); }
                    }
                    checks.Controls.Add(p);
                }
                bool ready = rows.All(r => r.Item2.Ok) && last != null && last.Ok && string.IsNullOrEmpty(last.UpdateRequired);
                play.Enabled = ready && !busy && !gameRunning;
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
                // the last pick, while that test client is still offered (else the normal client)
                var lastPick = pkg.ReadLine1("user", "beta", "launcher_version.txt");
                int idx = items.FindIndex(it => it.Item1 != null && it.Item1 == lastPick);
                version.SelectedIndex = idx > 0 ? idx : 0;
                version.Enabled = items.Count > 1;
                ShowVoice();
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
            busy = true; signinError = null;
            Ui(() => play.Enabled = false);
            try
            {
                Directory.CreateDirectory(pkg.UserBeta);
                Log.File = pkg.P("user", "beta", "launcher.log");
#if DEBUG || SELFTEST
                if (opt.Mock) api = new MockApi(pkg);
                else
#endif
                {
                    if (!File.Exists(pkg.CaPem)) { Log.Info("beta\\beta_ca.pem is missing - the package is incomplete."); return; }
                    api = new BetaHttps(pkg.CaPem);
                }
                signin = new Signin(pkg, api) { SkipPing = opt.Mock };
                updater = new Updater(pkg, api); launch = new Launch(pkg);
                updater.Progress += (what, f) => Ui(() => { progress.Value = f; status.Text = what; });
                Log.Info("Connecting to the beta server...");
                if (!signin.SelectFrontDoor()) { signinError = "The file beta\\relays.txt is missing or empty. Extract the whole zip again."; return; }
                updater.UpdateStarter();
                if (signin.Pass == null) { busy = false; ShowWelcome(true); Ui(() => { status.Text = "Pick a player name, or leave it blank, then press CONNECT."; uname.Focus(); }); return; }
                ShowWelcome(false);
                SignedIn();
            }
            catch (Exception ex) { signinError = ex.Message; Log.Info("Start-up failed: " + ex.Message); }
            finally { busy = false; Ui(() => progress.Value = -1); if (launch != null) { SetChecks(); FillVersions(); } }
        }

        void SignedIn()
        {
            // setup only: the check-in carries NO lobby code (a check-in without one leaves any lobby); lobbies and parties
            // are joined in the game. A DUSK_LOBBY / DUSK_PARTY preset in local.cmd is ignored (and kept out of the game).
            const string startLobby = "";
            var preset = Preset("DUSK_LOBBY");
            if (!string.IsNullOrEmpty(preset) && preset.Trim() != "-") Log.Info("DUSK_LOBBY in your local.cmd is ignored: lobbies are joined in the game now.");
            last = signin.Checkin(startLobby);
            if (!last.Ok)
            {
                Log.Info(last.Error);
                SetNews(new[] { Tuple.Create(last.Error, Theme.Bad) });
                if (signin.Pass == null) { ShowWelcome(true); var why = last.Error; Ui(() => { ToggleWelcomeMode(false); welcomeErr.Text = why; }); }
                else signinError = last.Error;
                return;
            }
            banner.Right1 = last.Name; banner.Right2 = "Release " + pkg.Release; Ui(() => banner.Invalidate());
            Log.Info(last.UpdateRequired != null ? "The beta now runs release " + last.UpdateRequired + ". Updating..." : "Signed in as " + last.Name + ".");
            var pass = signin.Pass;
            updater.UpdateChannel(pass);
            updater.UpdateExtraClients(pass, last.Channels);
            if (last.UpdateRequired != null)
            {
                var again = signin.Checkin(startLobby);
                if (again.Ok && again.UpdateRequired == null) { last = again; Log.Info("Updated to release " + pkg.Release + "."); }
                else Log.Info("The update to release " + last.UpdateRequired + " did not finish. Press Retry on the right.");
            }
            if (SelfUpdate.Pending)
            {
                Log.Info("A new launcher was downloaded - restarting it...");
                if (SelfUpdate.Apply(opt.Args)) { Ui(Close); return; }
            }
            banner.Right2 = "Release " + pkg.Release; Ui(() => banner.Invalidate());
            ShowNews();
            bool ready = launch.Package().Ok && launch.OnlinePlugin().Ok && launch.Game().Ok && launch.Keys().Ok && launch.PathLength().Ok;
            if (!FilesCheck().Ok) Log.Info("The download did not finish. Press Retry on the right.");
            else if (updater.LastError != null) Log.Info("Could not check for updates, using the files you have. " + updater.LastError);
            else Log.Info(ready ? "Ready. Press PLAY." : "Finish the setup checks on the right, then press PLAY.");
        }

        void ShowNews()
        {
            var n = new List<Tuple<string, Color>>();
            if (!string.IsNullOrEmpty(last.Notice)) n.Add(Tuple.Create(last.Notice, Theme.Gold));
            if (last.UpdateRequired != null) n.Add(Tuple.Create("This package must update to release " + last.UpdateRequired + " before it can join matches.", Theme.Bad));
            n.Add(Tuple.Create("Signed in as " + last.Name + " - valid for " + last.Hours.ToString("0") + " hours from this internet connection.", Theme.Text));
            n.Add(Tuple.Create("Release " + pkg.Release + (launch.TestClients().Count > 0 ? "; test clients for your pass are in the Version list." : "."), Theme.Text));
            n.Add(Tuple.Create("Diagnostic log uploads are off by default (opt-in only; crash dumps are never uploaded).", Theme.Muted));
            SetNews(n);
        }

        void OnRedeem()
        {
            if (busy) return;
            bool invite = useInviteCode;
            var c = code.Text.Trim();
            var u = uname.Visible ? uname.Text.Trim().ToLowerInvariant() : null;
            if (invite)
            {
                if (c.Length == 0) { welcomeErr.Text = "No code typed."; return; }
                if (u != null && !Signin.ValidName(u)) { welcomeErr.Text = "Use 1-24 letters, digits, - or _ (start with a letter or digit), no spaces."; return; }
            }
            else
            {
                if (!string.IsNullOrEmpty(u) && !Signin.ValidName(u)) { welcomeErr.Text = "Use 1-24 letters, digits, - or _ (start with a letter or digit), no spaces."; return; }
            }
            busy = true; welcomeErr.Text = ""; redeem.Enabled = false; modeToggle.Enabled = false;
            Task.Run(() =>
            {
                try
                {
                    var r = invite ? signin.Redeem(c, u) : signin.Guest(u);
                    if (r.NeedName)
                    {
                        Ui(() => { unameLbl.Visible = uname.Visible = true; welcomeErr.Text = r.Error != null ? "Not accepted: " + r.Error + (invite ? " (your code is not used up)." : "") : ""; uname.Focus(); });
                        return;
                    }
                    if (!r.Ok) { Ui(() => welcomeErr.Text = "Not accepted: " + r.Error); return; }
                    Log.Info("Welcome, " + r.Name + ".");
                    Thread.Sleep(opt.Mock ? 0 : 6000);   // the relay re-reads its pass list every 5 s (seen 2026-11-19)
                    ShowWelcome(false);
                    busy = true; signinError = null; SignedIn();
                }
                catch (Exception ex) { Ui(() => welcomeErr.Text = ex.Message); }
                finally { busy = false; Ui(() => { redeem.Enabled = true; modeToggle.Enabled = true; }); if (signin.Pass != null) { SetChecks(); FillVersions(); } }
            });
        }

        // ---------------- PLAY ----------------
        void OnPlay()
        {
            if (busy) return;
            var client = (version.SelectedItem as VersionItem) != null ? ((VersionItem)version.SelectedItem).Client : null;
            var clientLabel = version.SelectedItem != null ? version.SelectedItem.ToString() : "";
            busy = true; play.Enabled = false;
            try { File.WriteAllText(pkg.P("user", "beta", "launcher_version.txt"), client ?? "normal"); } catch { }
            Task.Run(() =>
            {
                try { PlayFlow(client, clientLabel); }
                catch (Exception ex) { Log.Info("Could not start: " + ex.Message); }
                finally { busy = false; gameRunning = false; SetChecks(); Ui(() => { WindowState = FormWindowState.Normal; Activate(); play.Text = "PLAY"; version.Enabled = version.Items.Count > 1; }); }
            });
        }

        void PlayFlow(string client, string clientLabel)
        {
            if (last.UpdateRequired != null) { Log.Info("This package is not on the current release yet - start the launcher again to finish the update."); return; }
            if (Launch.EmulatorRunning(pkg.Folder)) { Log.Info("A Duskbloods emulator is already running. Close it first."); return; }
            var game = launch.GameFolder;
            var server = api.Door.Addr;
            var lan = opt.Mock ? "192.0.2.10" : Launch.LocalAddressTowards(server);
            string joinServer, envSource;
            var env = launch.GameEnv(game, server, signin.Pass, pkg.ReadLine1("user", "beta", "name.txt"), lan, client, clientLabel, out joinServer, out envSource);
            // setup only: never a lobby / party preset into the game; the player's Voice & Audio settings last
            env["DUSK_LOBBY"] = null; env["DUSK_PARTY"] = null;
            env["DUSK_GAME"] = Launch.GameMain(game);
            var voice = VoiceSettings.Load(pkg);
            var clientExe = client == null ? (Pkg.FindEmulator(pkg.Folder) ?? pkg.P(Pkg.EmulatorExe)) : (Pkg.FindEmulator(pkg.P(client)) ?? pkg.P(client, Pkg.EmulatorExe));
            var pluginDll = (client != null ? Pkg.FindPluginDll(pkg.P(client)) : null) ?? Pkg.FindPluginDll(pkg.Folder);
            if (pluginDll == null)
            {
                var errMsg = "Required online plugin (" + Pkg.PluginDll + ") is missing. Close the launcher and open it again to download it.";
                Log.Info("Not started: " + errMsg);
                if (!opt.DryRun && opt.ShotsDir == null)
                    Ui(() => MessageBox.Show(this, errMsg, "Duskbloods", MessageBoxButtons.OK, MessageBoxIcon.Error));
                return;
            }
            voice.AddEnv(env, VoiceSettings.ClientReadsVoiceIni(clientExe) == true);
            string share; env.TryGetValue("EDEN_NX2_DUSK_SHARE", out share);
            var badShare = string.IsNullOrEmpty(share) || System.Text.RegularExpressions.Regex.IsMatch(share, "^net://:|^net://$|^net:///");
            Log.Info("Version: " + clientLabel + (client == null ? "" : " (" + client + ")") + ". Settings from the " + envSource + ".");
            if (badShare) { Log.Info("Not started: the server link setting is empty (EDEN_NX2_DUSK_SHARE) - check user\\beta\\local.cmd."); return; }
            if (opt.DryRun)
            {
                // the PROTOTYPE: show what would start; nothing is changed, nothing is started
                var lines = new List<string> { "WOULD START (--simulate, nothing was started):", "  Duskbloods.exe --start-game --join <front door>" + (client == null ? "" : " --client " + client), "  version: " + clientLabel + ", settings from: " + envSource + ", join " + (joinServer == server ? "front door" : "SERVER from local.cmd") + ", voice: " + (voice.Saved ? voice.Summary() : "game defaults"), "  environment:" };
                foreach (var kv in env.OrderBy(k => k.Key))
                    lines.Add("    " + kv.Key + " = " + (kv.Value == null ? "(removed)" : kv.Key == "EDEN_NX2_DUSK_TOKEN" ? "<your pass>" : kv.Key == "EDEN_NX2_DUSK_SHARE" ? System.Text.RegularExpressions.Regex.Replace(kv.Value, "^net://[^:/]*", "net://" + (badShare ? "<EMPTY!>" : "<address>")) : kv.Key == "DUSK_ZT_IP" ? "<this PC>" : kv.Key == "DUSK_GAME" ? (Launch.IsGameFile(game) ? "<your game file>" + Path.GetExtension(game) : @"<your game folder>\base\exefs\main") : kv.Value));
                foreach (var l in lines) Log.Detail(l);
                Log.Info("Simulated start only (--simulate): see Details.");
                Ui(() => ShowDetails(true));
                return;
            }
            launch.PrepareFolders(game);
            launch.SwapPki();
            try
            {
                if (client != null && !ClientPrep.Prepare(pkg, client)) { Log.Info("Test client " + client + " could not be set up - starting the normal client instead."); client = null; }
                SaveName.Apply(pkg);
                Log.Info("Playing as " + last.Name + ". In the game: go online and search for a match.");
                gameRunning = true;
                // the window stays open behind the game (Voice & Audio changes count from the next start)
                Ui(() => { play.Text = "PLAYING"; version.Enabled = false; });
                using (var p = launch.Start(env, joinServer, client))
                using (var stop = new CancellationTokenSource())
                {
                    var poller = new LogPoller(pkg, api, signin.Pass, lan);
                    poller.ConfirmUpload = items => PreviewLogs(true, items);
                    poller.Sent += t => Log.Info(t);
                    var pt = Task.Run(() => poller.Run(stop.Token));
                    p.WaitForExit();
                    stop.Cancel();
                }
                if (client != null) ClientPrep.Cleanup(pkg, client);
                Log.Info("Game closed. Press PLAY to play again.");
                if (LogPoller.SessionUploadWanted(pkg))
                {
                    var up = new LogPoller(pkg, api, signin.Pass, lan);
                    up.ConfirmUpload = items => PreviewLogs(true, items);
                    Task.Run(() => { if (up.UploadSession()) Log.Info("This session's scrubbed log was sent (opt-in enabled; crash dumps excluded)."); });
                }
            }
            finally { launch.RestorePki(); }
        }

        void PickGame()
        {
            var m = new ContextMenuStrip();
            m.Items.Add("The game folder (THE DUSKBLOODS NETWORK TEST VER)...", null, (s, e) => PickGameFolder());
            m.Items.Add("A game file (.nup / .nsp / .xci)...", null, (s, e) => PickGameFile());
            // under the button that was pressed (the pointer may be elsewhere: keyboard, touch)
            var at = pickAt != null && !pickAt.IsDisposed ? pickAt.PointToScreen(new Point(0, pickAt.Height)) : Cursor.Position;
            m.Show(at);
        }

        void PickGameFile()
        {
            using (var d = new OpenFileDialog { Title = "Choose your Network Test game file", Filter = "Game file (*.nup;*.nsp;*.xci)|*.nup;*.nsp;*.xci", CheckFileExists = true })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                var f = d.FileName;
                if (!Launch.ValidGame(f)) { MessageBox.Show(this, "That is not a .nup, .nsp or .xci file.", "Duskbloods"); return; }
                if (Path.GetExtension(f).Equals(".nup", StringComparison.OrdinalIgnoreCase) && !Nup.IsNetworkTest(f))
                { MessageBox.Show(this, "That .nup is not The Duskbloods Network Test (its game code does not match).", "Duskbloods"); return; }
                launch.GameFolder = f; SetChecks();
            }
        }

        void PickGameFolder()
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

#if DEBUG || SELFTEST
        // ---------------- screenshots of the prototype (mock / selftest builds only) ----------------
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
        static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
        public void Shot(string file)
        {
            Refresh(); Application.DoEvents();
            using (var b = new Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
            {
                bool ok;
                using (var g = Graphics.FromImage(b)) { var hdc = g.GetHdc(); ok = PrintWindow(Handle, hdc, 2 /* PW_RENDERFULLCONTENT */); g.ReleaseHdc(hdc); }
                if (!ok) DrawToBitmap(b, new Rectangle(0, 0, Width, Height));
                b.Save(file, System.Drawing.Imaging.ImageFormat.Png);
            }
        }
        // the failure screens (mock server that refuses): what a player sees when sign-in or the download fails
        public void ShotFailures(string dir)
        {
            Directory.CreateDirectory(dir);
            Startup(); Application.DoEvents();
            var mock = (MockApi)api;
            var emu = pkg.P(Pkg.EmulatorExe); var plug = pkg.P(Pkg.PluginDll);
            Action again = () => { busy = true; checksSig = null; mock = null; Startup(); Application.DoEvents(); };
            File.Delete(emu); File.Delete(plug);
            MockApi.FailManifest = new ApiReply { Status = 409, Json = new Dictionary<string, object> { { "ok", false }, { "error", "version-exempt testing IP: keeping local files" } } };
            again(); Shot(Path.Combine(dir, "f1_download_refused.png"));
            MockApi.FailManifest = new ApiReply { Status = 0 };
            again(); Shot(Path.Combine(dir, "f2_no_answer.png"));
            MockApi.FailManifest = null; MockApi.FailCheckin = new ApiReply { Status = 0 };
            again(); Shot(Path.Combine(dir, "f3_not_connected.png"));
            MockApi.FailCheckin = null; File.WriteAllText(emu, "dummy"); File.WriteAllText(plug, "dummy");
            // the real Retry button, pressed
            var btn = checks.Controls.Cast<Control>().SelectMany(p => p.Controls.Cast<Control>()).First(c => c.Text == "Retry");
            InvokeOnClick(btn, EventArgs.Empty);
            bool started = busy;
            for (int i = 0; i < 100 && (busy || i < 5); i++) { System.Threading.Thread.Sleep(100); Application.DoEvents(); }
            File.WriteAllText(Path.Combine(dir, "retry.txt"), "started=" + started + " play=" + play.Enabled + " error=" + (signinError ?? "none"));
            Shot(Path.Combine(dir, "f4_after_retry.png"));
            MockApi.FailCheckin = new ApiReply { Status = 403, Json = new Dictionary<string, object> { { "ok", false } } };
            again(); Shot(Path.Combine(dir, "f5_signin_refused.png"));
            MockApi.FailCheckin = null;
        }
        public void ShotScenes(string dir)
        {
            Directory.CreateDirectory(dir);
            Startup(); Application.DoEvents();
            Shot(Path.Combine(dir, "1_start_screen.png"));
            new VoiceSettings { In = "Microphone (USB Headset)", Out = "Headphones (USB Headset)", Ptt = "B" }.Save(pkg); ShowVoice();
            if (version.Items.Count > 1) version.SelectedIndex = 1;
            Application.DoEvents(); System.Threading.Thread.Sleep(300); Application.DoEvents(); Shot(Path.Combine(dir, "2_voice_and_test_client.png"));
            using (var vf = new VoiceForm(pkg, "This version has voice chat.") { StartMeter = false })
            {
                vf.StartPosition = FormStartPosition.Manual; vf.Location = new Point(Left + 40, Top + 20); vf.Show(this); Application.DoEvents();
                using (var b = new Bitmap(vf.Width, vf.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                {
                    using (var g = Graphics.FromImage(b)) { var hdc = g.GetHdc(); PrintWindow(vf.Handle, hdc, 2); g.ReleaseHdc(hdc); }
                    b.Save(Path.Combine(dir, "2c_voice_settings.png"), System.Drawing.Imaging.ImageFormat.Png);
                }
                vf.Close();
            }
            // the window while the game runs (simulated): version locked
            gameRunning = true; play.Text = "PLAYING"; play.Enabled = false; version.Enabled = false; status.Text = "Playing as nightwalker. In the game: go online and search for a match.";
            Application.DoEvents(); Shot(Path.Combine(dir, "2b_while_playing.png"));
            gameRunning = false; play.Text = "PLAY"; version.Enabled = true; SetChecks();
            version.SelectedIndex = 0;
            OnPlayDrySync(); ShowDetails(true); Application.DoEvents(); Shot(Path.Combine(dir, "3_play_simulated_details.png"));
            ShowDetails(false);
            progress.Value = 0.42; status.Text = "Package: updating 3 file(s), 212.4 MB...  lichii.exe"; play.Enabled = false; Application.DoEvents();
            Shot(Path.Combine(dir, "4_updating.png"));
            progress.Value = -1; ShowWelcome(true); Application.DoEvents(); Shot(Path.Combine(dir, "5_first_start_code.png"));
            unameLbl.Visible = uname.Visible = true; code.Text = "DUSK-ABCD-EFGH-JKMN"; uname.Text = "nightwalker"; Application.DoEvents();
            Shot(Path.Combine(dir, "6_first_start_name.png"));
        }
        void OnPlayDrySync() { PlayFlow(null, version.SelectedItem.ToString()); Application.DoEvents(); }
#endif
    }
}
