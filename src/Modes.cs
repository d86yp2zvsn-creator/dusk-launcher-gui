// Modes.cs - "How do you want to play?" as plug-ins. Today: Normal matchmaking and Lobby code (TEMPORARY, NOT RETAIL:
// the original has no lobby codes). The party-lobby redesign (PARTY_LOBBIES_PLAN.md) adds a mode here without touching
// the window: it gets its own option panel and decides what goes into the check-in / the emulator environment.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace DuskLauncher
{
    public interface IStartMode
    {
        string Id { get; }                 // remembered in user\beta\launcher_mode.txt
        string Title { get; }
        string Blurb { get; }
        Control Options { get; }           // null = no options
        string Validate();                 // null = ready, else the text to show
        string LobbyField();               // what the check-in sends as "lobby" ("" = none)
        void AddEnv(Dictionary<string, string> env);
        void Load(Pkg pkg);                // remembered values
        void Save(Pkg pkg);
    }

    public sealed class NormalMode : IStartMode
    {
        public string Id { get { return "normal"; } }
        public string Title { get { return "Normal matchmaking"; } }
        public string Blurb { get { return "Play with anyone who is searching."; } }
        public Control Options { get { return null; } }
        public string Validate() { return null; }
        public string LobbyField() { return ""; }
        public void AddEnv(Dictionary<string, string> env) { }
        public void Load(Pkg pkg) { }
        public void Save(Pkg pkg) { }
    }

    public sealed class LobbyCodeMode : IStartMode
    {
        readonly Panel panel = new Panel { Height = 64, Dock = DockStyle.Top, BackColor = Theme.Panel };
        readonly TextBox box = new TextBox { CharacterCasing = CharacterCasing.Upper, MaxLength = 8, Width = 150 };
        public LobbyCodeMode()
        {
            Theme.Style(box);
            box.Font = new Font("Consolas", 14f, FontStyle.Bold);
            var lbl = new Label { Text = "Lobby code (4-8 letters or digits). Give the same code to your friends - the match starts when everyone in the lobby is searching.", ForeColor = Theme.Muted, AutoSize = false, Height = 34, Dock = DockStyle.Top, Font = Theme.Small };
            box.Location = new Point(0, 34);
            var gen = Theme.SmallButton("New code");
            gen.Location = new Point(160, 35);
            gen.Click += (s, e) => box.Text = NewCode();
            panel.Controls.Add(box); panel.Controls.Add(gen); panel.Controls.Add(lbl);
        }
        static string NewCode()
        {
            const string a = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
            var r = new Random(); var c = new char[6];
            for (int i = 0; i < 6; i++) c[i] = a[r.Next(a.Length)];
            return new string(c);
        }
        public string Code { get { return box.Text.Trim().ToUpperInvariant(); } set { box.Text = value ?? ""; } }
        public string Id { get { return "lobby"; } }
        public string Title { get { return "Lobby with friends"; } }
        public string Blurb { get { return "Play only with friends who type the same lobby code."; } }
        public Control Options { get { return panel; } }
        public string Validate() { return Signin.ValidLobby(Code) ? null : "A lobby code is 4-8 letters or digits (no spaces)."; }
        public string LobbyField() { return Code; }
        public void AddEnv(Dictionary<string, string> env) { }
        public void Load(Pkg pkg) { Code = pkg.ReadLine1("user", "beta", "launcher_lobby.txt"); }
        public void Save(Pkg pkg) { System.IO.File.WriteAllText(pkg.P("user", "beta", "launcher_lobby.txt"), Code); }
    }

    public static class Modes
    {
        // a new mode (e.g. PartyMode from the party-lobbies plan) is added here, and only here
        public static List<IStartMode> All() { return new List<IStartMode> { new NormalMode(), new LobbyCodeMode() }; }
    }
}
