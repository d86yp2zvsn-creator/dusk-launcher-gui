// Program.cs - Duskbloods.exe: the GUI launcher (PROTOTYPE, 2026-11-27; not shipped).
//   Duskbloods.exe                       the package folder = the exe's folder
//   --folder <dir>                       another package folder
//   --mock                               in-process stand-in server + a throw-away mock package (talks to nobody)
//   --shots <dir>                        with --mock: save screenshots of the window's scenes and quit
//   --selftest                           offline checks of the updater / sign-in file handling, prints PASS / FAIL
//   --really-launch                      start the game for real (the prototype only SIMULATES the start without it)
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Duskbloods launcher")]
[assembly: AssemblyProduct("Duskbloods online beta")]
[assembly: AssemblyDescription("Signs in to the Duskbloods online beta, keeps the package up to date and starts the game.")]
[assembly: AssemblyCompany("Duskbloods online beta")]
[assembly: AssemblyCopyright("Duskbloods online beta")]
[assembly: AssemblyVersion("0.1.0.0")]
[assembly: AssemblyFileVersion("0.1.0.0")]
[assembly: AssemblyInformationalVersion("0.1.0-prototype")]

namespace DuskLauncher
{
    static class Program
    {
        public const string Version = "0.1.0-prototype";

        [STAThread]
        static int Main(string[] args)
        {
            if (Path.GetFileNameWithoutExtension(Application.ExecutablePath).Equals("DuskSelftest", StringComparison.OrdinalIgnoreCase)) return SelfTest.Run(args);
            var o = new Options { Args = args };
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--folder": o.Folder = args[++i]; break;
                    case "--mock": o.Mock = true; break;
                    case "--shots": o.ShotsDir = args[++i]; break;
                    case "--really-launch": o.DryRun = false; break;
                    case "--after-update": o.AfterUpdate = true; break;
                    case "--selftest": return SelfTest.Run();
                }
            }
            try { SelfUpdate.CleanupOld(); } catch { }
            if (o.Folder == null) o.Folder = o.Mock ? MockApi.MakeMockPackage(signedIn: true) : AppDomain.CurrentDomain.BaseDirectory;
            // the starter zip keeps the package in game\ beside the top-level start file: Duskbloods.exe may sit there too
            if (!o.Mock && !File.Exists(Path.Combine(o.Folder, "beta", "beta_ca.pem")) && File.Exists(Path.Combine(o.Folder, "game", "beta", "beta_ca.pem")))
                o.Folder = Path.Combine(o.Folder, "game");
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // one launcher per package folder
            var key = "Local\\dusk_launcher_" + new Pkg(o.Folder).Folder.ToLowerInvariant().GetHashCode().ToString("x8");
            using (var m = new Mutex(false, key))
            {
                if (!m.WaitOne(0)) { MessageBox.Show("The Duskbloods launcher for this folder is already open.", "Duskbloods"); return 1; }
                var f = new MainForm(o);
                if (o.ShotsDir != null)
                {
                    f.Show(); Application.DoEvents();
                    f.ShotScenes(o.ShotsDir);
                    if (o.Mock) { f.Close(); f.Dispose(); var g = new MainForm(new Options { Folder = MockApi.MakeMockPackage(signedIn: false), Mock = true, ShotsDir = o.ShotsDir }); g.Show(); Application.DoEvents(); g.Startup(); Application.DoEvents(); g.Shot(Path.Combine(o.ShotsDir, "0_first_start_from_starter.png")); g.Close(); }
                    return 0;
                }
                Application.Run(f);
            }
            return 0;
        }
    }
}
