// tests\StandIn.cs - a stand-in "emulator" for tests\start_real.ps1 (never shipped): prints what it was started with.
using System;
static class StandIn
{
    static int Main(string[] a)
    {
        Console.WriteLine("STANDIN exe=" + System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName);
        Console.WriteLine("STANDIN args=" + string.Join(" ", a));
        Console.WriteLine("STANDIN cwd=" + Environment.CurrentDirectory);
        foreach (var k in new[] { "EDEN_NX2_ONLINE_SERVER", "EDEN_NX2_BIND_IP", "EDEN_NX2_DUSK_SHARE", "EDEN_NX2_UDP_TRACE", "EDEN_NX2_PLUGIN", "SDL_AUDIODRIVER", "EDEN_NATIVE_X", "DUSK_GDB_MAX_HITS" })
            Console.WriteLine("STANDIN " + k + "=" + (Environment.GetEnvironmentVariable(k) ?? "<unset>"));
        Console.Error.WriteLine("STANDIN stderr line");
        return 3;
    }
}
