// Voice.cs - Voice & Audio settings (user\beta\voice.ini) and the window to change them.
// voice.ini is SHARED with the game (voice session 2026-11-27): the v430 voice-settings build re-reads it every 2 s and
// applies changes at once (mic / output / system_processing reopen the audio), and rewrites it after an in-game chat
// command (/vol, /mic, /ptt, /voice ...). So the window writes it on every change, atomically (voice.ini.tmp -> rename),
// and reads it fresh whenever it opens. Format (the game's; unknown keys ignored):
//   [voice]  enabled=1|0  mode=ptt|toggle|vad (the game also reads hold = ptt)  ptt_key=B  volume=0..200  mic_volume=0..400  input=<part of the mic's name>
//            output=<part of the output's name>  system_processing=1|0  pan=1|0|-1  mic_test=1|0
// The launcher's 0.1.2-0.2.1 keys (voice, in, out, ptt, sysproc, mictest) are still read.
// At start the same values also go out as the EDEN_NX2_DUSK_VOICE_* variables for clients that do not read voice.ini
// yet; a client that reads it lets voice.ini win. EDEN_NX2_DUSK_VOICE (the engine itself) stays on for such clients
// even with enabled=0, so voice can be switched on again in the game.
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
        // keys the game uses by default (voice session): a push-to-talk key there also does something in the game
        public static readonly string[] GameKeys = { "C", "X", "V", "Z", "F", "G", "Q", "E", "R", "T", "M", "N", "W", "S", "A", "D", "I", "K", "J", "L", "7", "8" };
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
        public static bool IsGameKey(string k) { return GameKeys.Contains(NormKey(k)); }

        public static string FilePath(Pkg pkg) { return pkg.P("user", "beta", "voice.ini"); }

        public static VoiceSettings Load(Pkg pkg)
        {
            var v = new VoiceSettings();
            var f = FilePath(pkg);
            string[] lines;
            try { if (!File.Exists(f)) return v; lines = ReadShared(f); } catch { return v; }
            v.Saved = true;
            foreach (var line in lines)
            {
                var t = line.Trim();
                if (t.Length == 0 || t.StartsWith("#") || t.StartsWith(";") || t.StartsWith("[")) continue;
                int eq = t.IndexOf('='); if (eq <= 0) continue;
                var k = t.Substring(0, eq).Trim().ToLowerInvariant(); var val = t.Substring(eq + 1).Trim();
                int c = val.IndexOf(" ("); if (c >= 0 && k != "input" && k != "output" && k != "in" && k != "out") val = val.Substring(0, c).Trim();
                int n; bool num = int.TryParse(val, out n);
                switch (k)
                {
                    case "enabled": case "voice": if (val == "0" || val == "1") v.On = val == "1"; break;
                    case "input": case "in": v.In = val; break;
                    case "output": case "out": v.Out = val; break;
                    case "mic_volume": if (num) v.MicVolume = Math.Max(0, Math.Min(400, n)); break;
                    case "volume": if (num) v.Volume = Math.Max(0, Math.Min(200, n)); break;
                    case "ptt_key": case "ptt": if (Keys.Contains(val.ToUpperInvariant())) v.Ptt = val.ToUpperInvariant(); break;
                    // kept exactly as written, also a value this launcher does not know (the game may know it) -
                    // a launcher must never turn a game-written mode back into ptt
                    case "mode": if (val != "") v.Mode = val; break;
                    case "system_processing": case "sysproc": if (val == "0" || val == "1") v.SysProc = val == "1"; break;
                    case "pan": if (num && n >= -1 && n <= 1) v.Pan = n; break;
                    case "mic_test": case "mictest": if (val == "0" || val == "1") v.MicTest = val == "1"; break;
                }
            }
            return v;
        }
        // the whole file, opened with ReadWrite | Delete sharing and closed at once: the game's .tmp + rename save never
        // fails because the launcher is reading (voice session 2026-11-27)
        public static string ReadAllShared(string f)
        {
            using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var r = new StreamReader(fs, Encoding.UTF8)) return r.ReadToEnd();
        }

        // the game may be writing it: read with full sharing
        static string[] ReadShared(string f)
        {
            using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var r = new StreamReader(fs, Encoding.UTF8))
                return r.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
        }

        public string Text()
        {
            return "[voice]\r\n" +
                   "enabled=" + (On ? "1" : "0") + "\r\n" +
                   "mode=" + Mode + "\r\n" +
                   "ptt_key=" + NormKey(Ptt) + "\r\n" +
                   "volume=" + Volume + "\r\n" +
                   "mic_volume=" + MicVolume + "\r\n" +
                   "input=" + In + "\r\n" +
                   "output=" + Out + "\r\n" +
                   "system_processing=" + (SysProc ? "1" : "0") + "\r\n" +
                   "pan=" + Pan + "\r\n" +
                   "mic_test=" + (MicTest ? "1" : "0") + "\r\n";
        }

        // atomic: voice.ini.tmp, then rename over voice.ini (the game never reads half a file)
        public void Save(Pkg pkg)
        {
            Directory.CreateDirectory(pkg.UserBeta);
            var f = FilePath(pkg); var tmp = f + ".tmp";
            File.WriteAllText(tmp, Text(), new UTF8Encoding(false));
            for (int i = 0; ; i++)
            {
                try
                {
                    if (File.Exists(f)) File.Replace(tmp, f, null); else File.Move(tmp, f);
                    break;
                }
                catch (IOException) { if (i >= 5) throw; System.Threading.Thread.Sleep(40); }   // the game reading it right now
            }
            Saved = true;
        }

        // clientReadsIni: the client re-reads voice.ini itself (then voice.ini decides on / off live)
        public void AddEnv(Dictionary<string, string> env, bool clientReadsIni)
        {
            if (!Saved) return;
            if (On) env["EDEN_NX2_DUSK_VOICE"] = "1";
            else if (!clientReadsIni) env["EDEN_NX2_DUSK_VOICE"] = "0";   // older clients: the only way to switch voice off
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

        // ptt | toggle | vad, or null for a mode this launcher does not know (it is left as it is)
        public static string ModeKind(string m)
        {
            var l = (m ?? "").Trim().ToLowerInvariant();
            return l == "ptt" || l == "hold" ? "ptt" : l == "toggle" ? "toggle" : l == "vad" ? "vad" : null;
        }

        public string Summary()
        {
            if (!On) return "Voice chat: off";
            return "Voice chat: on, " + (ModeKind(Mode) == "vad" ? "voice activation" : ModeKind(Mode) == "toggle" ? "push-to-talk toggle " + NormKey(Ptt) : ModeKind(Mode) == null ? "talk mode " + Mode + " (set in the game), key " + NormKey(Ptt) : "push-to-talk " + NormKey(Ptt)) +
                   "  |  Mic: " + (In == "" ? "Windows default" : In) + "  |  Out: " + (Out == "" ? "Windows default" : Out);
        }

        // does this emulator build know voice / read voice.ini? (the names are in the exe) - cached per file + time
        static readonly Dictionary<string, bool> supportCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        public static bool? ClientHasVoice(string exe) { return ExeHas(exe, "EDEN_NX2_DUSK_VOICE"); }
        public static bool? ClientReadsVoiceIni(string exe) { return ExeHas(exe, "voice.ini"); }
        static bool? ExeHas(string exe, string text)
        {
            try
            {
                var fi = new FileInfo(exe); if (!fi.Exists) return null;
                var key = text + "|" + exe + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
                bool r;
                lock (supportCache) if (supportCache.TryGetValue(key, out r)) return r;
                r = Contains(exe, Encoding.ASCII.GetBytes(text)) || Contains(exe, Encoding.Unicode.GetBytes(text));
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
        readonly RadioButton modePtt = Radio("Push-to-talk"), modeToggle = Radio("Push-to-talk toggle: press the key once = mic on, again = off"),
                             modeVad = Radio("Voice activation (talks when you speak)");
        string pickedMode;   // set only when the player clicks a talk mode; otherwise the file's mode is kept as it is
        readonly CheckBox sysproc = Box("Windows microphone processing (echo / noise reduction, if your mic offers it)");
        readonly CheckBox ingameTest = Box("In-game mic test: hear yourself in the game, nothing is sent");
        readonly LevelMeter meter = new LevelMeter();
        readonly DuskButton test = Theme.SmallButton("Test mic"), pick = Theme.SmallButton("Press a key"), save = new DuskButton { Kind = DuskButton.Style.Play, Text = "DONE", Font = Theme.Heading }, cancel = Theme.SmallButton("Undo changes");
        readonly Timer tick = new Timer { Interval = 50 };
        Audio.MicTest live; bool picking;
        // live file sharing with the game (voice.ini): what the file held when the window opened (Cancel puts it back),
        // what we wrote last (to see the game's own rewrites), and a write throttle while a slider moves
        readonly bool originalExisted; readonly string originalText;
        string lastText; bool dirty, loading = true; DateTime lastWrite = DateTime.MinValue, lastPoll = DateTime.UtcNow;

        static CheckBox Box(string t) { return new CheckBox { Text = t, ForeColor = Theme.Text, AutoSize = true, Font = Theme.Body, BackColor = Color.Transparent }; }
        static RadioButton Radio(string t) { return new RadioButton { Text = t, ForeColor = Theme.Text, AutoSize = true, Font = Theme.Body, BackColor = Color.Transparent }; }
        static Label Txt(string t) { return new Label { Text = t, ForeColor = Theme.Muted, Font = Theme.Small, AutoSize = true, BackColor = Color.Transparent }; }
        static TrackBar Slider(int lo, int hi) { return new TrackBar { Minimum = lo, Maximum = hi, TickFrequency = (hi - lo) / 8, SmallChange = 5, LargeChange = 25, BackColor = Theme.Bg, Width = 330, AutoSize = false, Height = 30 }; }

        public VoiceForm(Pkg p, string versionNote)
        {
            pkg = p; s = VoiceSettings.Load(p);
            var vf = VoiceSettings.FilePath(p);
            originalExisted = File.Exists(vf);
            try { originalText = originalExisted ? VoiceSettings.ReadAllShared(vf) : null; } catch { originalText = null; }
            lastText = s.Saved ? s.Text() : null;
            Text = "Voice & Audio"; BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Body;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(640, 650); FormBorderStyle = FormBorderStyle.Sizable; MaximizeBox = true; MinimizeBox = false; StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false;
            AutoScroll = true;   // small screens / big scaling: scroll instead of cutting the page off
            HandleCreated += (o, e) => Theme.DarkTitleBar(this);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            int x = 24, y = 18;
            Action<Control, int> at = (c, h) => { c.Location = new Point(x, y); Controls.Add(c); y += h; };
            at(new Label { UseMnemonic = false, Text = "VOICE & AUDIO", Font = Theme.Heading, ForeColor = Theme.GoldDim, AutoSize = true }, 28);
            at(Txt(versionNote), 20);
            at(Txt("Changes are saved at once; a running game with live voice settings applies them within 2 seconds."), 24);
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
            at(modeToggle, 28);
            at(modeVad, 30);

            at(sysproc, 26);
            var panLbl = Txt("Voices come from where the player is:"); panLbl.Location = new Point(x, y + 4); Controls.Add(panLbl);
            Theme.DarkCombo(pan); pan.Items.AddRange(new object[] { "Left / right by position", "Off (both ears)", "Left / right swapped" }); pan.SetBounds(x + 230, y, 220, 26); Controls.Add(pan); y += 32;
            at(ingameTest, 30);

            save.SetBounds(640 - 24 - 130, 650 - 56, 130, 40); cancel.SetBounds(640 - 24 - 130 - 120, 650 - 50, 110, 28);
            Controls.Add(save); Controls.Add(cancel);
            AcceptButton = null;

            // values
            devIn = Audio.Devices(1); devOut = Audio.Devices(0);
            ShowValues(s);
            loading = false;
            Labels();

            EventHandler changed = (o, e) => { if (!loading) dirty = true; };
            foreach (var c in new Control[] { on, modePtt, modeToggle, modeVad, sysproc, ingameTest }) ((ButtonBase)c).Click += changed;
            modePtt.Click += (o, e) => { pickedMode = "ptt"; Labels(); };
            modeToggle.Click += (o, e) => { pickedMode = "toggle"; Labels(); };
            modeVad.Click += (o, e) => { pickedMode = "vad"; Labels(); };
            on.CheckedChanged += changed; sysproc.CheckedChanged += changed; ingameTest.CheckedChanged += changed; modePtt.CheckedChanged += changed;
            foreach (var c in new[] { mic, outDev, ptt, pan }) c.SelectedIndexChanged += changed;
            micVol.ValueChanged += changed; vol.ValueChanged += changed;
            micVol.ValueChanged += (o, e) => { Labels(); if (live != null) live.MicGain = micVol.Value / 100f; };
            vol.ValueChanged += (o, e) => { Labels(); if (live != null) live.OutGain = vol.Value / 100f; };
            mic.SelectedIndexChanged += (o, e) => { if (live != null) RestartMeter(); };
            outDev.SelectedIndexChanged += (o, e) => { if (live != null) RestartMeter(); };
            modePtt.CheckedChanged += (o, e) => Labels();
            test.Click += (o, e) => { if (live == null) StartMicTest(); else StopMicTest(); };
            pick.Click += (o, e) => { picking = true; keyHint.Text = "press the key now..."; keyHint.ForeColor = Theme.Gold; Focus(); };
            KeyPreview = true;
            KeyDown += (o, e) => { if (!picking) return; e.Handled = e.SuppressKeyPress = true; var k = KeyName(e); picking = false; if (k != null) ptt.SelectedItem = k; Labels(); };
            MouseDown += (o, e) => { if (!picking) return; if (e.Button == MouseButtons.XButton1) ptt.SelectedItem = "MOUSE4"; else if (e.Button == MouseButtons.XButton2) ptt.SelectedItem = "MOUSE5"; picking = false; Labels(); };
            save.Click += (o, e) => { Flush(true); DialogResult = DialogResult.OK; Close(); };
            cancel.Click += (o, e) => { Restore(); DialogResult = DialogResult.Cancel; Close(); };
            tick.Tick += (o, e) =>
            {
                Flush(false);
                Poll();
                if (live == null) return;
                meter.Value = live.Level;
                if (live.Error != null) { micState.Text = "Microphone: " + live.Error; micState.ForeColor = Theme.Bad; }
            };
            Shown += (o, e) => { tick.Start(); };   // never open microphone automatically; only when "Test mic" is clicked
            Dpi.Fit(this, new Size(520, 360));
            save.Anchor = cancel.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            FormClosing += (o, e) => { StopMicTest(); if (DialogResult != DialogResult.Cancel) Flush(true); };   // the title-bar X keeps the changes
            FormClosed += (o, e) => { tick.Stop(); StopMicTest(); };
        }

        public bool StartMeter = false;   // mic capture is opt-in via "Test mic" button
        public bool IsMicTesting { get { return live != null; } }
        List<Audio.Device> devIn, devOut;

        void ShowValues(VoiceSettings v)
        {
            bool was = loading; loading = true;
            on.Checked = v.On;
            FillDevices(mic, devIn, v.In); FillDevices(outDev, devOut, v.Out);
            micVol.Value = v.MicVolume; vol.Value = v.Volume;
            ptt.SelectedItem = VoiceSettings.NormKey(v.Ptt);
            var kind = VoiceSettings.ModeKind(v.Mode);
            modePtt.Checked = kind == "ptt"; modeToggle.Checked = kind == "toggle"; modeVad.Checked = kind == "vad";   // unknown: none
            pickedMode = null;
            sysproc.Checked = v.SysProc; ingameTest.Checked = v.MicTest;
            pan.SelectedIndex = v.Pan == 0 ? 1 : v.Pan < 0 ? 2 : 0;
            loading = was;
        }

        // write voice.ini when something changed (at most every 150 ms while a slider moves; at once with force)
        void Flush(bool force)
        {
            if (!dirty || (!force && (DateTime.UtcNow - lastWrite).TotalMilliseconds < 150)) return;
            dirty = false;
            Store();
            var text = s.Text();
            if (text == lastText) return;
            try { s.Save(pkg); lastText = text; lastWrite = DateTime.UtcNow; }
            catch (Exception ex) { dirty = true; micState.Text = "Could not save the voice settings (" + ex.Message + ") - trying again."; micState.ForeColor = Theme.Bad; }
        }

        // the game rewrites voice.ini after an in-game chat command (/vol, /mic, /ptt, /voice ...): show its values
        void Poll()
        {
            if (dirty || (DateTime.UtcNow - lastPoll).TotalSeconds < 2) return;
            lastPoll = DateTime.UtcNow;
            var now = VoiceSettings.Load(pkg);
            if (!now.Saved) return;
            var text = now.Text();
            if (text == lastText) return;
            lastText = text;
            CopyInto(now, s);
            ShowValues(s); Labels();
        }
        static void CopyInto(VoiceSettings a, VoiceSettings b)
        {
            b.On = a.On; b.In = a.In; b.Out = a.Out; b.MicVolume = a.MicVolume; b.Volume = a.Volume; b.Ptt = a.Ptt;
            b.Mode = a.Mode; b.SysProc = a.SysProc; b.Pan = a.Pan; b.MicTest = a.MicTest; b.Saved = true;
        }

        // self-test (DuskSelftest): a slider change is written; the game's rewrite is picked up; Undo restores the file
        internal string SelfCheck()
        {
            var f = VoiceSettings.FilePath(pkg);
            vol.Value = 137; Flush(true);
            if (VoiceSettings.Load(pkg).Volume != 137) return "slider change not written";
            var game = VoiceSettings.Load(pkg); game.Volume = 55; game.Ptt = "F6"; game.Save(pkg);   // as after /vol 55 /ptt F6
            lastPoll = DateTime.MinValue; Poll();
            if (vol.Value != 55 || (ptt.SelectedItem as string) != "F6") return "game's rewrite not shown";
            micVol.Value = 222; Flush(true);
            var after = VoiceSettings.Load(pkg);
            if (after.MicVolume != 222 || after.Volume != 55 || after.Ptt != "F6") return "change after the game's rewrite lost the game's values";
            // talk modes: the game's mode=toggle is shown and survives a change of something else; an unknown mode too
            game = VoiceSettings.Load(pkg); game.Mode = "toggle"; game.Save(pkg);
            lastPoll = DateTime.MinValue; Poll();
            if (!modeToggle.Checked || modePtt.Checked) return "game's mode=toggle not shown";
            micVol.Value = 210; Flush(true);
            if (VoiceSettings.Load(pkg).Mode != "toggle") return "mode=toggle rewritten by a slider change";
            game = VoiceSettings.Load(pkg); game.Mode = "future_mode"; game.Save(pkg);
            lastPoll = DateTime.MinValue; Poll();
            if (modePtt.Checked || modeToggle.Checked || modeVad.Checked) return "unknown mode shown as a known one";
            vol.Value = 60; Flush(true);
            if (VoiceSettings.Load(pkg).Mode != "future_mode") return "unknown mode rewritten";
            var click = typeof(Control).GetMethod("OnClick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            modeToggle.Checked = true; click.Invoke(modeToggle, new object[] { EventArgs.Empty }); Flush(true);
            if (VoiceSettings.Load(pkg).Mode != "toggle") return "the player's toggle choice not written";
            modePtt.Checked = true; click.Invoke(modePtt, new object[] { EventArgs.Empty }); Flush(true);
            if (VoiceSettings.Load(pkg).Mode != "ptt") return "the player's push-to-talk choice not written";
            Restore();
            var back = File.Exists(f) ? VoiceSettings.ReadAllShared(f) : null;
            if (back != originalText) return "Undo did not restore the file";
            return null;
        }

        // "Undo changes": the file as it was when the window opened (atomically), or no file if there was none
        void Restore()
        {
            dirty = false;
            var f = VoiceSettings.FilePath(pkg);
            try
            {
                if (!originalExisted) { if (File.Exists(f)) File.Delete(f); return; }
                var tmp = f + ".tmp";
                File.WriteAllText(tmp, originalText ?? "", new UTF8Encoding(false));
                if (File.Exists(f)) File.Replace(tmp, f, null); else File.Move(tmp, f);
            }
            catch { }
        }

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

        void StartMicTest()
        {
            StopMicTest();
            live = new Audio.MicTest(Chosen(mic), Chosen(outDev)) { MicGain = micVol.Value / 100f, OutGain = vol.Value / 100f, Loopback = true };
            micState.ForeColor = Theme.Muted;
            Labels();
        }

        void StopMicTest()
        {
            if (live != null) { live.Dispose(); live = null; }
            meter.Value = 0f;
            micState.ForeColor = Theme.Muted;
            Labels();
        }

        void RestartMeter()
        {
            if (live == null) return;
            StartMicTest();
        }

        void Labels()
        {
            micVolTxt.Text = micVol.Value + " %"; volTxt.Text = vol.Value + " %";
            bool testing = live != null;
            test.Text = testing ? "Stop test" : "Test mic";
            if (live == null || live.Error == null)
                micState.Text = testing ? "Testing microphone (you hear yourself on the chosen output; click \"Stop test\" to stop)."
                                        : "Microphone is off. Click \"Test mic\" to test your microphone.";
            bool keyUsed = !modeVad.Checked;
            if (!picking)
            {
                keyHint.Text = modeVad.Checked ? "(not used with voice activation)" : modeToggle.Checked ? "press once to talk, again to stop"
                             : modePtt.Checked ? "hold it while you talk" : "talk mode \"" + s.Mode + "\" set in the game (kept)";
                keyHint.ForeColor = Theme.Muted;
            }
            ptt.Enabled = pick.Enabled = keyUsed;
            if (!picking && keyUsed && VoiceSettings.IsGameKey(ptt.SelectedItem as string)) { keyHint.Text = "also a game key - better pick another"; keyHint.ForeColor = Theme.Bad; }
        }

        void Store()
        {
            s.On = on.Checked; s.In = Chosen(mic); s.Out = Chosen(outDev);
            s.MicVolume = micVol.Value; s.Volume = vol.Value;
            s.Ptt = VoiceSettings.NormKey(ptt.SelectedItem as string); if (pickedMode != null) s.Mode = pickedMode;   // else the file's mode stays (also one the launcher does not know)
            s.SysProc = sysproc.Checked; s.MicTest = ingameTest.Checked;
            s.Pan = pan.SelectedIndex == 1 ? 0 : pan.SelectedIndex == 2 ? -1 : 1;
        }
    }
}
