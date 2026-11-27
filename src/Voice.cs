// Voice.cs - Voice & Audio settings (user\beta\voice.ini) and the window to change them.
// Passed to the game as the v430+ voice engine's variables (dusk_voice_engine.cpp EngineStart):
//   EDEN_NX2_DUSK_VOICE 1/0, _IN / _OUT (part of the Windows device name, case-sensitive; empty = Windows default),
//   _MIC_VOLUME 0..400 (%), _VOLUME 0..200 (%), _PTT (A-Z, 0-9, F1-F12, CAPSLOCK, TAB, LALT, MOUSE4, MOUSE5),
//   _MODE ptt|vad, _SYSPROC 1/0, _PAN 1/0/-1, _MICTEST 1/0. Clients without voice ignore them.
// Only written into the game's environment once the player saved the page (no voice.ini = the release's own defaults,
// e.g. a test client's client_env.cmd).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace DuskLauncher
{
    public sealed class VoiceSettings
    {
        public bool On = true, SysProc = true, MicTest;
        public string In = "", Out = "", Ptt = "B", Mode = "ptt";
        public int MicVolume = 100, Volume = 100, Pan = 1;
        public bool Saved;   // voice.ini exists

        public static readonly string[] Keys;
        static VoiceSettings()
        {
            var k = new List<string>();
            for (char c = 'A'; c <= 'Z'; c++) k.Add(c.ToString());
            for (char c = '0'; c <= '9'; c++) k.Add(c.ToString());
            for (int f = 1; f <= 12; f++) k.Add("F" + f);
            k.AddRange(new[] { "CAPSLOCK", "TAB", "LALT", "MOUSE4", "MOUSE5" });
            Keys = k.ToArray();
        }
        public static string NormKey(string k)
        {
            k = (k ?? "").Trim().ToUpperInvariant();
            return Keys.Contains(k) ? k : "B";
        }

        static string File(Pkg pkg) { return pkg.P("user", "beta", "voice.ini"); }

        public static VoiceSettings Load(Pkg pkg)
        {
            var v = new VoiceSettings();
            var f = File(pkg);
            if (!System.IO.File.Exists(f)) return v;
            v.Saved = true;
            foreach (var line in System.IO.File.ReadAllLines(f, Encoding.UTF8))
            {
                int eq = line.IndexOf('='); if (eq <= 0 || line.TrimStart().StartsWith("#")) continue;
                var k = line.Substring(0, eq).Trim().ToLowerInvariant(); var val = line.Substring(eq + 1).Trim();
                int n; int.TryParse(val, out n);
                switch (k)
                {
                    case "voice": v.On = val != "0"; break;
                    case "in": v.In = val; break;
                    case "out": v.Out = val; break;
                    case "mic_volume": v.MicVolume = Clamp(n, 0, 400, 100, val); break;
                    case "volume": v.Volume = Clamp(n, 0, 200, 100, val); break;
                    case "ptt": v.Ptt = NormKey(val); break;
                    case "mode": v.Mode = val == "vad" ? "vad" : "ptt"; break;
                    case "sysproc": v.SysProc = val != "0"; break;
                    case "pan": v.Pan = Clamp(n, -1, 1, 1, val); break;
                    case "mictest": v.MicTest = val == "1"; break;
                }
            }
            return v;
        }
        static int Clamp(int n, int lo, int hi, int def, string raw) { return raw.Length == 0 ? def : Math.Max(lo, Math.Min(hi, n)); }

        public void Save(Pkg pkg)
        {
            Directory.CreateDirectory(pkg.UserBeta);
            var lines = new[]
            {
                "# Voice & Audio settings of the Duskbloods launcher (passed to the game when it starts)",
                "voice=" + (On ? "1" : "0"), "in=" + In, "out=" + Out, "mic_volume=" + MicVolume, "volume=" + Volume,
                "ptt=" + NormKey(Ptt), "mode=" + Mode, "sysproc=" + (SysProc ? "1" : "0"), "pan=" + Pan, "mictest=" + (MicTest ? "1" : "0"),
            };
            System.IO.File.WriteAllLines(File(pkg), lines, new UTF8Encoding(false));
            Saved = true;
        }

        public void AddEnv(Dictionary<string, string> env)
        {
            if (!Saved) return;
            env["EDEN_NX2_DUSK_VOICE"] = On ? "1" : "0";
            env["EDEN_NX2_DUSK_VOICE_IN"] = string.IsNullOrEmpty(In) ? null : In;
            env["EDEN_NX2_DUSK_VOICE_OUT"] = string.IsNullOrEmpty(Out) ? null : Out;
            env["EDEN_NX2_DUSK_VOICE_MIC_VOLUME"] = MicVolume.ToString();
            env["EDEN_NX2_DUSK_VOICE_VOLUME"] = Volume.ToString();
            env["EDEN_NX2_DUSK_VOICE_PTT"] = NormKey(Ptt);
            env["EDEN_NX2_DUSK_VOICE_MODE"] = Mode;
            env["EDEN_NX2_DUSK_VOICE_SYSPROC"] = SysProc ? "1" : "0";
            env["EDEN_NX2_DUSK_VOICE_PAN"] = Pan.ToString();
            env["EDEN_NX2_DUSK_VOICE_MICTEST"] = MicTest ? "1" : "0";
        }

        public string Summary()
        {
            if (!On) return "Voice chat: off";
            return "Voice chat: on, " + (Mode == "vad" ? "voice activation" : "push-to-talk " + NormKey(Ptt)) +
                   "  |  Mic: " + (In == "" ? "Windows default" : In) + "  |  Out: " + (Out == "" ? "Windows default" : Out);
        }

        // does this emulator build know voice? (it carries the variable name) - cached per file + time
        static readonly Dictionary<string, bool> supportCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        public static bool? ClientHasVoice(string exe)
        {
            try
            {
                var fi = new FileInfo(exe); if (!fi.Exists) return null;
                var key = exe + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
                bool r;
                lock (supportCache) if (supportCache.TryGetValue(key, out r)) return r;
                var needle = Encoding.ASCII.GetBytes("EDEN_NX2_DUSK_VOICE");
                r = Contains(exe, needle);
                lock (supportCache) supportCache[key] = r;
                return r;
            }
            catch { return null; }
        }
        static bool Contains(string file, byte[] needle)
        {
            var buf = new byte[1 << 20]; int keep = needle.Length - 1, have = 0;
            using (var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                int n;
                while ((n = f.Read(buf, have, buf.Length - have)) > 0)
                {
                    int len = have + n;
                    for (int i = 0; i + needle.Length <= len; i++)
                    {
                        if (buf[i] != needle[0]) continue;
                        int j = 1; while (j < needle.Length && buf[i + j] == needle[j]) j++;
                        if (j == needle.Length) return true;
                    }
                    have = Math.Min(keep, len);
                    Buffer.BlockCopy(buf, len - have, buf, 0, have);
                }
            }
            return false;
        }
    }

    // live level bar
    public sealed class LevelMeter : Control
    {
        float v; public float Value { get { return v; } set { v = value; Invalidate(); } }
        public LevelMeter() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); Height = 14; }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(Theme.PanelHi);
            int w = (int)(Width * Math.Min(1f, (float)Math.Sqrt(Math.Max(0, v))));   // sqrt: speech is visible, not a sliver
            if (w > 0) using (var b = new LinearGradientBrush(new Rectangle(0, 0, Width, Height), Theme.Good, Theme.Bad, 0f)) g.FillRectangle(b, 0, 0, w, Height);
            using (var p = new Pen(Theme.Line)) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
        }
    }

    public sealed class VoiceForm : Form
    {
        readonly Pkg pkg; readonly VoiceSettings s;
        readonly CheckBox on = Box("Voice chat on (when the game version has it)");
        readonly ComboBox mic = new ComboBox(), outDev = new ComboBox(), ptt = new ComboBox(), pan = new ComboBox();
        readonly TrackBar micVol = Slider(0, 400), vol = Slider(0, 200);
        readonly Label micVolTxt = Txt(""), volTxt = Txt(""), micState = Txt(""), keyHint = Txt("");
        readonly RadioButton modePtt = Radio("Push-to-talk"), modeVad = Radio("Voice activation (talks when you speak)");
        readonly CheckBox sysproc = Box("Windows microphone processing (echo / noise reduction, if your mic offers it)");
        readonly CheckBox ingameTest = Box("In-game mic test: hear yourself in the game, nothing is sent");
        readonly LevelMeter meter = new LevelMeter();
        readonly DuskButton test = Theme.SmallButton("Test mic"), pick = Theme.SmallButton("Press a key"), save = new DuskButton { Kind = DuskButton.Style.Play, Text = "SAVE", Font = Theme.Heading }, cancel = Theme.SmallButton("Cancel");
        readonly Timer tick = new Timer { Interval = 50 };
        Audio.MicTest live; bool picking;

        static CheckBox Box(string t) { return new CheckBox { Text = t, ForeColor = Theme.Text, AutoSize = true, Font = Theme.Body, BackColor = Color.Transparent }; }
        static RadioButton Radio(string t) { return new RadioButton { Text = t, ForeColor = Theme.Text, AutoSize = true, Font = Theme.Body, BackColor = Color.Transparent }; }
        static Label Txt(string t) { return new Label { Text = t, ForeColor = Theme.Muted, Font = Theme.Small, AutoSize = true, BackColor = Color.Transparent }; }
        static TrackBar Slider(int lo, int hi) { return new TrackBar { Minimum = lo, Maximum = hi, TickFrequency = (hi - lo) / 8, SmallChange = 5, LargeChange = 25, BackColor = Theme.Bg, Width = 330, AutoSize = false, Height = 30 }; }

        public VoiceForm(Pkg p, string versionNote)
        {
            pkg = p; s = VoiceSettings.Load(p);
            Text = "Voice & Audio"; BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Body;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(640, 650); FormBorderStyle = FormBorderStyle.Sizable; MaximizeBox = true; MinimizeBox = false; StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false;
            AutoScroll = true;   // small screens / big scaling: scroll instead of cutting the page off
            HandleCreated += (o, e) => Theme.DarkTitleBar(this);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            int x = 24, y = 18;
            Action<Control, int> at = (c, h) => { c.Location = new Point(x, y); Controls.Add(c); y += h; };
            at(new Label { UseMnemonic = false, Text = "VOICE & AUDIO", Font = Theme.Heading, ForeColor = Theme.GoldDim, AutoSize = true }, 28);
            at(Txt(versionNote), 24);
            at(on, 32);

            at(new Label { Text = "Microphone", ForeColor = Theme.Gold, Font = Theme.BodyBold, AutoSize = true }, 24);
            Theme.DarkCombo(mic); mic.Width = 592; at(mic, 34);
            meter.Width = 470; meter.Location = new Point(x, y + 7); Controls.Add(meter);
            test.SetBounds(x + 482, y, 110, 28); Controls.Add(test); y += 34;
            at(micState, 22);
            at(Txt("Mic volume"), 18); micVol.Location = new Point(x - 4, y); Controls.Add(micVol); micVolTxt.Location = new Point(x + 336, y + 6); Controls.Add(micVolTxt); y += 38;

            at(new Label { Text = "Headphones / speakers", ForeColor = Theme.Gold, Font = Theme.BodyBold, AutoSize = true }, 24);
            Theme.DarkCombo(outDev); outDev.Width = 592; at(outDev, 34);
            at(Txt("Voice volume (other players)"), 18); vol.Location = new Point(x - 4, y); Controls.Add(vol); volTxt.Location = new Point(x + 336, y + 6); Controls.Add(volTxt); y += 40;

            at(new Label { Text = "Talking", ForeColor = Theme.Gold, Font = Theme.BodyBold, AutoSize = true }, 24);
            modePtt.Location = new Point(x, y); Controls.Add(modePtt);
            Theme.DarkCombo(ptt); ptt.Items.AddRange(VoiceSettings.Keys); ptt.SetBounds(x + 140, y - 2, 110, 26); Controls.Add(ptt);
            pick.SetBounds(x + 258, y - 3, 110, 28); Controls.Add(pick);
            keyHint.Location = new Point(x + 376, y + 3); Controls.Add(keyHint); y += 30;
            at(modeVad, 32);

            at(sysproc, 26);
            var panLbl = Txt("Voices come from where the player is:"); panLbl.Location = new Point(x, y + 4); Controls.Add(panLbl);
            Theme.DarkCombo(pan); pan.Items.AddRange(new object[] { "Left / right by position", "Off (both ears)", "Left / right swapped" }); pan.SetBounds(x + 230, y, 220, 26); Controls.Add(pan); y += 32;
            at(ingameTest, 30);

            save.SetBounds(640 - 24 - 130, 650 - 56, 130, 40); cancel.SetBounds(640 - 24 - 130 - 120, 650 - 50, 110, 28);
            Controls.Add(save); Controls.Add(cancel);
            AcceptButton = null;

            // values
            on.Checked = s.On;
            FillDevices(mic, Audio.Devices(1), s.In); FillDevices(outDev, Audio.Devices(0), s.Out);
            micVol.Value = s.MicVolume; vol.Value = s.Volume;
            ptt.SelectedItem = VoiceSettings.NormKey(s.Ptt);
            modePtt.Checked = s.Mode != "vad"; modeVad.Checked = s.Mode == "vad";
            sysproc.Checked = s.SysProc; ingameTest.Checked = s.MicTest;
            pan.SelectedIndex = s.Pan == 0 ? 1 : s.Pan < 0 ? 2 : 0;
            Labels();

            micVol.ValueChanged += (o, e) => { Labels(); if (live != null) live.MicGain = micVol.Value / 100f; };
            vol.ValueChanged += (o, e) => { Labels(); if (live != null) live.OutGain = vol.Value / 100f; };
            mic.SelectedIndexChanged += (o, e) => RestartMeter();
            outDev.SelectedIndexChanged += (o, e) => RestartMeter();
            modePtt.CheckedChanged += (o, e) => Labels();
            test.Click += (o, e) => { if (live == null) RestartMeter(); live.Loopback = !live.Loopback; Labels(); };
            pick.Click += (o, e) => { picking = true; keyHint.Text = "press the key now..."; keyHint.ForeColor = Theme.Gold; Focus(); };
            KeyPreview = true;
            KeyDown += (o, e) => { if (!picking) return; e.Handled = e.SuppressKeyPress = true; var k = KeyName(e); picking = false; if (k != null) ptt.SelectedItem = k; Labels(); };
            MouseDown += (o, e) => { if (!picking) return; if (e.Button == MouseButtons.XButton1) ptt.SelectedItem = "MOUSE4"; else if (e.Button == MouseButtons.XButton2) ptt.SelectedItem = "MOUSE5"; picking = false; Labels(); };
            save.Click += (o, e) => { Store(); s.Save(pkg); DialogResult = DialogResult.OK; Close(); };
            cancel.Click += (o, e) => { DialogResult = DialogResult.Cancel; Close(); };
            tick.Tick += (o, e) =>
            {
                if (live == null) return;
                meter.Value = live.Level;
                if (live.Error != null) { micState.Text = "Microphone: " + live.Error; micState.ForeColor = Theme.Bad; }
            };
            Shown += (o, e) => { RestartMeter(); tick.Start(); };
            Dpi.Fit(this, new Size(520, 360));
            save.Anchor = cancel.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            FormClosed += (o, e) => { tick.Stop(); if (live != null) live.Dispose(); live = null; };
        }

        public bool StartMeter = true;   // screenshots: no microphone

        static void FillDevices(ComboBox c, List<Audio.Device> devs, string chosen)
        {
            c.Items.Clear();
            c.Items.Add(new Audio.Device { Name = "" });   // shown as "Windows default"
            foreach (var d in devs) c.Items.Add(d);
            int idx = 0;
            if (!string.IsNullOrEmpty(chosen))
            {
                idx = -1;
                for (int i = 1; i < c.Items.Count; i++) if (((Audio.Device)c.Items[i]).Name == chosen) idx = i;
                if (idx < 0) { c.Items.Add(new Audio.Device { Name = chosen + "  (not connected now)" }); idx = c.Items.Count - 1; }
            }
            c.SelectedIndex = idx;
            c.Format += (o, e) => { var d = e.ListItem as Audio.Device; if (d != null && d.Name == "") e.Value = "Windows default"; };
        }
        static string Chosen(ComboBox c)
        {
            var d = c.SelectedItem as Audio.Device; if (d == null) return "";
            var n = d.Name; int k = n.IndexOf("  (not connected now)", StringComparison.Ordinal);
            return k >= 0 ? n.Substring(0, k) : n;
        }

        static string KeyName(KeyEventArgs e)
        {
            var k = e.KeyCode;
            if (k >= System.Windows.Forms.Keys.A && k <= System.Windows.Forms.Keys.Z) return ((char)('A' + (k - System.Windows.Forms.Keys.A))).ToString();
            if (k >= System.Windows.Forms.Keys.D0 && k <= System.Windows.Forms.Keys.D9) return ((char)('0' + (k - System.Windows.Forms.Keys.D0))).ToString();
            if (k >= System.Windows.Forms.Keys.F1 && k <= System.Windows.Forms.Keys.F12) return "F" + (1 + (k - System.Windows.Forms.Keys.F1));
            if (k == System.Windows.Forms.Keys.CapsLock) return "CAPSLOCK";
            if (k == System.Windows.Forms.Keys.Tab) return "TAB";
            if (k == System.Windows.Forms.Keys.Menu || k == System.Windows.Forms.Keys.LMenu || e.Alt) return "LALT";
            return null;
        }

        void RestartMeter()
        {
            if (!StartMeter) return;
            bool loop = live != null && live.Loopback;
            if (live != null) live.Dispose();
            live = new Audio.MicTest(Chosen(mic), Chosen(outDev)) { MicGain = micVol.Value / 100f, OutGain = vol.Value / 100f, Loopback = loop };
            micState.ForeColor = Theme.Muted;
            Labels();
        }

        void Labels()
        {
            micVolTxt.Text = micVol.Value + " %"; volTxt.Text = vol.Value + " %";
            bool hearing = live != null && live.Loopback;
            test.Text = hearing ? "Stop test" : "Test mic";
            if (live == null || live.Error == null)
                micState.Text = hearing ? "You hear your microphone on the chosen headphones / speakers (use headphones to avoid echo)."
                                        : "The bar shows your microphone level. \"Test mic\" plays it back to you.";
            if (!picking) { keyHint.Text = modePtt.Checked ? "hold it while you talk" : "(not used with voice activation)"; keyHint.ForeColor = Theme.Muted; }
            ptt.Enabled = pick.Enabled = modePtt.Checked;
        }

        void Store()
        {
            s.On = on.Checked; s.In = Chosen(mic); s.Out = Chosen(outDev);
            s.MicVolume = micVol.Value; s.Volume = vol.Value;
            s.Ptt = VoiceSettings.NormKey(ptt.SelectedItem as string); s.Mode = modeVad.Checked ? "vad" : "ptt";
            s.SysProc = sysproc.Checked; s.MicTest = ingameTest.Checked;
            s.Pan = pan.SelectedIndex == 1 ? 0 : pan.SelectedIndex == 2 ? -1 : 1;
        }
    }
}
