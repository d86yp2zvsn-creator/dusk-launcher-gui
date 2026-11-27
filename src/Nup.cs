// Nup.cs - the game as a FILE (owner 2026-11-27: "people with nup files of the network test"). The emulator loads a .nup /
// .nsp / .xci itself (loader.cpp: NUP = base + best update in one file; needs the player's keys like NSP / XCI). What the
// launcher needs on top: (1) know that a .nup is the Network Test, (2) read regulation_nt.bin out of it for the game's
// regulation cache (error 2122-0002 without it). A .nup stores its files plainly with a sha256 each (port of
// play_duskbloods.py nup_files / nup_extract / is_nup_game, launcher 1.3.x). .nsp / .xci are encrypted: nothing can be
// read out of them here (their regulation must already be in the cache, e.g. from an earlier extracted-folder start).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace DuskLauncher
{
    public static class Nup
    {
        public const string GameSha = "2ef7b7bcd78905f30069d03aa44e1e124d83bd83bdcc1766bd3d01ea2ad137a3";   // exefs main of the Network Test
        public static readonly string[] PackageExts = { ".nup", ".nsp", ".xci" };

        public sealed class Entry { public ulong Size, Offset, Stored; public byte Codec; public string Sha; }

        public static bool IsPackageFile(string p)
        {
            try { return !string.IsNullOrEmpty(p) && File.Exists(p) && PackageExts.Contains(Path.GetExtension(p).ToLowerInvariant()); } catch { return false; }
        }

        // {name: entries} of a .nup (only the table of contents is read), or null when it is not a .nup
        public static Dictionary<string, List<Entry>> Files(string path)
        {
            try
            {
                using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var r = new BinaryReader(f))
                {
                    var head = r.ReadBytes(0x80);
                    if (head.Length < 0x80 || head[0] != (byte)'N' || head[1] != (byte)'U' || head[2] != (byte)'P' || head[3] != 1) return null;
                    ulong tocOffset = BitConverter.ToUInt64(head, 8), tocSize = BitConverter.ToUInt64(head, 16);
                    if (tocSize > 256UL * 1024 * 1024) return null;
                    f.Seek((long)tocOffset, SeekOrigin.Begin);
                    var toc = r.ReadBytes((int)tocSize);
                    if (toc.Length < 0x30 || BitConverter.ToUInt32(toc, 0) != 0x01434F54) return null;
                    uint packages = BitConverter.ToUInt32(toc, 4);
                    ulong dirs = BitConverter.ToUInt64(toc, 8), count = BitConverter.ToUInt64(toc, 16), pool = BitConverter.ToUInt64(toc, 24);
                    ulong at = 0x30 + packages * 0x40UL + dirs * 0x18UL;
                    var files = new Dictionary<string, List<Entry>>();
                    for (ulong i = 0; i < count; i++)
                    {
                        int rec = checked((int)(at + i * 0x50));
                        uint nameAt = BitConverter.ToUInt32(toc, rec), nameLen = BitConverter.ToUInt32(toc, rec + 4);
                        var e = new Entry
                        {
                            Size = BitConverter.ToUInt64(toc, rec + 8), Offset = BitConverter.ToUInt64(toc, rec + 16), Stored = BitConverter.ToUInt64(toc, rec + 24),
                            Codec = toc[rec + 0x40], Sha = BitConverter.ToString(toc, rec + 0x20, 32).Replace("-", "").ToLowerInvariant(),
                        };
                        var name = Encoding.UTF8.GetString(toc, checked((int)(pool + nameAt)), (int)nameLen);
                        List<Entry> l; if (!files.TryGetValue(name, out l)) files[name] = l = new List<Entry>();
                        l.Add(e);
                    }
                    return files;
                }
            }
            catch { return null; }
        }

        // the bytes of an uncompressed file, checked against its sha256 (first good entry, as the old launcher)
        public static byte[] Extract(string path, string name)
        {
            var files = Files(path);
            List<Entry> l;
            if (files == null || !files.TryGetValue(name, out l)) return null;
            foreach (var e in l)
            {
                if (e.Codec != 0 || e.Size != e.Stored || e.Size > 64UL * 1024 * 1024) continue;
                try
                {
                    byte[] data;
                    using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        f.Seek((long)e.Offset, SeekOrigin.Begin);
                        data = new byte[e.Size]; int got = 0, n;
                        while (got < data.Length && (n = f.Read(data, got, data.Length - got)) > 0) got += n;
                        if (got != data.Length) continue;
                    }
                    using (var h = SHA256.Create())
                        if (BitConverter.ToString(h.ComputeHash(data)).Replace("-", "").ToLowerInvariant() == e.Sha) return data;
                }
                catch { }
            }
            return null;
        }

        public static bool IsNetworkTest(string path)
        {
            var files = Path.GetExtension(path).Equals(".nup", StringComparison.OrdinalIgnoreCase) ? Files(path) : null;
            List<Entry> l;
            return files != null && files.TryGetValue("main", out l) && l.Any(e => e.Sha == GameSha);
        }

        // Duskbloods.exe --extract-regulation <game.nup> <out file>: for PLAY-BETA.cmd (exit 0 = written)
        public static int ExtractRegulationCommand(string[] args)
        {
            if (args.Length < 3) return 2;
            var data = Extract(args[1], "regulation_nt.bin");
            if (data == null) return 1;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(args[2])));
            File.WriteAllBytes(args[2], data);
            return 0;
        }
    }
}
