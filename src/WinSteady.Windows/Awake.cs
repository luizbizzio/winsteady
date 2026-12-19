using System.Runtime.InteropServices;

namespace WinSteady.Windows;

// Keeps the PC from sleeping while maintenance runs, so a long SFC, DISM or Defender scan is not left paused for days.
// Only on mains: on battery the PC sleeps as usual. The screen still turns off. Released as soon as maintenance ends.
internal sealed partial class Awake : IDisposable
{
    const uint Continuous = 0x80000000, SystemRequired = 0x00000001;
    [LibraryImport("kernel32.dll")]
    private static partial uint SetThreadExecutionState(uint flags);

    readonly ManualResetEventSlim stop = new();
    readonly Thread thread;

    Awake(TimeSpan check)
    {
        // The request belongs to the thread that makes it, so one thread makes it, checks the power line and drops it.
        thread = new Thread(() =>
        {
            try
            {
                do SetThreadExecutionState(Continuous | (Mains() ? SystemRequired : 0));
                while (!stop.Wait(check));
            }
            finally { SetThreadExecutionState(Continuous); }
        }) { IsBackground = true };
        thread.Start();
    }
    internal static Awake Start() => new(TimeSpan.FromMinutes(1));

    static bool Mains() => Power.GetSystemPowerStatus(out var s) != 0 && Power.OnMains(s) == true;

    public void Dispose()
    {
        stop.Set();
        thread.Join(TimeSpan.FromSeconds(5));
    }
}
