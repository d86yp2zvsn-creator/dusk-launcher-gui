// Audio.cs - Windows audio for the Voice & Audio page, no extra libraries:
//  - Devices(): the active microphones / outputs with their full Windows names (MMDevice API = the names cubeb shows;
//    the v430 voice engine picks a device whose name CONTAINS EDEN_NX2_DUSK_VOICE_IN / _OUT, case-sensitive);
//  - MicTest: WinMM capture 48 kHz mono 16-bit -> live level, optionally played back to the chosen output (hear
//    yourself). WinMM names are cut at 31 characters, so a WinMM device is matched as a prefix of the full name.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace DuskLauncher
{
    public static class Audio
    {
        // ---------------- MMDevice enumeration (full friendly names) ----------------
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCo { }
        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
        }
        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int Item(uint index, out IMMDevice device);
        }
        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
            [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }
        [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropertyStore
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int GetAt(int i, out PropertyKey key);
            [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        }
        [StructLayout(LayoutKind.Sequential)] struct PropertyKey { public Guid fmtid; public int pid; }
        [StructLayout(LayoutKind.Explicit, Size = 24)] struct PropVariant { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public IntPtr p; }
        [DllImport("ole32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int PropVariantClear(ref PropVariant v);
        static readonly Guid FriendlyNameFmt = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0");

        public sealed class Device { public string Name; public bool IsDefault; public override string ToString() { return Name + (IsDefault ? "  (Windows default)" : ""); } }

        // flow: 0 = outputs (render), 1 = microphones (capture); active devices only
        public static List<Device> Devices(int flow)
        {
            var list = new List<Device>();
            try
            {
                var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCo();
                string defId = null;
                IMMDevice def;
                if (en.GetDefaultAudioEndpoint(flow, 0, out def) == 0 && def != null) { def.GetId(out defId); Marshal.ReleaseComObject(def); }
                IMMDeviceCollection col;
                if (en.EnumAudioEndpoints(flow, 1 /* ACTIVE */, out col) != 0 || col == null) return list;
                uint n; col.GetCount(out n);
                for (uint i = 0; i < n; i++)
                {
                    IMMDevice d; if (col.Item(i, out d) != 0 || d == null) continue;
                    string id; d.GetId(out id);
                    IPropertyStore ps;
                    if (d.OpenPropertyStore(0 /* READ */, out ps) == 0 && ps != null)
                    {
                        var key = new PropertyKey { fmtid = FriendlyNameFmt, pid = 14 };
                        PropVariant v;
                        if (ps.GetValue(ref key, out v) == 0)
                        {
                            if (v.vt == 31 /* VT_LPWSTR */ && v.p != IntPtr.Zero) list.Add(new Device { Name = Marshal.PtrToStringUni(v.p), IsDefault = id != null && id == defId });
                            PropVariantClear(ref v);
                        }
                        Marshal.ReleaseComObject(ps);
                    }
                    Marshal.ReleaseComObject(d);
                }
                Marshal.ReleaseComObject(col); Marshal.ReleaseComObject(en);
            }
            catch (Exception e) { Log.Detail("audio devices: " + e.Message); }
            return list;
        }

        // ---------------- WinMM ----------------
        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        struct WaveFormat { public ushort tag, channels; public uint rate, bytesPerSec; public ushort blockAlign, bits, cbSize; }
        [StructLayout(LayoutKind.Sequential)]
        struct WaveHdr { public IntPtr data; public uint bufferLength, bytesRecorded; public IntPtr user; public uint flags, loops; public IntPtr next, reserved; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WaveInCaps { public ushort mid, pid; public uint driverVersion; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string name; public uint formats; public ushort channels, reserved; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WaveOutCaps { public ushort mid, pid; public uint driverVersion; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string name; public uint formats; public ushort channels, reserved; public uint support; }
        [DllImport("winmm.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern uint waveInGetNumDevs();
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int waveInGetDevCapsW(UIntPtr id, ref WaveInCaps caps, uint size);
        [DllImport("winmm.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int waveInOpen(out IntPtr h, uint dev, ref WaveFormat fmt, IntPtr cb, IntPtr inst, uint flags);
        [DllImport("winmm.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int waveInPrepareHeader(IntPtr h, IntPtr hdr, uint size);
        [DllImport("winmm.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int waveInUnprepareHeader(IntPtr h, IntPtr hdr, uint size);
        [DllImport("winmm.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int waveInAddBuffer(IntPtr h, IntPtr hdr, uint size);
        [DllImport("winmm.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int waveInStart(IntPtr h);
        [DllImport("winmm.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int waveInStop(IntPtr h);
        [DllImport("winmm.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int waveInReset(IntPtr h);
        [DllImport("winmm.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int waveInClose(IntPtr h);
        [DllImport("winmm.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern uint waveOutGetNumDevs();
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int waveOutGetDevCapsW(UIntPtr id, ref WaveOutCaps caps, uint size);
        [DllImport("winmm.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int waveOutOpen(out IntPtr h, uint dev, ref WaveFormat fmt, IntPtr cb, IntPtr inst, uint flags);
        [DllImport("winmm.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int waveOutPrepareHeader(IntPtr h, IntPtr hdr, uint size);
        [DllImport("winmm.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int waveOutUnprepareHeader(IntPtr h, IntPtr hdr, uint size);
        [DllImport("winmm.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int waveOutWrite(IntPtr h, IntPtr hdr, uint size);
        [DllImport("winmm.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int waveOutReset(IntPtr h);
        [DllImport("winmm.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int waveOutClose(IntPtr h);
        const uint WAVE_MAPPER = 0xFFFFFFFF, WHDR_DONE = 1, WHDR_PREPARED = 2, WHDR_INQUEUE = 16;
        const int WAVERR_STILLPLAYING = 33;
        static readonly int HdrSize = Marshal.SizeOf(typeof(WaveHdr)), FlagsAt = (int)Marshal.OffsetOf(typeof(WaveHdr), "flags"), RecAt = (int)Marshal.OffsetOf(typeof(WaveHdr), "bytesRecorded");
        public const int Rate = 48000, FrameMs = 20, FrameBytes = Rate * 2 * FrameMs / 1000;

        static WaveFormat Pcm16Mono() { return new WaveFormat { tag = 1, channels = 1, rate = Rate, bytesPerSec = Rate * 2, blockAlign = 2, bits = 16 }; }

        // the WinMM device whose (31-character) name starts the chosen full name; WAVE_MAPPER = Windows default
        public static uint WinMmIn(string fullName)
        {
            if (string.IsNullOrEmpty(fullName)) return WAVE_MAPPER;
            for (uint i = 0; i < waveInGetNumDevs(); i++)
            {
                var c = new WaveInCaps();
                if (waveInGetDevCapsW(new UIntPtr(i), ref c, (uint)Marshal.SizeOf(c)) == 0 && Match(c.name, fullName)) return i;
            }
            return WAVE_MAPPER;
        }
        public static uint WinMmOut(string fullName)
        {
            if (string.IsNullOrEmpty(fullName)) return WAVE_MAPPER;
            for (uint i = 0; i < waveOutGetNumDevs(); i++)
            {
                var c = new WaveOutCaps();
                if (waveOutGetDevCapsW(new UIntPtr(i), ref c, (uint)Marshal.SizeOf(c)) == 0 && Match(c.name, fullName)) return i;
            }
            return WAVE_MAPPER;
        }
        static bool Match(string winmm, string full) { return !string.IsNullOrEmpty(winmm) && (full.StartsWith(winmm, StringComparison.Ordinal) || winmm.StartsWith(full, StringComparison.Ordinal)); }

        // a ring of WAVEHDRs in unmanaged memory (the driver writes their flags)
        sealed class Buffers : IDisposable
        {
            public readonly IntPtr[] Hdr; readonly IntPtr[] data;
            public Buffers(int count, int bytes)
            {
                Hdr = new IntPtr[count]; data = new IntPtr[count];
                for (int i = 0; i < count; i++)
                {
                    data[i] = Marshal.AllocHGlobal(bytes);
                    Hdr[i] = Marshal.AllocHGlobal(HdrSize);
                    Marshal.StructureToPtr(new WaveHdr { data = data[i], bufferLength = (uint)bytes }, Hdr[i], false);
                }
            }
            public static bool Done(IntPtr h) { return ((uint)Marshal.ReadInt32(h, FlagsAt) & WHDR_DONE) != 0; }
            public static bool InQueue(IntPtr h) { return ((uint)Marshal.ReadInt32(h, FlagsAt) & WHDR_INQUEUE) != 0; }
            public static bool Prepared(IntPtr h) { return ((uint)Marshal.ReadInt32(h, FlagsAt) & WHDR_PREPARED) != 0; }
            public static int Recorded(IntPtr h) { return Marshal.ReadInt32(h, RecAt); }
            public static IntPtr Data(IntPtr h) { return Marshal.ReadIntPtr(h, 0); }
            public void Dispose() { foreach (var p in Hdr) if (p != IntPtr.Zero) Marshal.FreeHGlobal(p); foreach (var p in data) if (p != IntPtr.Zero) Marshal.FreeHGlobal(p); }
        }

        // Wait for WinMM driver to mark all queued buffers WHDR_DONE before unpreparing/freeing
        static void WaitAllReturned(IEnumerable<IntPtr> headers, int timeoutMs = 2000)
        {
            var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < until)
            {
                bool pending = false;
                foreach (var h in headers)
                    if (Buffers.InQueue(h) && !Buffers.Done(h)) { pending = true; break; }
                if (!pending) return;
                Thread.Sleep(5);
            }
        }

        // live mic level (0..1 peak) and, when Loopback is on, the mic played back to the chosen output with MicGain
        public sealed class MicTest : IDisposable
        {
            public volatile float Level;          // peak of the last frame, after MicGain
            public volatile bool Loopback;
            public volatile float MicGain = 1f;   // mic volume slider (0..4)
            public volatile float OutGain = 1f;   // voice volume slider (0..2) - only for the loopback
            public string Error;
            readonly Thread thread; volatile bool stop;
            readonly string inName, outName;

            public MicTest(string inDevice, string outDevice)
            {
                inName = inDevice; outName = outDevice;
                thread = new Thread(Run) { IsBackground = true, Name = "mic test" };
                thread.Start();
            }

            void Run()
            {
                IntPtr hin = IntPtr.Zero, hout = IntPtr.Zero;
                var fmt = Pcm16Mono();
                var inPrepared = new HashSet<IntPtr>();
                var outBusy = new List<IntPtr>();
                using (var ib = new Buffers(6, FrameBytes))
                using (var ob = new Buffers(8, FrameBytes))
                {
                    var outFree = new Queue<IntPtr>(ob.Hdr);
                    try
                    {
                        int r = waveInOpen(out hin, WinMmIn(inName), ref fmt, IntPtr.Zero, IntPtr.Zero, 0);
                        if (r != 0) { hin = IntPtr.Zero; Error = "the microphone could not be opened (WinMM error " + r + ")"; return; }
                        foreach (var h in ib.Hdr)
                        {
                            r = waveInPrepareHeader(hin, h, (uint)HdrSize);
                            if (r != 0) { Error = "waveInPrepareHeader failed (" + r + ")"; return; }
                            inPrepared.Add(h);
                            r = waveInAddBuffer(hin, h, (uint)HdrSize);
                            if (r != 0) { Error = "waveInAddBuffer failed (" + r + ")"; return; }
                        }
                        r = waveInStart(hin);
                        if (r != 0) { Error = "waveInStart failed (" + r + ")"; return; }
                        var pcm = new short[FrameBytes / 2];
                        while (!stop)
                        {
                            bool any = false;
                            foreach (var h in ib.Hdr)
                            {
                                if (!Buffers.Done(h)) continue;
                                any = true;
                                int recBytes = Buffers.Recorded(h);
                                if (recBytes < 0 || recBytes > FrameBytes) recBytes = Math.Max(0, Math.Min(recBytes, FrameBytes));
                                int n = recBytes / 2;
                                if (n > pcm.Length) n = pcm.Length;
                                if (n > 0)
                                {
                                    Marshal.Copy(Buffers.Data(h), pcm, 0, n);
                                    float g = MicGain, peak = 0;
                                    for (int i = 0; i < n; i++)
                                    {
                                        float s = pcm[i] * g; if (s > 32767) s = 32767; else if (s < -32768) s = -32768;
                                        pcm[i] = (short)s; float a = Math.Abs(s) / 32768f; if (a > peak) peak = a;
                                    }
                                    Level = peak;
                                    if (Loopback)
                                    {
                                        if (hout == IntPtr.Zero && waveOutOpen(out hout, WinMmOut(outName), ref fmt, IntPtr.Zero, IntPtr.Zero, 0) != 0) { hout = IntPtr.Zero; Error = "the output could not be opened"; }
                                        if (hout != IntPtr.Zero)
                                        {
                                            for (int k = outBusy.Count - 1; k >= 0; k--)
                                                if (Buffers.Done(outBusy[k])) { waveOutUnprepareHeader(hout, outBusy[k], (uint)HdrSize); outFree.Enqueue(outBusy[k]); outBusy.RemoveAt(k); }
                                            if (outFree.Count > 0)
                                            {
                                                var oh = outFree.Dequeue();
                                                float og = OutGain;
                                                for (int i = 0; i < n; i++) { float s = pcm[i] * og; pcm[i] = (short)(s > 32767 ? 32767 : s < -32768 ? -32768 : s); }
                                                Marshal.Copy(pcm, 0, Buffers.Data(oh), n);
                                                var hdr = new WaveHdr { data = Buffers.Data(oh), bufferLength = (uint)(n * 2) };
                                                Marshal.StructureToPtr(hdr, oh, false);
                                                if (waveOutPrepareHeader(hout, oh, (uint)HdrSize) == 0)
                                                {
                                                    if (waveOutWrite(hout, oh, (uint)HdrSize) == 0) outBusy.Add(oh);
                                                    else { waveOutUnprepareHeader(hout, oh, (uint)HdrSize); outFree.Enqueue(oh); }
                                                }
                                                else outFree.Enqueue(oh);
                                            }
                                        }
                                    }
                                    else if (hout != IntPtr.Zero) { CloseOut(ref hout, outBusy, outFree); }
                                }
                                // give the buffer back to the mic (unless stopping)
                                if (waveInUnprepareHeader(hin, h, (uint)HdrSize) == 0) inPrepared.Remove(h);
                                if (!stop)
                                {
                                    Marshal.StructureToPtr(new WaveHdr { data = Buffers.Data(h), bufferLength = FrameBytes }, h, false);
                                    if (waveInPrepareHeader(hin, h, (uint)HdrSize) == 0)
                                    {
                                        inPrepared.Add(h);
                                        if (waveInAddBuffer(hin, h, (uint)HdrSize) != 0) { Error = "waveInAddBuffer failed"; break; }
                                    }
                                }
                            }
                            if (!any) Thread.Sleep(5);
                        }
                    }
                    catch (Exception e) { Error = e.Message; }
                    finally
                    {
                        if (hout != IntPtr.Zero) CloseOut(ref hout, outBusy, outFree);
                        if (hin != IntPtr.Zero)
                        {
                            waveInStop(hin);
                            waveInReset(hin);
                            WaitAllReturned(inPrepared);
                            foreach (var h in inPrepared)
                            {
                                for (int tries = 0; tries < 20; tries++)
                                {
                                    int ur = waveInUnprepareHeader(hin, h, (uint)HdrSize);
                                    if (ur != WAVERR_STILLPLAYING) break;
                                    Thread.Sleep(10);
                                }
                            }
                            waveInClose(hin);
                        }
                    }
                }
            }

            static void CloseOut(ref IntPtr hout, List<IntPtr> busy, Queue<IntPtr> free)
            {
                waveOutReset(hout);
                WaitAllReturned(busy);
                foreach (var h in busy)
                {
                    for (int tries = 0; tries < 20; tries++)
                    {
                        int ur = waveOutUnprepareHeader(hout, h, (uint)HdrSize);
                        if (ur != WAVERR_STILLPLAYING) break;
                        Thread.Sleep(10);
                    }
                    free.Enqueue(h);
                }
                busy.Clear();
                waveOutClose(hout); hout = IntPtr.Zero;
            }

            public void Dispose() { stop = true; if (thread != null && thread.IsAlive) thread.Join(3000); }
        }

        // offline check of the WinMM buffer handling without a microphone and without sound: 200 ms of SILENCE
        // written to the default output through the same header ring. -> null = fine, else what failed.
        public static string SilentOutputCheck()
        {
            var fmt = Pcm16Mono(); IntPtr h;
            int r = waveOutOpen(out h, WAVE_MAPPER, ref fmt, IntPtr.Zero, IntPtr.Zero, 0);
            if (r != 0) return "waveOutOpen " + r + " (no output device?)";
            using (var b = new Buffers(10, FrameBytes))
            {
                var zero = new byte[FrameBytes];
                foreach (var x in b.Hdr) { Marshal.Copy(zero, 0, Buffers.Data(x), FrameBytes); waveOutPrepareHeader(h, x, (uint)HdrSize); waveOutWrite(h, x, (uint)HdrSize); }
                var until = DateTime.UtcNow.AddSeconds(3);
                while (DateTime.UtcNow < until && !Array.TrueForAll(b.Hdr, Buffers.Done)) Thread.Sleep(10);
                bool all = Array.TrueForAll(b.Hdr, Buffers.Done);
                waveOutReset(h);
                foreach (var x in b.Hdr) waveOutUnprepareHeader(h, x, (uint)HdrSize);
                waveOutClose(h);
                return all ? null : "buffers did not finish";
            }
        }
    }
}
