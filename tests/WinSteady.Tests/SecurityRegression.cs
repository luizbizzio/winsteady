using WinSteady.Core;
using WinSteady.Windows;
using WinSteady.Notifications;
namespace WinSteady.Tests;

public class SecurityRegression
{
    [Fact]
    public void TrustedProcess()
    {
        string input = "D:\\sample one\\ä 你 \" --fake";
        var p = Native.StartInfo(Tool.Dism, input);
        Assert.True(Path.IsPathFullyQualified(p.FileName));
        Assert.False(p.UseShellExecute);
        Assert.Equal(input, Assert.Single(p.ArgumentList));
        Assert.DoesNotContain("DOTNET_STARTUP_HOOKS", p.Environment.Keys);
        Assert.Equal(input, Wire.Read<Request>(Wire.Json(new Request(Job.ScanHealth, input))).Target);
    }
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void SfcRepairIsReportedAsRepaired(int code)
    {
        var result = IntegrityResults.Sfc(new(Job.Sfc), code,
            "Beginning system scan.\r\nWindows Resource Protection found corrupt files and successfully repaired them.\r\nFor online repairs, details are included in the CBS log file.");
        Assert.Equal(Outcome.Repaired, result.Status);
        Assert.Equal(Health.Healthy, result.Health);
        Assert.True(result.Success);
        Assert.False(result.UnrepairedFiles);
        Assert.Contains("repaired", result.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SfcPartialRepairStaysAFailure()
    {
        var result = IntegrityResults.Sfc(new(Job.Sfc), 1,
            "Windows Resource Protection found corrupt files and successfully repaired them.\r\nWindows Resource Protection found corrupt files but was unable to fix some of them.");
        Assert.Equal(Outcome.Failed, result.Status);
        Assert.True(result.UnrepairedFiles);
    }

    [Fact] public void EmptyHistoryFailClosed() => Assert.Throws<System.Text.Json.JsonException>(() => Wire.Read<History>("{}"));
    [Fact]
    public void NoAutoOffline()
    {
        Safety s = new(true, false, true, false, false, true, false, false);
        Assert.Equal(Permit.Manual, Policy.Decide(new(Job.Fix), s).Permit);
        Assert.Equal(Permit.Manual, Policy.Decide(new(Job.BadClusters), s).Permit);
        Assert.Equal(Permit.Manual, Policy.Decide(new(Job.Surface), s).Permit);
        Assert.Equal(Permit.Approval, Policy.Decide(new(Job.Fix, Manual: true), s).Permit);
    }
    [Fact]
    public void RateLimit()
    {
        History h = new(); var now = DateTimeOffset.UtcNow;
        h.Notices["ssd"] = now;
        Assert.False(Messages.Due(h, "ssd", now.AddMinutes(2), true));
        Assert.True(Messages.Due(h, "ssd", now.AddDays(1), true));
    }
    [Fact]
    public void UnknownSfc()
    {
        var result = IntegrityResults.Sfc(new(Job.Sfc), 0, "Unbekannter Text");
        Assert.Equal(Health.Unknown, result.Health);
        Assert.Equal(Outcome.Inconclusive, result.Status);
        Assert.False(result.Success);
        var now = DateTimeOffset.UtcNow;
        var history = new History { SfcOwed = now.AddDays(-1) };
        history.Record(result with { Started = now, Ended = now }, TimeZoneInfo.Utc, new());
        Assert.Null(history.Get(result.Action).Success);
        Assert.Null(history.SfcOwed);
        Assert.Equal(12, OperationExit.Code([result]));
        var historical = result with { Status = Outcome.Completed };
        Assert.False(historical.Success);
        Assert.Equal(12, OperationExit.Code([historical]));
    }
    // A Windows in another language prints the SFC verdict in that language. CBS.log stays English.
    [Fact]
    public void LocalizedSfcUsesCleanCbsRecord()
    {
        string[] clean = [
            "2026-12-17 17:56:12, Info CSI 00000352 [SR] Verifying 100 components",
            "2026-12-17 17:56:12, Info CSI 00000353 [SR] Verify complete",
            "2026-12-17 17:56:12, Info CSI 00000354 [SR] Repairing 0 components",
            "2026-12-17 17:56:12, Info CSI 00000356 [SR] Repair complete"];
        const string german = "Der Windows-Ressourcenschutz hat keine Integritätsverletzungen gefunden.";
        var inconclusive = IntegrityResults.Sfc(new(Job.Sfc), 0, german);
        var result = IntegrityResults.FromCbs(inconclusive, 0, german, clean);
        Assert.True(result.Success);
        Assert.Equal(Health.Healthy, result.Health);
        // Anything short of a finished, clean record stays inconclusive.
        Assert.False(IntegrityResults.FromCbs(inconclusive, 1, german, clean).Success);
        Assert.False(IntegrityResults.FromCbs(inconclusive, 0, german, clean[..2]).Success);
        Assert.False(IntegrityResults.FromCbs(inconclusive, 0, german, [.. clean, "x [SR] Repairing 1 components"]).Success);
        Assert.False(IntegrityResults.FromCbs(inconclusive, 0, german, [.. clean, "x [SR] Cannot repair member file"]).Success);
        Assert.False(IntegrityResults.FromCbs(inconclusive, 0, german, []).Success);
        // A repair with every file fixed counts as repaired, as it would in English.
        string[] fixedFiles = [clean[0], clean[1], "2026-12-17 17:56:12, Info CSI 00000355 [SR] Repairing corrupted file \\??\\C:\\Windows\\System32\\x.dll from store", clean[2], clean[3]];
        Assert.Equal(Outcome.Repaired, IntegrityResults.FromCbs(inconclusive, 0, german, fixedFiles).Status);
        Assert.Equal(Outcome.Failed, IntegrityResults.FromCbs(inconclusive, 0, german, [.. fixedFiles, "x [SR] Cannot repair member file"]).Status);
        // English output keeps its own rules: an unclear English verdict is not overruled by the log.
        var english = IntegrityResults.Sfc(new(Job.Sfc), 0, "Windows Resource Protection could not perform the requested operation.");
        Assert.False(IntegrityResults.FromCbs(english, 0, "Windows Resource Protection could not perform the requested operation.", clean).Success);
    }
    [Fact]
    public void ExactSfcCleanLineVerifiesIntegrity()
    {
        var result = IntegrityResults.Sfc(new(Job.Sfc), 0, "Windows Resource Protection did not find any integrity violations.\r\n");
        Assert.True(result.Success);
        Assert.Equal(Health.Healthy, result.Health);
    }

    [Fact]
    public void InterruptedResultTakesPrecedenceOverOtherExitClassifications()
    {
        Result interrupted = new(new(Job.RestoreHealth), Outcome.Interrupted, Health.Unknown, "");
        var failed = interrupted with { Status = Outcome.Failed };
        Assert.Equal(10, OperationExit.Code([failed, interrupted]));
        Assert.Equal(8, OperationExit.Code([interrupted with { Status = Outcome.PendingRestart }]));
    }

    [Fact]
    public void LongNativeWaitReportsWithoutTerminatingTheOperation()
    {
        int waits = 0, reports = 0;
        Native.ObserveUntilExit(interval => { Assert.Equal(31, interval); return ++waits == 4; },
            _ => reports++, intervalMs: 31);
        Assert.Equal(4, waits);
        Assert.Equal(3, reports);
    }
    [Fact]
    public void NegativeClock()
    {
        var n = DateTimeOffset.UtcNow;
        History h = new(); Settings c = new();
        var r = new Request(Job.RestoreHealth);
        h.Record(new(r, Outcome.Failed, Health.Unknown, "") { Started = n, Ended = n }, TimeZoneInfo.Utc, c);
        Assert.False(Calendar.Due(h.Get(r), true, n.AddMinutes(2), TimeZoneInfo.Utc, c));
        Assert.True(Calendar.Due(h.Get(r), true, n.AddHours(1), TimeZoneInfo.Utc, c));
    }
    [Fact]
    public void IncompleteCoverage()
    {
        Inventory i = new() { StorageLogAvailable = true, Ac = true, Servicing = false, Reboot = false, LowLoad = true };
        i.Volumes.Add(SafetyTests.Os);
        i.Add("SMART", "device", Health.Unknown, "provider", "missing");
        Assert.True(i.For(new(Job.Sfc), new(), i.Captured).StorageKnown);
        Assert.False(i.For(new(Job.Sfc), new(), i.Captured.AddMinutes(6)).StorageKnown);
        i.Add("Disk", "device", Health.Critical, "provider", "failure");
        Assert.True(i.For(new(Job.Sfc), new(), i.Captured).CriticalDisk);
    }
}
