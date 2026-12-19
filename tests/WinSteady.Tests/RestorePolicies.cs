using WinSteady.Core;
using WinSteady.Windows;

namespace WinSteady.Tests;

public class RestorePolicies
{
    static readonly DateTimeOffset Now = new(2028, 2, 29, 12, 0, 0, TimeSpan.Zero);
    const int Corruption = unchecked((int)0x80073712);
    static string? Reason(Inventory inventory, History? history = null, Result? scan = null, string policy = "Smart") =>
        RestoreSchedule.Reason(new() { RestoreHealthPolicy = policy }, history ?? new(), inventory, scan, Now, TimeZoneInfo.Utc);

    [Fact]
    public void LegacyDefaultsToSmartAndEveryUiValueRoundTrips()
    {
        var cfg = Wire.Read<Settings>("""{"Version":1}""");
        Assert.Equal("Smart", cfg.RestoreHealthPolicy);
        foreach (var value in new[] { "Smart", "CorruptionOnly", "ManualOnly", "Weekly", "Monthly" }
            .Concat(Enumerable.Range(1, 90).Select(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture))))
        {
            var next = SettingsEditor.Change(cfg, "RestoreHealthPolicy", value);
            Assert.Equal(value, Wire.Read<Settings>(Wire.Json(next)).RestoreHealthPolicy);
        }
    }

    [Theory]
    [InlineData("0")]
    [InlineData("91")]
    [InlineData("07")]
    [InlineData("Always")]
    [InlineData("-1")]
    [InlineData("")]
    public void RejectsUnsupportedPolicies(string value) =>
        Assert.Throws<ArgumentException>(() => SettingsEditor.Change(new(), "RestoreHealthPolicy", value));

    [Fact]
    public void RepeatedUpdateErrorsNeedSameUpdateDistinctTimesAndNoResolution()
    {
        var i = new Inventory();
        var error = new UpdateAttempt(Guid.NewGuid(), Now.AddHours(-5), 4, Corruption);
        i.UpdateAttempts.AddRange([error, error, error with { Update = Guid.NewGuid() },
            error with { At = Now.AddDays(-8) }, error with { At = Now.AddDays(1) },
            error with { At = Now.AddHours(-4), HResult = unchecked((int)0x800F081F) }]);
        Assert.Null(Reason(i));
        i.UpdateAttempts.Add(error with { At = Now.AddHours(-3), HResult = unchecked((int)0x800F0831) });
        Assert.NotNull(Reason(i));
        Assert.Null(Reason(i, policy: "CorruptionOnly"));
        var h = new History();
        h.Record(new(new(Job.RestoreHealth), Outcome.Completed, Health.Healthy, "ok") { Ended = Now.AddHours(-1) },
            TimeZoneInfo.Utc, new());
        Assert.Null(Reason(i, h));
        i.UpdateAttempts.Add(error with { At = Now.AddHours(-2), ResultCode = 2, HResult = 0 });
        Assert.Null(Reason(i));
    }

    [Fact]
    public void GenericIncompleteAndStaleResultsCannotTriggerRepair()
    {
        var failure = new Result(new(Job.ScanHealth), Outcome.Failed, Health.Unknown, "failure", 5) { Ended = Now };
        Assert.Null(Reason(new(), scan: failure));
        Assert.NotNull(Reason(new(), scan: failure with { NativeCode = Corruption }));
        Assert.Null(Reason(new(), scan: failure with { NativeCode = Corruption, Ended = Now.AddDays(-8) }));
        Assert.Null(Reason(new(), scan: failure with { Health = Health.Critical }, policy: "Weekly"));
        Assert.Null(Reason(new(), scan: failure with { Status = Outcome.Inconclusive }));
        Assert.False(IntegrityResults.Sfc(new(Job.Sfc), 1, "unable to fix").UnrepairedFiles);
        Assert.False(IntegrityResults.SfcWithLog(new(Job.Sfc), new Output(1,
            "Windows Resource Protection found corrupt files but was unable to fix some of them.", false), -1).UnrepairedFiles);
    }

    [Fact]
    public void ScanThatCannotRunThreeTimesCountsAsDamage()
    {
        var h = new History();
        void Fail() => h.Record(new(new(Job.ScanHealth), Outcome.Failed, Health.Unknown, "fixture") { Started = Now.AddHours(-1), Ended = Now.AddHours(-1) }, TimeZoneInfo.Utc, new());
        Fail();
        Fail();
        Assert.Null(Reason(new(), h));
        Fail();
        Assert.Equal("ScanHealth could not run three times in a row", Reason(new(), h));
        Assert.Null(Reason(new(), h, policy: "CorruptionOnly"));
    }

    [Fact]
    public void InconclusiveProbeCannotClearNonRepairableState()
    {
        var h = new History();
        void Record(Outcome outcome, Health health) => h.Record(
            new(new(Job.ScanHealth), outcome, health, "fixture") { Started = Now, Ended = Now }, TimeZoneInfo.Utc, new());
        Record(Outcome.Completed, Health.Critical);
        Record(Outcome.Deferred, Health.Unknown);
        Assert.Null(Reason(new(), Wire.Read<History>(Wire.Json(h)), policy: "Weekly"));
        Record(Outcome.Completed, Health.Healthy);
        Assert.NotNull(Reason(new(), h, policy: "Weekly"));
    }

    [Fact]
    public void MonthlyUsesLocalCalendarAndPreservesRetryLimits()
    {
        var stamp = new Stamp { Success = new DateTimeOffset(2028, 1, 31, 20, 0, 0, TimeSpan.Zero) };
        var cfg = new Settings { RestoreHealthPolicy = "Monthly" };
        Assert.False(RestoreSchedule.PeriodicDue(cfg, stamp, Now.AddDays(-1), TimeZoneInfo.Utc));
        Assert.True(RestoreSchedule.PeriodicDue(cfg, stamp, Now, TimeZoneInfo.Utc));
        Assert.False(RestoreSchedule.PeriodicDue(cfg with { RestoreHealthPolicy = "30" }, stamp, Now, TimeZoneInfo.Utc));
        stamp.Failures = 4;
        Assert.False(RestoreSchedule.PeriodicDue(cfg, stamp, Now, TimeZoneInfo.Utc));
    }
}

