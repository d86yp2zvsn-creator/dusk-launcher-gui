// Party.cs - the optional party code box. Replaces the "How do you want to play?" question (owner 2026-11-27: no game
// type is picked before launch). A party code is SERVER state keyed by the pass: the front door reads it when the player
// presses search in the game, so it can be joined / left at any time before that - also while the game runs.
// TEMPORARY, NOT RETAIL (the original has no party codes). The in-game party panel of the overlay
// (plans/party_lobbies_PLAN.md) takes this job over; then this box is hidden (see Visible / HideWhenOverlayHasParties).
using System;
using System.Drawing;
using System.Windows.Forms;

namespace DuskLauncher
{
    public sealed class PartyPanel : Panel
    {
        readonly TextBox box = new TextBox { CharacterCasing = CharacterCasing.Upper, MaxLength = 8, Width = 150 };
        readonly DuskButton join = Theme.SmallButton("Join"), leave = Theme.SmallButton("Leave"), gen = Theme.SmallButton("New code");
        readonly Label state = new Label { AutoSize = false, Font = Theme.Small };
        public event Action<string> JoinRequested;
        public event Action LeaveRequested;
        public string Current { get; private set; }   // the party the server has this pass in ("" = none)

        public PartyPanel()
        {
            BackColor = Theme.Bg; Size = new Size(500, 150);
            var blurb = new Label
            {
                Text = "Optional - leave it empty to play with anyone. Friends who join the same code are matched only with each other. " +
                       "You can join or leave until you press search in the game, also while the game is running.",
                ForeColor = Theme.Muted, Font = Theme.Small, AutoSize = false, Bounds = new Rectangle(0, 0, 500, 50)
            };
            Theme.Style(box); box.Font = new Font("Consolas", 14f, FontStyle.Bold); box.Location = new Point(0, 54);
            join.SetBounds(160, 55, 80, 28); gen.SetBounds(248, 55, 90, 28); leave.SetBounds(346, 55, 80, 28);
            state.Bounds = new Rectangle(0, 94, 500, 44);
            join.Click += (s, e) => { var c = Code; if (!Signin.ValidLobby(c)) { Show(null, "A party code is 4-8 letters or digits (no spaces)."); return; } var h = JoinRequested; if (h != null) h(c); };
            leave.Click += (s, e) => { var h = LeaveRequested; if (h != null) h(); };
            gen.Click += (s, e) => box.Text = NewCode();
            box.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; join.PerformClickSafe(); } };
            Controls.AddRange(new Control[] { blurb, box, join, gen, leave, state });
            Current = ""; Show("", null);
        }

        public string Code { get { return box.Text.Trim().ToUpperInvariant(); } set { box.Text = value ?? ""; } }

        static string NewCode()
        {
            const string a = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
            var r = new Random(); var c = new char[6];
            for (int i = 0; i < 6; i++) c[i] = a[r.Next(a.Length)];
            return new string(c);
        }

        // lobby = what the server now has (null = unchanged); error = what went wrong (null = nothing)
        public void Show(string lobby, string error)
        {
            if (lobby != null) Current = lobby;
            leave.Enabled = Current != "";
            if (error != null) { state.ForeColor = Theme.Bad; state.Text = error + (Current != "" ? "  (Still in party " + Current + ".)" : ""); return; }
            if (Current == "") { state.ForeColor = Theme.Muted; state.Text = "Not in a party: normal matchmaking."; }
            else { state.ForeColor = Theme.Gold; state.Text = "In party " + Current + ": you are matched only with players who joined this code (for 3 hours, or until you leave)."; }
        }

        public void Working(bool on) { join.Enabled = gen.Enabled = box.Enabled = !on; leave.Enabled = !on && Current != ""; if (on) { state.ForeColor = Theme.Muted; state.Text = "Asking the server..."; } }
    }

    static class ButtonExt { public static void PerformClickSafe(this DuskButton b) { if (b.Enabled) b.GetType().GetMethod("OnClick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(b, new object[] { EventArgs.Empty }); } }
}
