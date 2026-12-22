// ClientPrep.cs - native port of beta\client_prepare.ps1 (no PowerShell): makes <package>\<client> (a test client from
// the update channel of that name, e.g. v42) ready to start with the SAME user data as the normal client.
//   Prepare: 1. every runtime file of the package (DLLs, plugins\, qt.conf, nx2_switches.txt, the launcher) that the
//               channel does not bring itself (<client>\channel_files.txt) is hard-linked (or copied) into <client>\;
//            2. once per client: a backup of saves + emulator settings in user\beta\backup_before_<client>\;
//            3. <client>\user = a JUNCTION to the package's user\ (a real folder there is moved aside, never deleted).
//   Cleanup: removes the <client>\user junction (the link only; never anything inside user\).
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace DuskLauncher
{
    public static class ClientPrep
    {
        public static bool Prepare(Pkg pkg, string client)
        {
            try
            {
                if (!Regex.IsMatch(client ?? "", "^v[0-9]{1,4}$")) return false;
                string v = pkg.P(client), j = Path.Combine(v, "user"), user = pkg.User;
                if (Pkg.FindEmulator(v) == null) { Log.Info("Test client " + client + " is not downloaded yet."); return false; }
                if (!Directory.Exists(user)) { Log.Info("The package has no user folder yet."); return false; }

                // 1. runtime files, unless the channel owns them
                var owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var cf = Path.Combine(v, "channel_files.txt");
                if (File.Exists(cf)) foreach (var n in File.ReadAllLines(cf)) if (n.Trim().Length > 0) owned.Add(n.Trim().Replace('\\', '/'));
                var items = new List<string>();
                foreach (var f in Directory.GetFiles(pkg.Folder))
                {
                    var name = Path.GetFileName(f);
                    if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || name.Equals("qt.conf", StringComparison.OrdinalIgnoreCase)
                        || name.Equals("nx2_switches.txt", StringComparison.OrdinalIgnoreCase) )
                        items.Add(name);
                }
                var plugins = pkg.P("plugins");
                if (Directory.Exists(plugins)) foreach (var f in Directory.GetFiles(plugins, "*", SearchOption.AllDirectories)) items.Add(f.Substring(pkg.Folder.Length + 1));
                int linked = 0;
                foreach (var rel in items)
                {
                    if (owned.Contains(rel.Replace('\\', '/'))) continue;
                    var src = new FileInfo(pkg.P(rel)); var dst = new FileInfo(Path.Combine(v, rel));
                    if (dst.Exists)
                    {
                        if (dst.Length == src.Length && dst.LastWriteTimeUtc == src.LastWriteTimeUtc) continue;
                        dst.Delete();
                    }
                    Directory.CreateDirectory(dst.DirectoryName);
                    if (!CreateHardLink(dst.FullName, src.FullName, IntPtr.Zero)) File.Copy(src.FullName, dst.FullName, true);
                    linked++;
                }
                if (linked > 0) Log.Info("Test client " + client + ": " + linked + " runtime file(s) set up.");

                // 2. one backup of saves + emulator settings before the first start of this client
                var bk = Path.Combine(user, "beta", "backup_before_" + client);
                if (!Directory.Exists(bk))
                {
                    var tmp = bk + ".partial";
                    if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                    Directory.CreateDirectory(tmp);
                    foreach (var part in new[] { Path.Combine("duskbloods_test", "save"), "config" })
                    {
                        var s = Path.Combine(user, part);
                        if (Directory.Exists(s)) CopyTree(s, Path.Combine(tmp, part));
                    }
                    Directory.Move(tmp, bk);
                    Log.Info("Your saves and emulator settings were backed up to user\\beta\\backup_before_" + client + " (once).");
                }

                // 3. <client>\user -> user\ (junction). An old junction is replaced (removing a junction removes the link
                //    only); a real folder there (never expected) is moved aside.
                if (IsJunction(j)) Directory.Delete(j, false);
                else if (Directory.Exists(j)) Directory.Move(j, j + ".moved-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                CreateJunction(j, user);
                if (!IsJunction(j)) { Log.Info("Could not link " + client + "\\user to your user folder."); return false; }
                return true;
            }
            catch (Exception e) { Log.Info("Test client " + client + ": setup failed (" + e.Message + ")."); return false; }
        }

        public static bool Cleanup(Pkg pkg, string client)
        {
            try
            {
                var j = pkg.P(client, "user");
                if (IsJunction(j)) Directory.Delete(j, false);
                return !IsJunction(j);
            }
            catch { return false; }
        }

        static void CopyTree(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true);
            foreach (var d in Directory.GetDirectories(from))
            {
                if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) continue;   // never follow links
                CopyTree(d, Path.Combine(to, Path.GetFileName(d)));
            }
        }

        public static bool IsJunction(string path)
        {
            try { return Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; } catch { return false; }
        }

        // ---- a directory junction without mklink / PowerShell (no admin needed for junctions) ----
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern bool CreateHardLink(string newFile, string existing, IntPtr sec);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inBuf, int inSize, IntPtr outBuf, int outSize, out int returned, IntPtr overlapped);

        public static void CreateJunction(string link, string target)
        {
            target = Path.GetFullPath(target).TrimEnd('\\');
            Directory.CreateDirectory(link);
            var sub = Encoding.Unicode.GetBytes("\\??\\" + target);
            var print = Encoding.Unicode.GetBytes(target);
            int pathLen = sub.Length + 2 + print.Length + 2;
            var buf = new byte[8 + 8 + pathLen];
            BitConverter.GetBytes(0xA0000003u).CopyTo(buf, 0);                   // IO_REPARSE_TAG_MOUNT_POINT
            BitConverter.GetBytes((ushort)(8 + pathLen)).CopyTo(buf, 4);          // ReparseDataLength
            BitConverter.GetBytes((ushort)0).CopyTo(buf, 8);                      // SubstituteNameOffset
            BitConverter.GetBytes((ushort)sub.Length).CopyTo(buf, 10);
            BitConverter.GetBytes((ushort)(sub.Length + 2)).CopyTo(buf, 12);      // PrintNameOffset
            BitConverter.GetBytes((ushort)print.Length).CopyTo(buf, 14);
            sub.CopyTo(buf, 16);
            print.CopyTo(buf, 16 + sub.Length + 2);
            using (var h = CreateFile(link, 0x40000000 /* GENERIC_WRITE */, 0, IntPtr.Zero, 3 /* OPEN_EXISTING */,
                                      0x02000000 | 0x00200000 /* BACKUP_SEMANTICS | OPEN_REPARSE_POINT */, IntPtr.Zero))
            {
                if (h.IsInvalid) { var e = Marshal.GetLastWin32Error(); Directory.Delete(link); throw new Win32Exception(e); }
                int ret;
                if (!DeviceIoControl(h, 0x000900A4 /* FSCTL_SET_REPARSE_POINT */, buf, buf.Length, IntPtr.Zero, 0, out ret, IntPtr.Zero))
                {
                    var e = Marshal.GetLastWin32Error(); h.Dispose(); Directory.Delete(link); throw new Win32Exception(e);
                }
            }
        }
    }
}