public class UpdaterRules
{
    [Fact]
    public void SettingsFromTheFirstBuildStillLoad()
    {
        var old = Wire.Read<Settings>("""{"Version":1,"ShaderCache":false,"RecycleBin":false,"RecycleDays":30,"UseSmartctl":false,"SmartctlSha256":null,"TempDays":9}""");
        old.Validate();
        Assert.Equal(9, old.TempDays);
        Assert.DoesNotContain("Smartctl", Wire.Json(old));
        Assert.Throws<System.Text.Json.JsonException>(() => Wire.Read<Settings>("""{"Version":1,"Unknown":true}"""));
    }
    [Theory]
    [InlineData("0.1.0-preview.1", "v0.1.0-preview.2", true)]
    [InlineData("0.1.0-preview.9", "v0.1.0-preview.10", true)]
    [InlineData("0.1.0-preview.2", "v0.1.0", true)]
    [InlineData("0.1.0", "v0.1.0-preview.9", false)]
    [InlineData("0.1.0", "v0.1.0", false)]
    [InlineData("0.1.0", "v0.2.0", true)]
    [InlineData("0.2.0", "v0.1.9", false)]
    public void NewerVersionsAreRecognised(string current, string tag, bool newer) => Assert.Equal(newer, WinSteady.App.Updater.IsNewer(current, tag));

    [Fact]
    public void OnlyAWellFormedSha256IsAccepted()
    {
        string hash = new('a', 64);
        Assert.Equal(hash.ToUpperInvariant(), WinSteady.App.Updater.ParseChecksum($"{new string('b', 64)}  other.zip\r\n{hash}  WinSteady-Setup-x64.exe\r\n", "WinSteady-Setup-x64.exe"));
        Assert.Null(WinSteady.App.Updater.ParseChecksum("not a hash", "a.exe"));
        Assert.Null(WinSteady.App.Updater.ParseChecksum(new string('a', 63) + "  a.exe", "a.exe"));
    }
}

