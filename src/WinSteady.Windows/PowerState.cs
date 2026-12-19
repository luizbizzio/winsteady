using System.Runtime.InteropServices;

namespace WinSteady.Windows;

public static class PowerState
{
    [DllImport("powrprof.dll")] static extern byte GetPwrCapabilities([Out] byte[] caps);
    static bool? battery;
    // A PC with a battery of its own: a laptop or tablet. A UPS also reports a battery, but a short-term one, so a desktop on a UPS is not counted.
    // SYSTEM_POWER_CAPABILITIES: SystemBatteriesPresent at byte 30, BatteriesAreShortTerm at 31 (winnt.h). If Windows cannot say, everything stays shown.
    public static bool HasBattery()
    {
        if (battery is { } known) return known;
        var caps = new byte[76];
        battery = HasBattery(GetPwrCapabilities(caps) != 0 ? caps : null);
        return battery.Value;
    }
    public static bool HasBattery(byte[]? caps) => caps == null || caps[30] == 1 && caps[31] == 0;

    [StructLayout(LayoutKind.Sequential)]
    struct Status { public byte AcLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public int BatteryLifeTime, BatteryFullLifeTime; }

    [DllImport("kernel32.dll")]
    static extern bool GetSystemPowerStatus(out Status status);

    // The early schedule gate skips known battery power. Per-job preflight also blocks unknown power.
    internal static bool OnBattery() => GetSystemPowerStatus(out var s) && s.AcLineStatus == 0;
}
