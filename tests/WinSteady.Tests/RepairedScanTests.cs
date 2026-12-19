using WinSteady.Core;
using Xunit;

namespace WinSteady.Tests;

public class RepairedScanTests
{
    static Evidence Record(string module, Health health, string detail, int hour) =>
        new(module, "local", health, "Maintenance record", detail, new DateTimeOffset(2026, 12, 17, hour, 0, 0, TimeSpan.Zero));

    static Summary Published(params Evidence[] checks) => new(DateTimeOffset.UtcNow, [.. checks], [], null);

    [Fact]
    public void DamageRepairedLaterIsSettled()
    {
        var scan = Record("ScanHealth", Health.Warning, "Completed · Repairable corruption · Last attempted x · Waiting", 2);
        var repair = Record("RestoreHealth", Health.Healthy, "Repaired · Corrupt Windows components were found and repaired. · Last attempted y", 3);
        var shown = Published().WithPublished(Published(scan, repair)).Checks.Single(x => x.Module == "ScanHealth");
        Assert.Equal(Health.Healthy, shown.Health);
        Assert.Contains("Corruption was found, then repaired.", shown.Detail);
    }

    [Fact]
    public void DamageFoundAfterTheRepairStays()
    {
        var repair = Record("RestoreHealth", Health.Healthy, "Repaired · done", 2);
        var scan = Record("ScanHealth", Health.Warning, "Completed · Repairable corruption · Last attempted x", 3);
        var shown = Published().WithPublished(Published(scan, repair)).Checks.Single(x => x.Module == "ScanHealth");
        Assert.Equal(Health.Warning, shown.Health);
    }
}

public class RestorePointDeclinedTests
{
    static readonly Request Point = new(Job.RestorePoint, Manual: false, Approved: false);

    [Fact]
    public void ProtectionOffIsSkippedNotFailed()
    {
        var r = WinSteady.Windows.Recovery.Declined(Point, 1058);
        Assert.Equal(Outcome.Skipped, r.Status);
        Assert.Contains("System Protection is off", r.Detail);
    }

    [Fact]
    public void OtherErrorsStillFail() => Assert.Equal(Outcome.Failed, WinSteady.Windows.Recovery.Declined(Point, 5).Status);
}

public class BlockedPeriodTests
{
    // The task tries every 2 hours all day, so only a period covering all 12 tries stops it.
    [Fact]
    public void PeriodCoveringEveryTryIsFlagged() =>
        Assert.True(Gate.BlocksEveryAttempt(new Settings { Maintenance = new(6, 0), BlockWindow = true, BlockedStart = new(5, 0), BlockedEnd = new(4, 1) }));

    [Fact]
    public void FinalAttemptAtEndOfBlockIsAllowed() =>
        Assert.False(Gate.BlocksEveryAttempt(new Settings { Maintenance = new(6, 0), BlockWindow = true, BlockedStart = new(5, 0), BlockedEnd = new(4, 0) }));

    [Fact]
    public void LongEveningBlockLeavesLaterTries() =>
        Assert.False(Gate.BlocksEveryAttempt(new Settings { Maintenance = new(6, 0), BlockWindow = true, BlockedStart = new(5, 0), BlockedEnd = new(14, 1) }));

    [Fact]
    public void PeriodAcrossMidnightIsChecked() =>
        Assert.True(Gate.BlocksEveryAttempt(new Settings { Maintenance = new(22, 0), BlockWindow = true, BlockedStart = new(21, 0), BlockedEnd = new(20, 1) }));

    [Fact]
    public void SwitchedOffNeverBlocks() =>
        Assert.False(Gate.BlocksEveryAttempt(new Settings { Maintenance = new(6, 0), BlockWindow = false, BlockedStart = new(0, 0), BlockedEnd = new(23, 0) }));
}

public class BatteryTests
{
    static byte[] Caps(byte batteries, byte shortTerm) { var c = new byte[76]; c[30] = batteries; c[31] = shortTerm; return c; }
    [Fact] public void LaptopHasBattery() => Assert.True(WinSteady.Windows.PowerState.HasBattery(Caps(1, 0)));
    [Fact] public void DesktopHasNone() => Assert.False(WinSteady.Windows.PowerState.HasBattery(Caps(0, 0)));
    [Fact] public void DesktopOnUpsHasNone() => Assert.False(WinSteady.Windows.PowerState.HasBattery(Caps(1, 1)));
    [Fact] public void UnknownKeepsEverything() => Assert.True(WinSteady.Windows.PowerState.HasBattery(null));
}

public class BusyCpuTests
{
    [Fact] public void OffByDefault() => Assert.Equal(0, new Settings().MaxCpuPercent);
    [Fact] public void OffIsValid() => new Settings { MaxCpuPercent = 0 }.Validate();
    [Fact] public void NegativeIsRejected() => Assert.Throws<InvalidDataException>(() => new Settings { MaxCpuPercent = -1 }.Validate());
}

public class SlowReadingTests
{
    static Evidence At(string module, double hours) => new(module, "machine", Health.Healthy, "x", "x", DateTimeOffset.UtcNow.AddHours(-hours));
    [Fact] public void RecoveryReadingFromTwoDaysAgoIsCurrent() => Assert.False(At("WinRE", 48).Expired(DateTimeOffset.UtcNow));
    [Fact] public void OrdinaryReadingFromTwoDaysAgoIsOld() => Assert.True(At("SMART", 48).Expired(DateTimeOffset.UtcNow));
    [Fact] public void RecoveryReadingAfterThreeMonthsIsOld() => Assert.True(At("WinRE", 24 * 92).Expired(DateTimeOffset.UtcNow));
}

public class PastEventTests
{
    [Fact] public void OldShutdownIsNotStale() =>
        Assert.False(new Evidence("Unexpected shutdown", "machine", Health.Warning, "x", "x", DateTimeOffset.UtcNow.AddDays(-17)).Expired(DateTimeOffset.UtcNow));
}

public class DefaultChoicesTests
{
    [Fact] public void DefenderScansStartOff() { var s = new Settings(); Assert.Equal(0, s.DefenderScanDays); Assert.Equal(0, s.DefenderFullScanDays); }
    [Fact] public void OnlyOnAcStartsOn() => Assert.True(new Settings().OnlyOnAc);
}
