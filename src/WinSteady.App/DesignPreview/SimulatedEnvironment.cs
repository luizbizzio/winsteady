namespace WinSteady.Windows
{
    internal static class PowerState
    {
        internal static bool HasBattery() => true;
    }
}

namespace WinSteady.App
{
    public partial class MainWindow
    {
        internal sealed record TempCleaned(DateTimeOffset At, int Files, long Bytes);
        internal static TempCleaned? LastTempCleanup() => null;
        void StartTempCleanup() { }
    }
}
