using WinSteady.Core;
namespace WinSteady.Tests;

public class Foundation
{
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"Version\":2}")]
    [InlineData("{\"Version\":1,\"Version\":1}")]
    [InlineData("{\"Command\":\"anything\"}")]
    [InlineData("{\"TempDays\":1}")]
    [InlineData("{\"RestartDays\":7,\"WindowStart\":null}")]
    public void Rejects(string json) => Assert.ThrowsAny<Exception>(() => Wire.Read<Settings>(json).Validate());

    // Settings saved by 1.0.0 (a real PC) must still load: invalid settings would stop every scheduled run.
    [Fact]
    public void SettingsSavedByTheFirstReleaseStillLoad()
    {
        const string saved = """{"Version":1,"Maintenance":"06:00:00","WeeklyDays":14,"RestoreHealthPolicy":"Smart","ScanHealthDays":3,"SfcDays":3,"CheckDiskDays":14,"RetrimDays":3,"DefragDays":7,"ComponentCleanupDays":30,"DefenderScanDays":0,"DefenderFullScanDays":0,"CleanupDays":7,"TempDays":7,"ErrorDays":30,"LogDays":60,"HistoryDays":365,"WarningGiB":50,"CriticalGiB":25,"WarningPercent":10,"CriticalPercent":5,"RetryLimit":3,"RestartDays":0,"WindowStart":"03:00:00","WindowEnd":"12:00:00","IdleMinutes":120,"CountdownMinutes":15,"MaxCpuPercent":0,"HibernateMinutes":180,"HibernateBatteryMinutes":120,"OnlyOnAc":true,"Automatic":true,"BlockWindow":false,"BlockedStart":"18:00:00","BlockedEnd":"23:00:00","RestorePoints":true,"NotifySuccess":false,"AllowWindowsUpdateSource":true}""";
        Wire.Read<Settings>(saved).Validate();
    }
    [Fact] public void ConfigRoundTrip() => Assert.Equal(new Settings(), Wire.Read<Settings>(Wire.Json(new Settings())));
    [Fact]
    public void JournalAndLock()
    {
        var dir = Directory.CreateTempSubdirectory("WinSteady-Test-");
        try
        {
            var store = new SecureStore(dir.FullName);
            using var guard = store.Acquire();
            Assert.Throws<IOException>(() => store.Acquire());
            store.Put("history.json", new History());
            Assert.Equal(1, store.Load().Version);
            store.Begin(new(new(Job.Sfc), Outcome.Running, Health.Unknown, ""));
            Assert.Throws<InvalidDataException>(() => store.Load());
            store.Commit(new History());
            Assert.Equal(1, store.Load().Version);
            Assert.Throws<InvalidDataException>(() => store.Put("../test.json", new History()));
            File.WriteAllText(Path.Combine(dir.FullName, "history.json"), "{");
            // The copy from the previous save stands in; with none left, the damage is reported.
            Assert.Equal(1, store.Load().Version);
            File.Delete(Path.Combine(dir.FullName, "history.json.last"));
            Assert.Throws<System.Text.Json.JsonException>(() => store.Load());
        }
        finally { dir.Delete(true); }
    }
    [Fact]
    public void CriticalOverridesApproval() =>
        Assert.Equal(Permit.Block, Policy.Decide(new(Job.Fix, "os", true, true), new(true, true, true, false, false, true, false, false)).Permit);
}
