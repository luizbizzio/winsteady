using WinSteady.Core;
using WinSteady.Windows;
namespace WinSteady.Tests;

public class Cycles : IPreflight, IJournal, IExecutor
{
    [Fact]
    public void EarlyRepairFailureRespectsBackoffThenRetries()
    {
        Recent(Job.RestoreHealth);
        Recent(Job.Cleanup);
        var old = h.Get(new(Job.RestoreHealth)).Success;
        scan = Health.Warning;
        fail = true;
        Engine().Run(new());
        var repair = h.Get(new(Job.RestoreHealth));
        Assert.Equal(old, repair.Success);
        Assert.NotNull(repair.Retry);
        calls.Clear();
        Engine().Run(new());
        Assert.Empty(calls);
        repair.Retry = DateTimeOffset.UtcNow.AddSeconds(-1);
        fail = false;
        Engine().Run(new());
        Assert.Equal(new[] { Job.RestoreHealth, Job.Sfc }, calls);
        Assert.True(h.Get(new(Job.RestoreHealth)).Success > old);
    }
    readonly History h = new();
    readonly List<Job> calls = [];
    Health scan = Health.Healthy;
    bool fail;
    public Safety Inspect(Request r) => new(true, false, true, false, false, true, false, false);
    void IJournal.Begin(Result r) { }
    void IJournal.Commit(History state) { }
    public Result Execute(Request r, Settings cfg)
    {
        calls.Add(r.Job);
        return new(r, r.Job == Job.RestoreHealth && fail ? Outcome.Failed : Outcome.Completed, r.Job == Job.ScanHealth ? scan : Health.Healthy, "");
    }
    // The behaviour these tests were written against, independent of what a new install turns on.
    static readonly Settings Old = new() { SfcDays = 0, CheckDiskDays = 0, RetrimDays = 0, ComponentCleanupDays = 0, ScanHealthDays = 7, CleanupDays = 7, WeeklyDays = 7, RestorePoints = false };

    Cycle Engine() => new(Old, h, TimeProvider.System, this, this, this);
    void Recent(Job j) => h.Record(new(new(j), Outcome.Completed, Health.Healthy, "") { Ended = DateTimeOffset.UtcNow.AddDays(-2) }, TimeZoneInfo.Local, new());
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void RepairRequiresComponentStoreEvidence(bool corruption, bool failed)
    {
        if (corruption) scan = Health.Warning;
        fail = failed;
        Recent(Job.Cleanup);
        Engine().Run(new());
        var expected = new List<Job> { Job.ScanHealth };
        if (corruption) expected.AddRange([Job.RestoreHealth, Job.Sfc]);
        Assert.Equal(expected, calls);
        if (failed) Assert.Null(h.Get(new(Job.RestoreHealth)).Success);
        if (!failed) { Engine().Run(new()); Assert.Equal(expected, calls); }
    }
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void ExhaustedRetryDoesNotRunEvenAfterNewCorruptionEvidence(int limit)
    {
        var config = Old with { RetryLimit = limit };
        var now = DateTimeOffset.UtcNow;
        var job = new Request(Job.RestoreHealth);
        for (int i = 0; i <= limit; i++)
        {
            var at = now.AddDays(-20 + i);
            h.Record(new(job, Outcome.Failed, Health.Unknown, "") { Started = at, Ended = at }, TimeZoneInfo.Utc, config);
        }
        var stamp = h.Get(job);
        Assert.Null(stamp.Retry);
        stamp.Retry = now.AddDays(-1); // Old v1 history may still contain the former daily retry.
        Assert.False(Calendar.Due(stamp, true, now.AddDays(90), TimeZoneInfo.Utc, config));
        scan = Health.Warning;
        new Cycle(config, h, TimeProvider.System, this, this, this).Run(new());
        Assert.Contains(Job.ScanHealth, calls);
        Assert.DoesNotContain(Job.RestoreHealth, calls);
    }

    [Fact]
    public void FollowUpCannotBypassAutomaticRetryExhaustion()
    {
        var config = Old with { RetryLimit = 0 };
        h.SfcOwed = DateTimeOffset.UtcNow.AddDays(-4);
        var now = DateTimeOffset.UtcNow.AddDays(-3);
        h.Record(new(new(Job.Sfc), Outcome.Failed, Health.Unknown, "") { Started = now, Ended = now }, TimeZoneInfo.Utc, config);
        new Cycle(config, h, TimeProvider.System, this, this, this).Run(new());
        Assert.DoesNotContain(Job.Sfc, calls);
        Assert.NotNull(h.SfcOwed);
    }

    [Fact]
    public void DiskAndRetrimHaveNoAutomaticPeriodicScheduleByDefault()
    {
        Recent(Job.ScanHealth);
        Recent(Job.Cleanup);
        var i = new Inventory();
        i.Volumes.Add(SafetyTests.Os with { Ssd = true, SupportsTrim = true });
        Engine().Run(i);
        Assert.Empty(calls);
        new Cycle(Old with { CheckDiskDays = 1, RetrimDays = 7, SfcDays = 7 }, h, TimeProvider.System, this, this, this).Run(i);
        Assert.Equal([Job.CheckDisk, Job.Sfc, Job.Retrim], calls);
    }
    [Fact]
    public void DailySfcDoesNotForceWeeklyDismOrRepeatOnSameDay()
    {
        Recent(Job.ScanHealth);
        Recent(Job.Sfc);
        var cfg = Old with { SfcDays = 1, ScanHealthDays = 7, CleanupDays = 0 };
        var cycle = new Cycle(cfg, h, TimeProvider.System, this, this, this);
        cycle.Run(new());
        cycle.Run(new());
        Assert.Equal([Job.Sfc], calls);
    }