public class GateRules
{
    static readonly DateTimeOffset Noon = new(2028, 2, 29, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void NothingBlocksTheDefaultConfigurationOnAc() => Assert.Null(Gate.Reason(new(), Noon, TimeZoneInfo.Utc, onBattery: false));

    [Fact]
    public void TheDefaultSkipsTheAutomaticRunOnBattery() => Assert.NotNull(Gate.Reason(new(), Noon, TimeZoneInfo.Utc, onBattery: true));

    [Fact]
    public void PauseBlocksUntilItEnds()
    {
        var cfg = new Settings { PausedUntil = Noon.AddDays(1) };
        Assert.NotNull(Gate.Reason(cfg, Noon, TimeZoneInfo.Utc, false));
        Assert.Null(Gate.Reason(cfg, Noon.AddDays(1), TimeZoneInfo.Utc, false));
        Assert.Equal(0, (cfg with { PausedUntil = DateTimeOffset.UtcNow.AddDays(-1) }).PauseDays);
    }

    [Fact]
    public void BatteryOnlyMattersWhenAskedFor()
    {
        Assert.Null(Gate.Reason(new() { OnlyOnAc = false }, Noon, TimeZoneInfo.Utc, true));
        Assert.NotNull(Gate.Reason(new() { OnlyOnAc = true }, Noon, TimeZoneInfo.Utc, true));
        Assert.Null(Gate.Reason(new() { OnlyOnAc = true }, Noon, TimeZoneInfo.Utc, false));
    }

    [Theory]
    [InlineData("18:00", "23:00", "20:00", true)]
    [InlineData("18:00", "23:00", "23:00", false)]
    [InlineData("22:00", "02:00", "01:00", true)]
    [InlineData("22:00", "02:00", "12:00", false)]
    public void BlockedPeriodMayCrossMidnight(string start, string end, string at, bool blocked)
    {
        var cfg = new Settings { BlockWindow = true, BlockedStart = TimeOnly.Parse(start), BlockedEnd = TimeOnly.Parse(end) };
        var now = new DateTimeOffset(2028, 2, 29, 0, 0, 0, TimeSpan.Zero).Add(TimeOnly.Parse(at).ToTimeSpan());
        Assert.Equal(blocked, Gate.Reason(cfg, now, TimeZoneInfo.Utc, false) != null);
    }

    [Fact]
    public void EditorSetsAndClearsThePause()
    {
        var paused = SettingsEditor.Change(new(), "PauseDays", "7");
        Assert.InRange(paused.PauseDays, 7, 7);
        Assert.Null(SettingsEditor.Change(paused, "PauseDays", "0").PausedUntil);
        // Short pauses are given in hours.
        var hours = SettingsEditor.Change(new(), "PauseDays", "4h").PausedUntil!.Value - DateTimeOffset.UtcNow;
        Assert.InRange(hours.TotalHours, 3.9, 4.01);
        Assert.Throws<ArgumentException>(() => SettingsEditor.Change(new(), "PauseDays", "0h"));
        Assert.Throws<ArgumentException>(() => SettingsEditor.Change(new(), "PauseDays", "100h"));
        Assert.Throws<ArgumentException>(() => SettingsEditor.Change(new(), "PauseDays", "365"));
        Assert.Throws<ArgumentException>(() => SettingsEditor.Change(new Settings { BlockWindow = true }, "BlockedEnd", "18:00"));
    }

    [Fact]
    public void OnlyAChoiceMadeHereThatChangedIsRestored()
    {
        var choice = new SettingChange("FastStartup", "machine-1", "enabled", "disabled");
        Assert.True(choice.Drifted("enabled", "machine-1"));
        Assert.False(choice.Drifted("disabled", "machine-1"));
        Assert.False(choice.Drifted("enabled", "machine-2"));
    }

    [Fact]
    public void OnlyOldErrorReportsAreCleaned()
    {
        var now = DateTime.UtcNow;
        bool Old(string file, int days) => WinSteady.Windows.Cleanup.Eligible(WinSteady.Windows.Category.ErrorReports, file, 0, 1, now.AddDays(-days), now, new());
        Assert.True(Old("Mini120126-01.dmp", 31));
        Assert.False(Old("Mini120126-01.dmp", 5));
        Assert.False(Old("notes.docx", 400));
    }
}
