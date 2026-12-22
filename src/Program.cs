// Program.cs - Duskbloods.exe: the GUI launcher (PROTOTYPE, 2026-11-27; not shipped).
//   Duskbloods.exe                       the package folder = the exe's folder
//   --folder <dir>                       another package folder
//   --mock                               in-process stand-in server + a throw-away mock package (talks to nobody)
//   --shots <dir>                        with --mock: save screenshots of the window's scenes and quit
//   --selftest                           offline checks of the updater / sign-in file handling, prints PASS / FAIL
//   --simulate                           PLAY only shows what it would start (our tests); the real start is the default
//                                        since 0.2.0 (--really-launch is still accepted and changes nothing)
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
[assembly: AssemblyVersion("0.3.12.0")]
[assembly: AssemblyFileVersion("0.3.12.0")]
[assembly: AssemblyInformationalVersion("0.3.12")]

namespace DuskLauncher
{
    static class Program
    {
        public const string Version = "0.3.12";

        // the starter keeps the package in game\ beside the top-level start files (Duskbloods.exe, READ ME FIRST.txt);
        // the old layout has the exe beside PLAY-BETA.cmd. A folder whose beta\ has the CA is the package.
        public static bool IsPackage(string folder)
        {
            try { return !string.IsNullOrEmpty(folder) && File.Exists(Path.Combine(folder, "beta", "beta_ca.pem")); } catch { return false; }
        }
        const string RememberFile = "Duskbloods-folder.txt";   // beside the exe, when it does not sit in the beta folder

        public static string PackageFolder(string exeDir)
        {
            exeDir = Path.GetFullPath(exeDir).TrimEnd('\\');
            if (File.Exists(Path.Combine(exeDir, "beta", "beta_ca.pem"))) return exeDir;
            var game = Path.Combine(exeDir, "game");
            if (File.Exists(Path.Combine(game, "beta", "beta_ca.pem"))) return game;
            return exeDir;
        }

#if DEBUG || SELFTEST
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
        static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
        static void ShotOf(System.Windows.Forms.Form f, string file)
        {
            f.Refresh(); Application.DoEvents();
            using (var b = new System.Drawing.Bitmap(f.Width, f.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
            {
                using (var g = System.Drawing.Graphics.FromImage(b)) { var hdc = g.GetHdc(); PrintWindow(f.Handle, hdc, 2); g.ReleaseHdc(hdc); }
                b.Save(file, System.Drawing.Imaging.ImageFormat.Png);
            }
        }
#endif

        [STAThread]
        static int Main(string[] args)
        {
            // the game start for PLAY-BETA.cmd and the launcher's own PLAY (replaces the PyInstaller launcher; no window)
            if (args.Length > 0 && args[0] == "--extract-regulation") return Nup.ExtractRegulationCommand(args);
            if (args.Length > 0 && args[0] == "--start-game")
            {
                Application.EnableVisualStyles();
                return GameStart.FromCommandLine(args);
            }
            Dpi.ReadTestSwitches();   // before anything touches Theme (fonts)
#if DEBUG || SELFTEST
            if (Path.GetFileNameWithoutExtension(Application.ExecutablePath).Equals("DuskSelftest", StringComparison.OrdinalIgnoreCase)) return SelfTest.Run(args);
#endif
            var o = new Options { Args = args };
#if DEBUG || SELFTEST
            string shotFile = null;
#endif
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--folder": if (i + 1 < args.Length) o.Folder = args[++i]; break;
                    case "--simulate": o.DryRun = true; break;
                    case "--really-launch": break;   // old switch (0.1.x): the real start is the default now
                    case "--after-update": o.AfterUpdate = true; break;
#if DEBUG || SELFTEST
                    case "--mock": o.Mock = true; break;
                    case "--shots": if (i + 1 < args.Length) o.ShotsDir = args[++i]; break;
                    case "--shot": if (i + 1 < args.Length) shotFile = args[++i]; break;
                    case "--selftest": return SelfTest.Run();
#endif
                }
            }
#if DEBUG || SELFTEST
            if (o.Mock || o.ShotsDir != null || shotFile != null) o.DryRun = true;
#endif
            try { SelfUpdate.CleanupOld(); } catch { }
#if DEBUG || SELFTEST
            if (o.Folder == null) o.Folder = o.Mock ? MockApi.MakeMockPackage(signedIn: true) : AppDomain.CurrentDomain.BaseDirectory;
#else
            if (o.Folder == null) o.Folder = AppDomain.CurrentDomain.BaseDirectory;
#endif
            if (!o.Mock) o.Folder = PackageFolder(o.Folder);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // the exe is not in a beta folder (e.g. in Documents): the remembered choice, else ask - never half-work
            if (!o.Mock && !IsPackage(o.Folder))
            {
                var exeDir = AppDomain.CurrentDomain.BaseDirectory;
                string remembered = null;
                try { var rf = Path.Combine(exeDir, RememberFile); if (File.Exists(rf)) remembered = PackageFolder(File.ReadAllText(rf).Trim()); } catch { }
                if (IsPackage(remembered)) o.Folder = remembered;
                else
                {
#if DEBUG || SELFTEST
                    if (shotFile != null) { using (var ff = new FolderForm(exeDir)) { ff.Show(); Application.DoEvents(); ShotOf(ff, shotFile); } return 0; }
#endif
                    using (var ff = new FolderForm(exeDir))
                    {
                        if (ff.ShowDialog() != DialogResult.OK || !IsPackage(ff.Chosen)) return 1;
                        o.Folder = ff.Chosen;
                        try { File.WriteAllText(Path.Combine(exeDir, RememberFile), ff.Chosen + "\r\n"); } catch { }
                    }
                }
            }
            // one launcher per package folder
            var key = "Local\\dusk_launcher_" + new Pkg(o.Folder).Folder.ToLowerInvariant().GetHashCode().ToString("x8");
            using (var m = new Mutex(false, key))
            {
                if (!m.WaitOne(0)) { MessageBox.Show("The Duskbloods launcher for this folder is already open.", "Duskbloods"); return 1; }
#if DEBUG || SELFTEST
                if (shotFile != null) o.ShotsDir = Path.GetDirectoryName(Path.GetFullPath(shotFile));   // keeps OnShown from starting twice
#endif
                var f = new MainForm(o);
#if DEBUG || SELFTEST
                if (shotFile != null)
                {
                    f.Show(); Application.DoEvents();
                    f.Startup(); Application.DoEvents();
                    f.Shot(shotFile); f.Close();
                    return 0;
                }
                if (o.ShotsDir != null)
                {
                    f.Show(); Application.DoEvents();
                    f.ShotScenes(o.ShotsDir);
                    if (o.Mock) { f.Close(); f.Dispose(); f = new MainForm(new Options { Folder = MockApi.MakeMockPackage(signedIn: true), Mock = true, DryRun = true, ShotsDir = o.ShotsDir }); f.Show(); Application.DoEvents(); f.ShotFailures(o.ShotsDir); }
                    if (o.Mock) { f.Close(); f.Dispose(); var g = new MainForm(new Options { Folder = MockApi.MakeMockPackage(signedIn: false), Mock = true, ShotsDir = o.ShotsDir }); g.Show(); Application.DoEvents(); g.Startup(); Application.DoEvents(); g.Shot(Path.Combine(o.ShotsDir, "0_first_start_from_starter.png")); g.Close(); }
                    return 0;
                }
#endif
                Application.Run(f);
            }
            return 0;
        }
    }
}