    [Fact]
    public void ForcedRunDoesNotWaitForTheSchedule()
    {
        Recent(Job.ScanHealth);
        Recent(Job.Sfc);
        Recent(Job.Cleanup);
        var cfg = Old with { SfcDays = 30, ScanHealthDays = 30, CleanupDays = 30, RetrimDays = 0, CheckDiskDays = 0 };
        new Cycle(cfg, h, TimeProvider.System, this, this, this).Run(new());
        Assert.Empty(calls);
        new Cycle(cfg, h, TimeProvider.System, this, this, this).Run(new(), force: true);
        Assert.Contains(Job.Sfc, calls);
        Assert.Contains(Job.Cleanup, calls);
        Assert.DoesNotContain(Job.Retrim, calls);
    }

    [Fact]
    public void CleanupHasIndependentIntervalAndReadsLegacyPolicy()
    {
        var legacy = Wire.Read<Settings>("""{"Version":1,"WeeklyDays":1,"CleanupDays":1,"SfcDays":0,"CheckDiskDays":0,"RetrimDays":0,"ComponentCleanupDays":0,"RestorePoints":false}""");
        Recent(Job.ScanHealth);
        Recent(Job.Cleanup);
        var revised = SettingsEditor.Change(legacy, "CleanupDays", "30");
        new Cycle(revised, h, TimeProvider.System, this, this, this).Run(new());
        Assert.Empty(calls);
        new Cycle(legacy, h, TimeProvider.System, this, this, this).Run(new());
        Assert.Equal([Job.Cleanup], calls);
        Assert.Throws<ArgumentException>(() => SettingsEditor.Change(legacy, "CleanupDays", "91"));
    }

    [Theory]
    [InlineData("Weekly")]
    [InlineData("Monthly")]
    [InlineData("13")]
    public void PeriodicRepairReplacesDueScanAndDoesNotRepeat(string mode)
    {
        Settings cfg = Old with { RestoreHealthPolicy = mode, CleanupDays = 0, SfcDays = 1 };
        var cycle = new Cycle(cfg, h, TimeProvider.System, this, this, this);
        cycle.Run(new());
        Assert.Equal([Job.RestoreHealth, Job.Sfc], calls);
        calls.Clear();
        cycle.Run(new());
        Assert.DoesNotContain(Job.RestoreHealth, calls);
        Assert.DoesNotContain(Job.Sfc, calls);
    }

    [Fact]
    public void ManualOnlyDoesNotBlockManualFollowUp()
    {
        scan = Health.Warning;
        var cfg = Old with { RestoreHealthPolicy = "ManualOnly", CleanupDays = 0 };
        var cycle = new Cycle(cfg, h, TimeProvider.System, this, this, this);
        cycle.Run(new());
        Assert.Equal([Job.ScanHealth], calls);
        cycle.Run(new(), single: new(Job.RestoreHealth, Manual: true, Approved: true));
        Assert.Equal([Job.ScanHealth, Job.RestoreHealth, Job.Sfc], calls);
    }

    [Theory]
    [InlineData("Smart", true)]
    [InlineData("CorruptionOnly", false)]
    [InlineData("ManualOnly", false)]
    public void OnlySmartUsesConfirmedSfcFailureAfterCleanScan(string mode, bool shouldRepair)
    {
        var cfg = Old with { RestoreHealthPolicy = mode, CleanupDays = 0 };
        Recent(Job.ScanHealth);
        var at = DateTimeOffset.UtcNow.AddHours(-2);
        var result = IntegrityResults.Sfc(new(Job.Sfc), 1,
            "Windows Resource Protection found corrupt files but was unable to fix some of them.");
        h.Record(result with { Started = at.AddMinutes(-1), Ended = at }, TimeZoneInfo.Utc, cfg);
        new Cycle(cfg, h, TimeProvider.System, this, this, this).Run(new());
        if (shouldRepair) Assert.Equal([Job.RestoreHealth, Job.Sfc], calls);
        else Assert.Empty(calls);
    }

    [Fact]
    public void PeriodicRepairStillHonorsHardwareRisk()
    {
        var inventory = new Inventory();
        inventory.Add("Hardware", "machine", Health.Critical, "fixture", "risk");
        var cfg = Old with { RestoreHealthPolicy = "Weekly", CleanupDays = 0 };
        var results = new Cycle(cfg, h, TimeProvider.System, this, this, this).Run(inventory);
        Assert.Equal(Outcome.Deferred, Assert.Single(results).Status);
        Assert.Empty(calls);
    }

    [Fact]
    public void ManualAlwaysFollows()
    {
        Engine().Run(new(), single: new(Job.RestoreHealth, Manual: true));
        Assert.Equal(new[] { Job.RestoreHealth, Job.Sfc }, calls);
    }
    [Fact]
    public void NoWritesInPreview()
    {
        Engine().Run(new(), true);
        Assert.Empty(calls); Assert.Empty(h.Jobs);
    }
    [Fact]
    public void SafeTask()
    {
        var xml = Tasks.Definition(@"D:\Program Files\WinSteady\WinSteady.Cli.exe", false, new(10, 30));
        Assert.Contains("PT0S", xml); Assert.Contains("<WakeToRun>false", xml);
        Assert.DoesNotContain("powershell", xml);
        Assert.Throws<InvalidDataException>(() => Tasks.Definition("untrusted.exe", false, new()));
    }
    [Fact] public void UnknownCode() => Assert.Equal(Health.Unknown, IntegrityResults.Check(new(Job.CheckDisk), 91).Health);
    [Fact]
    public void Clock()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.False(Calendar.Due(new() { Success = now.AddDays(1) }, false, now, TimeZoneInfo.Utc, new()));
        Assert.Equal(new(2028, 2, 29), Calendar.NextMonth(new(2028, 1, 31), 31));
    }
}
