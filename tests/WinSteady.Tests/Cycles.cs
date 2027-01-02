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
    // DISM could not get its files (no internet) and SFC could not fix anything from the damaged store. The repair is
    // tried again on its own backoff, or Windows would stay damaged even after the connection is back.
    [Fact]
    public void FailedRepairIsTriedAgainWhenTheFollowingSfcFailsToo()
    {
        Recent(Job.Cleanup);
        scan = Health.Warning;
        fail = sfcFails = true;
        Engine().Run(new());
        Assert.Equal([Job.ScanHealth, Job.RestoreHealth, Job.Sfc], calls);
        Assert.Null(h.SfcOwed);
        calls.Clear();
        h.Get(new(Job.RestoreHealth)).Retry = h.Get(new(Job.Sfc)).Retry = DateTimeOffset.UtcNow.AddSeconds(-1);
        fail = sfcFails = false;
        Engine().Run(new());
        Assert.Equal([Job.RestoreHealth, Job.Sfc], calls);
    }
    // After a repair that worked, the files still owe a clean scan.
    [Fact]
    public void FailedSfcAfterAGoodRepairStaysOwed()
    {
        Recent(Job.Cleanup);
        scan = Health.Warning;
        sfcFails = true;
        Engine().Run(new());
        Assert.NotNull(h.SfcOwed);
    }
    // New damage found after that repair does not wait for the clean scan, which cannot come from a damaged store.
    [Fact]
    public void NewDamageIsRepairedWhileAnSfcIsOwed()
    {
        Recent(Job.Cleanup);
        scan = Health.Warning;
        sfcFails = true;
        Engine().Run(new());
        calls.Clear();
        var now = DateTimeOffset.UtcNow.AddSeconds(1);
        h.Record(new(new(Job.ScanHealth), Outcome.Completed, Health.Warning, "") { Started = now, Ended = now }, TimeZoneInfo.Local, Old);
        h.Get(new(Job.Sfc)).Retry = DateTimeOffset.UtcNow.AddSeconds(-1);
        var later = new Later();
        new Cycle(Old, h, later, this, this, this).Run(new() { Captured = later.GetUtcNow() });
        Assert.Equal([Job.RestoreHealth, Job.Sfc], calls);
    }
    // After the restart a repair asked for, the SFC it owes runs before anything repeats the repair.
    [Fact]
    public void TheOwedSfcGoesFirstAfterTheRestart()
    {
        Recent(Job.Cleanup);
        scan = Health.Warning;
        var now = DateTimeOffset.UtcNow;
        h.Record(new(new(Job.ScanHealth), Outcome.Completed, Health.Warning, "") { Started = now.AddHours(-4), Ended = now.AddHours(-4) }, TimeZoneInfo.Local, Old);
        h.Record(new(new(Job.RestoreHealth), Outcome.PendingRestart, Health.Unknown, "", Reboot: true) { Started = now.AddHours(-3), Ended = now.AddHours(-3) }, TimeZoneInfo.Local, Old);
        h.SfcOwed = now.AddHours(-3);
        h.ConfirmBoot(now.AddHours(-1), now);
        Engine().Run(new());
        Assert.Equal(Job.Sfc, calls[0]);
    }
    // With its tries used up, SFC waits an interval longer than a week. Its verdict still calls for the repair then.
    [Fact]
    public void AnOldSfcVerdictStillCallsForTheRepair()
    {
        var now = DateTimeOffset.UtcNow;
        var verdict = new Result(new(Job.Sfc), Outcome.Failed, Health.Warning, "") { Started = now.AddDays(-15), Ended = now.AddDays(-15), UnrepairedFiles = true };
        var config = Old with { SfcDays = 14, ScanHealthDays = 0, RetryLimit = 0 };
        h.Record(verdict, TimeZoneInfo.Local, config);
        Assert.Equal("SFC confirmed files it could not repair", RestoreSchedule.Reason(config, h, new(), null, now, TimeZoneInfo.Local));
        Assert.Null(RestoreSchedule.Reason(config, h, new(), null, now.AddDays(-10), TimeZoneInfo.Local));
    }
    sealed class Later : TimeProvider { public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddMinutes(1); }
    // A repair that finished after a restart does not read "Restart required" for the rest of the year.
    [Fact]
    public void AFullBootSettlesTheHistoryTooNotOnlyTheSchedule()
    {
        var now = DateTimeOffset.UtcNow;
        var repair = new Result(new(Job.RestoreHealth), Outcome.PendingRestart, Health.Unknown, "", Reboot: true) { Started = now.AddHours(-3), Ended = now.AddHours(-2) };
        h.Record(repair, TimeZoneInfo.Local, Old);
        h.ConfirmBoot(now.AddHours(-1), now);
        var listed = Assert.Single(h.Recent);
        Assert.Equal((repair.Id, Outcome.Skipped), (listed.Id, listed.Status));
        Assert.Equal(h.Get(repair.Action).Last, listed);
    }
    // A run while the clock was years ahead must not stop maintenance until that date.
    [Fact]
    public void TimesFromAWrongClockCountFromNow()
    {
        var now = DateTimeOffset.UtcNow;
        var ahead = now.AddDays(900);
        Recent(Job.Cleanup);
        var kept = h.Get(new(Job.Cleanup)).Success;
        h.Record(new(new(Job.Sfc), Outcome.Completed, Health.Healthy, "") { Started = ahead, Ended = ahead }, TimeZoneInfo.Local, Old);
        h.Record(new(new(Job.ScanHealth), Outcome.Failed, Health.Unknown, "") { Started = ahead, Ended = ahead }, TimeZoneInfo.Local, Old);
        h.LastCycle = h.LastRecovery = ahead;
        h.Trends.Add(new("Disk", "x", Health.Critical, "s", "d", ahead));
        h.CorrectClock(now, TimeZoneInfo.Local);
        Assert.Null(h.LastCycle);
        Assert.Null(h.LastRecovery);
        Assert.Empty(h.CriticalHolds(now));
        Assert.Equal(now, h.Get(new(Job.Sfc)).Success);
        Assert.Equal(kept, h.Get(new(Job.Cleanup)).Success);
        Assert.All(h.Recent, r => Assert.True(r.Ended <= now && r.Started <= r.Ended));
        Assert.False(Calendar.AutomaticHold(h.Get(new(Job.ScanHealth)), Old, now));
        // A clock a few hours off, as in a PC shared with another system, is left alone.
        h.LastCycle = now.AddHours(5);
        h.CorrectClock(now, TimeZoneInfo.Local);
        Assert.NotNull(h.LastCycle);
    }
    readonly History h = new();
    readonly List<Job> calls = [];
    bool sfcFails;
    Health scan = Health.Healthy;
    bool fail;
    public Safety Inspect(Request r) => new(true, false, true, false, false, true, false, false);
    void IJournal.Begin(Result r) { }
    void IJournal.Commit(History state) { }
    public Result Execute(Request r, Settings cfg)
    {
        calls.Add(r.Job);
        if (r.Job == Job.Sfc && sfcFails) return new(r, Outcome.Failed, Health.Warning, "") { UnrepairedFiles = true };
        return new(r, r.Job == Job.RestoreHealth && fail ? Outcome.Failed : Outcome.Completed, r.Job == Job.ScanHealth ? scan : Health.Healthy, "");
    }
    // The behaviour these tests were written against, independent of what a new install turns on.
    static readonly Settings Old = new() { SfcDays = 0, CheckDiskDays = 0, RetrimDays = 0, ComponentCleanupDays = 0, ScanHealthDays = 7, CleanupDays = 7, WeeklyDays = 7, RestorePoints = false };

    Cycle Engine() => new(Old, h, TimeProvider.System, this, this, this);
    void Recent(Job j) => h.Record(new(new(j), Outcome.Completed, Health.Healthy, "") { Ended = DateTimeOffset.UtcNow.AddDays(-2) }, TimeZoneInfo.Local, new());
    // A restart owed by an earlier repair holds the repairs, not cleanup or the rest.
    [Fact]
    public void PendingRestartStillRunsLightJobs()
    {
        h.Record(new(new(Job.ComponentCleanup), Outcome.PendingRestart, Health.Unknown, "", Reboot: true) { Started = DateTimeOffset.UtcNow.AddHours(-2), Ended = DateTimeOffset.UtcNow.AddHours(-1) }, TimeZoneInfo.Local, new());
        Engine().Run(new());
        Assert.Equal([Job.Cleanup], calls);
    }
    // Running one light job by hand is not refused because a repair waits for a restart.
    [Fact]
    public void PendingRestartStillAllowsALightJobByHand()
    {
        h.Record(new(new(Job.ComponentCleanup), Outcome.PendingRestart, Health.Unknown, "", Reboot: true) { Started = DateTimeOffset.UtcNow.AddHours(-2), Ended = DateTimeOffset.UtcNow.AddHours(-1) }, TimeZoneInfo.Local, new());
        Engine().Run(new(), single: new(Job.DefenderScan, Manual: true, Approved: true));
        Assert.Equal([Job.DefenderScan], calls);
        var held = Engine().Run(new(), single: new(Job.Sfc, Manual: true, Approved: true));
        Assert.Equal(Outcome.Deferred, Assert.Single(held).Status);
    }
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
    public void ExhaustedRetryWaitsItsIntervalEvenAfterNewCorruptionEvidence(int limit)
    {
        var config = Old with { RetryLimit = limit };
        var now = DateTimeOffset.UtcNow;
        var job = new Request(Job.RestoreHealth);
        for (int i = 0; i <= limit; i++)
        {
            var at = now.AddHours(-limit - 1 + i);
            h.Record(new(job, Outcome.Failed, Health.Unknown, "") { Started = at, Ended = at }, TimeZoneInfo.Utc, config);
        }
        var stamp = h.Get(job);
        Assert.Null(stamp.Retry);
        Assert.True(Calendar.AutomaticHold(stamp, config, now.AddDays(6)));
        Assert.False(Calendar.AutomaticHold(stamp, config, now.AddDays(7)));
        scan = Health.Warning;
        new Cycle(config, h, TimeProvider.System, this, this, this).Run(new());
        Assert.Contains(Job.ScanHealth, calls);
        Assert.DoesNotContain(Job.RestoreHealth, calls);
    }

    // The PC is on all day and a job takes minutes. It must run every N days at the daily time, never N + 1.
    [Theory]
    [InlineData(1, 6, 0)]
    [InlineData(3, 6, 0)]
    [InlineData(7, 6, 0)]
    [InlineData(14, 6, 0)]
    [InlineData(30, 6, 0)]
    [InlineData(1, 23, 58)]
    [InlineData(3, 23, 58)]
    [InlineData(7, 0, 0)]
    public void IntervalKeepsTheDailyTime(int days, int hour, int minute)
    {
        var config = new Settings { Maintenance = new(hour, minute) };
        var job = new Request(Job.ScanHealth);
        var history = new History();
        var first = new DateTimeOffset(2026, 11, 1, hour, minute, 14, TimeSpan.Zero);
        for (int day = 0; day <= days * 4; day++)
        {
            // The start varies by a few seconds from day to day.
            var at = first.AddDays(day).AddSeconds(-(day % 10));
            bool due = Calendar.Due(history.Get(job), days, at, TimeZoneInfo.Utc, config);
            Assert.Equal(day % days == 0, due);
            if (due)
                history.Record(new(job, Outcome.Completed, Health.Healthy, "") { Started = at, Ended = at.AddMinutes(4) }, TimeZoneInfo.Utc, config);
            // The repeats later the same day find nothing to do.
            Assert.False(Calendar.Due(history.Get(job), days, at.AddHours(2), TimeZoneInfo.Utc, config) && day % days == 0);
        }
    }

    // The quick retries of a failed job end hours after the daily time. The extra try still comes on the day it is due.
    [Fact]
    public void ExhaustedJobTriesAgainAtTheDailyTime()
    {
        var config = Old with { RetrimDays = 3, Maintenance = new(6, 0) };
        var job = new Request(Job.Retrim, SafetyTests.Os.Id);
        var daily = new DateTimeOffset(2026, 11, 1, 6, 0, 10, TimeSpan.Zero);
        var history = new History();
        foreach (double hours in new[] { 0, 2, 4, 10 })
            history.Record(new(job, Outcome.Failed, Health.Unknown, "") { Started = daily.AddHours(hours), Ended = daily.AddHours(hours) }, TimeZoneInfo.Utc, config);
        Assert.False(Calendar.Due(history.Get(job), 3, daily.AddDays(2), TimeZoneInfo.Utc, config));
        Assert.True(Calendar.Due(history.Get(job), 3, daily.AddDays(3), TimeZoneInfo.Utc, config));
    }

    // A passing problem must not stop maintenance for good: after its interval the job gets one more try.
    [Fact]
    public void ExhaustedJobTriesAgainAfterItsInterval()
    {
        var config = Old with { RetrimDays = 3 };
        var now = DateTimeOffset.UtcNow;
        var job = new Request(Job.Retrim, SafetyTests.Os.Id);
        for (int i = 0; i <= config.RetryLimit; i++)
        {
            var at = now.AddDays(-4).AddHours(i);
            h.Record(new(job, Outcome.Failed, Health.Unknown, "") { Started = at, Ended = at }, TimeZoneInfo.Utc, config);
        }
        var stamp = h.Get(job);
        Assert.True(Calendar.Due(stamp, 3, now, TimeZoneInfo.Utc, config));
        Assert.False(Calendar.Due(stamp, 3, now.AddDays(-1.5), TimeZoneInfo.Utc, config));
        // A failed extra try waits a full interval again.
        h.Record(new(job, Outcome.Failed, Health.Unknown, "") { Started = now, Ended = now }, TimeZoneInfo.Utc, config);
        Assert.False(Calendar.Due(h.Get(job), 3, now.AddDays(2), TimeZoneInfo.Utc, config));
        Assert.True(Calendar.Due(h.Get(job), 3, now.AddDays(3), TimeZoneInfo.Utc, config));
        // Interrupted work still waits for review.
        h.Record(new(job, Outcome.Interrupted, Health.Unknown, "") { Started = now, Ended = now }, TimeZoneInfo.Utc, config);
        Assert.False(Calendar.Due(h.Get(job), 3, now.AddDays(30), TimeZoneInfo.Utc, config));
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
    public void CheckDiskExitCodes()
    {
        Assert.True(IntegrityResults.Check(new(Job.CheckDisk), 2).Success);
        Assert.Equal(Health.Healthy, IntegrityResults.Check(new(Job.CheckDisk), 2).Health);
        Assert.Equal(Outcome.Failed, IntegrityResults.Check(new(Job.CheckDisk), 3).Status);
    }
    [Fact]
    public void Clock()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.False(Calendar.Due(new() { Success = now.AddDays(1) }, false, now, TimeZoneInfo.Utc, new()));
        Assert.Equal(new(2028, 2, 29), Calendar.NextMonth(new(2028, 1, 31), 31));
    }
}
