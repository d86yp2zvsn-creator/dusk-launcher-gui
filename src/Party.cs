// Party.cs - the optional party code box. Replaces the "How do you want to play?" question (owner 2026-11-27: no game
// type is picked before launch). A party code is SERVER state keyed by the pass: the front door reads it when the player
// presses search in the game, so it can be joined / left at any time before that - also while the game runs.
// TEMPORARY, NOT RETAIL (the original has no party codes).
// Pluggable: the panel talks only to an IPartyBackend. ServerParty = today's front door (lobby codes + the party
// session's leader choices, reply field "party"). When the overlay party panel ships, another backend (or none:
// Panel.Visible = false) takes over without touching the window.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DuskLauncher
{
    public sealed class PartyState
    {
        public string Code = "";          // "" = not in a party
        public string Leader, Mode, Fill;  // Mode: null (each player's own pick) / duo / std; Fill: closed / premades / fill
        public bool YouLead, HasParties;   // HasParties = the server sent a "party" block (party matchmaking is on)
        public int Members;
        public string Error;
        public static PartyState FromReply(Dictionary<string, object> reply, string code)
        {
            var s = new PartyState { Code = code ?? "" };
            var p = J.Dict(reply, "party");
            if (p != null)
            {
                s.HasParties = true; s.Leader = J.Str(p, "leader"); s.YouLead = J.Bool(p, "you_lead");
                s.Mode = J.Str(p, "mode"); s.Fill = J.Str(p, "fill") ?? "closed"; s.Members = J.Int(p, "members");
            }
            return s;
        }
    }

    public interface IPartyBackend
    {
        PartyState Join(string code, bool gameRunning);
        PartyState Leave(bool gameRunning);
        PartyState Choose(string code, string mode, string fill, bool gameRunning);   // leader only
    }

    // the front door: POST /lobby (proposed, no new console ticket) or, while no game runs, the check-in
    public sealed class ServerParty : IPartyBackend
    {
        readonly Signin signin;
        public Action<CheckinResult> CheckedIn;   // a fallback check-in replaced the window's last check-in result
        public ServerParty(Signin s) { signin = s; }

        PartyState Send(string code, Dictionary<string, object> choice, bool gameRunning)
        {
            var r = signin.SetLobby(code, choice);
            if (r.Supported) return r.State;
            // no /lobby on this server: a check-in sets the party too, but it replaces the console ticket the running
            // emulator holds - so only while no game runs
            if (gameRunning || Launch.EmulatorRunning())
                return new PartyState { Error = "This server cannot change the party while the game runs yet. Close the game, join, then press PLAY." };
            var c = signin.Checkin(code, pickRelay: false, partyChoice: choice);
            if (!c.Ok) return new PartyState { Error = c.Error };
            var h = CheckedIn; if (h != null) h(c);
            c.Party.Error = c.LobbyError;
            return c.Party;
        }
        public PartyState Join(string code, bool gameRunning) { return Send(code, null, gameRunning); }
        public PartyState Leave(bool gameRunning) { return Send("", null, gameRunning); }
        public PartyState Choose(string code, string mode, string fill, bool gameRunning)
        {
            return Send(code, new Dictionary<string, object> { { "mode", mode ?? "" }, { "fill", fill ?? "" } }, gameRunning);
        }
    }

    public sealed class PartyPanel : Panel
    {
        readonly TextBox box = new TextBox { CharacterCasing = CharacterCasing.Upper, MaxLength = 8, Width = 150 };
        readonly DuskButton join = Theme.SmallButton("Join"), leave = Theme.SmallButton("Leave"), gen = Theme.SmallButton("New code"), set = Theme.SmallButton("Set");
        readonly Label state = new Label { AutoSize = false, Font = Theme.Small };
        readonly Panel leaderRow = new Panel { Visible = false, BackColor = Color.Transparent };
        readonly ComboBox rules = new ComboBox(), fill = new ComboBox();
        static readonly string[] RuleIds = { "", "duo", "std" }, RuleText = { "Each player's own pick", "Duo (pairs)", "Standard" };
        static readonly string[] FillIds = { "closed", "premades", "fill" }, FillText = { "Just us", "Only other parties", "Randoms fill the seats" };
        public IPartyBackend Backend;
        public Func<bool> GameRunning = () => false;
        public string PresetChoice;                      // DUSK_PARTY=duo,fill (local.cmd / environment): sent once when you lead
        public event Action<PartyState> Changed;
        public PartyState Current { get; private set; }
        bool working;

        public PartyPanel()
        {
            BackColor = Color.Transparent; Size = new Size(500, 186);
            var blurb = new Label
            {
                Text = "Optional - leave it empty to play with anyone. Friends who join the same code are matched only with each other. " +
                       "You can join or leave until you press search in the game, also while the game is running.",
                ForeColor = Theme.Muted, Font = Theme.Small, AutoSize = false, Bounds = new Rectangle(0, 0, 500, 50)
            };
            Theme.Style(box); box.Font = new Font("Consolas", 14f, FontStyle.Bold); box.Location = new Point(0, 54);
            join.SetBounds(160, 55, 80, 28); gen.SetBounds(248, 55, 90, 28); leave.SetBounds(346, 55, 80, 28);
            leaderRow.Bounds = new Rectangle(0, 90, 500, 30);
            foreach (var c in new[] { rules, fill }) Theme.DarkCombo(c);
            rules.Items.AddRange(RuleText); fill.Items.AddRange(FillText);
            rules.SetBounds(0, 1, 190, 26); fill.SetBounds(198, 1, 190, 26); set.SetBounds(396, 0, 60, 28);
            leaderRow.Controls.AddRange(new Control[] { rules, fill, set });
            state.Bounds = new Rectangle(0, 124, 500, 60);
            join.Click += (s, e) => { var c = Code; if (!Signin.ValidLobby(c)) { Show(new PartyState { Code = Current.Code, Error = "A party code is 4-8 letters or digits (no spaces)." }); return; } Run(g => Backend.Join(c, g)); };
            leave.Click += (s, e) => Run(g => Backend.Leave(g));
            set.Click += (s, e) => { var c = Current.Code; var m = RuleIds[Math.Max(0, rules.SelectedIndex)]; var f = FillIds[Math.Max(0, fill.SelectedIndex)]; Run(g => Backend.Choose(c, m, f, g)); };
            gen.Click += (s, e) => box.Text = NewCode();
            box.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; if (join.Enabled) join.Click2(); } };
            Controls.AddRange(new Control[] { blurb, box, join, gen, leave, leaderRow, state });
            Current = new PartyState(); Show(Current);
        }

        public string Code { get { return box.Text.Trim().ToUpperInvariant(); } set { box.Text = value ?? ""; } }

        static string NewCode()
        {
            const string a = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
            var r = new Random(); var c = new char[6];
            for (int i = 0; i < 6; i++) c[i] = a[r.Next(a.Length)];
            return new string(c);
        }

        void Ui(Action a) { if (IsDisposed) return; if (InvokeRequired) { try { BeginInvoke(a); } catch { } } else a(); }

        // runs a backend call off the window thread; the result is shown and announced
        void Run(Func<bool, PartyState> call)
        {
            if (working || Backend == null) return;
            working = true; Working(true);
            bool g = GameRunning();
            Task.Run(() =>
            {
                PartyState st;
                try { st = Apply(call(g), g); } catch (Exception ex) { st = new PartyState { Code = Current.Code, Error = ex.Message }; }
                Ui(() => { working = false; Working(false); Show(st); });
            });
        }

        // synchronous form for the start-up / PLAY paths (already off the window thread)
        public PartyState RunNow(Func<bool, PartyState> call)
        {
            bool g = GameRunning();
            var st = Apply(call(g), g);
            Ui(() => Show(st));
            return st;
        }

        PartyState Apply(PartyState st, bool g)
        {
            if (st.Error == null && st.YouLead && st.Mode == null && !string.IsNullOrEmpty(PresetChoice) && st.Code != "")
            {
                var w = PresetChoice.Split(',');
                var again = Backend.Choose(st.Code, w[0].Trim(), w.Length > 1 ? w[1].Trim() : "", g);
                if (again.Error == null) st = again;
            }
            return st;
        }

        public void Show(PartyState st)
        {
            if (st.Error == null) Current = st;          // an error keeps the party the server had before
            var cur = Current;
            leave.Enabled = !working && cur.Code != "";
            leaderRow.Visible = cur.Code != "" && cur.HasParties && cur.YouLead;
            if (leaderRow.Visible)
            {
                rules.SelectedIndex = Math.Max(0, Array.IndexOf(RuleIds, cur.Mode ?? ""));
                fill.SelectedIndex = Math.Max(0, Array.IndexOf(FillIds, cur.Fill ?? "closed"));
            }
            string text; Color col;
            if (cur.Code == "") { text = "Not in a party: normal matchmaking."; col = Theme.Muted; }
            else
            {
                col = Theme.Gold;
                text = "In party " + cur.Code + ": you are matched only with players who joined this code (for 3 hours, or until you leave).";
                if (cur.HasParties)
                {
                    var rt = RuleText[Math.Max(0, Array.IndexOf(RuleIds, cur.Mode ?? ""))];
                    var ft = FillText[Math.Max(0, Array.IndexOf(FillIds, cur.Fill ?? "closed"))];
                    text = "Party " + cur.Code + " (" + cur.Members + " in it): " + rt + ", " + ft.ToLowerInvariant() + ". "
                         + (cur.YouLead ? "You lead it: your choice counts for everyone." : "The leader " + cur.Leader + " decides.");
                }
            }
            if (st.Error != null) { text = st.Error + (cur.Code != "" ? "  (Still in party " + cur.Code + ".)" : ""); col = Theme.Bad; }
            state.ForeColor = col; state.Text = text;
            var h = Changed; if (h != null && st.Error == null) h(cur);
        }

        void Working(bool on)
        {
            join.Enabled = gen.Enabled = box.Enabled = set.Enabled = rules.Enabled = fill.Enabled = !on;
            leave.Enabled = !on && Current.Code != "";
            if (on) { state.ForeColor = Theme.Muted; state.Text = "Asking the server..."; }
        }
    }

    static class ButtonExt
    {
        public static void Click2(this DuskButton b)
        {
            b.GetType().GetMethod("OnClick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(b, new object[] { EventArgs.Empty });
        }
    }
}
