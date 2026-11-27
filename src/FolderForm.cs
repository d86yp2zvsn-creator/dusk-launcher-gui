// FolderForm.cs - shown when Duskbloods.exe does not sit in a Duskbloods beta folder (tester 2026-11-27: the exe was in
// Documents and the launcher half-worked). Asks for the folder that holds PLAY-BETA.cmd (or "Play Duskbloods.cmd" with
// game\ inside); the choice is remembered in "Duskbloods-folder.txt" beside the exe.
using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace DuskLauncher
{
    public sealed class FolderForm : Form
    {
        public string Chosen;
        readonly Label err = new Label { AutoSize = false, ForeColor = Theme.Bad, Font = Theme.Body, BackColor = Color.Transparent };

        public FolderForm(string exeDir)
        {
            Text = "Duskbloods launcher " + Program.Version; BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Body;
            AutoScaleMode = AutoScaleMode.None; ClientSize = new Size(640, 380); FormBorderStyle = FormBorderStyle.Sizable; MaximizeBox = false;
            AutoScroll = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            HandleCreated += (o, e) => Theme.DarkTitleBar(this);
            var h = new Label { Text = "Where is your Duskbloods beta folder?", Font = Theme.Big, ForeColor = Theme.Gold, AutoSize = true, Location = new Point(28, 24), BackColor = Color.Transparent };
            var t = new Label
            {
                Text = "This launcher is not inside your beta folder, so it cannot find your sign-in, your saves or the game.\r\n\r\n" +
                       "Choose the folder that holds PLAY-BETA.cmd (or \"Play Duskbloods.cmd\" with a \"game\" folder inside).\r\n\r\n" +
                       "Tip: you can also move Duskbloods.exe into that folder, next to PLAY-BETA.cmd - then it finds it by itself.",
                AutoSize = false, Bounds = new Rectangle(28, 70, 584, 170), ForeColor = Theme.Text, BackColor = Color.Transparent
            };
            var choose = new DuskButton { Kind = DuskButton.Style.Play, Text = "Choose your Duskbloods folder...", Font = Theme.Heading, Bounds = new Rectangle(28, 254, 300, 44) };
            var quit = Theme.SmallButton("Quit"); quit.Bounds = new Rectangle(344, 262, 100, 30);
            err.Bounds = new Rectangle(28, 308, 584, 60);
            choose.Click += (o, e) => Choose();
            quit.Click += (o, e) => { DialogResult = DialogResult.Cancel; Close(); };
            Controls.AddRange(new Control[] { h, t, choose, quit, err });
            Dpi.Fit(this, new Size(460, 280));
        }

        void Choose()
        {
            using (var d = new FolderBrowserDialog { Description = "Choose the folder that holds PLAY-BETA.cmd (or \"Play Duskbloods.cmd\" and the \"game\" folder).", ShowNewFolderButton = false })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                var pkg = Program.PackageFolder(d.SelectedPath);
                if (!Program.IsPackage(pkg)) { err.Text = "That folder has no Duskbloods beta in it (no PLAY-BETA.cmd / beta folder). Choose the folder you unpacked the beta into."; return; }
                Chosen = pkg; DialogResult = DialogResult.OK; Close();
            }
        }
    }
}
