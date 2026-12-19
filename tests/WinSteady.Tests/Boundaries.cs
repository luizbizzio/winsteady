using WinSteady.Core;
using WinSteady.Windows;
namespace WinSteady.Tests;

public class Boundaries
{
    [Fact]
    public void ManifestPaths()
    {
        string prefix = new string('A', 64) + "  ";
        var valid = prefix + @"cli\WinSteady.Cli.exe";
        Assert.Single(Install.Manifest([valid]));
        foreach (var name in new[] { @"..\file", @"cli\..\file", @"D:\file", @"app/file", "app:stream", @"\file", "file." })
            Assert.Throws<InvalidDataException>(() => Install.Manifest([prefix + name]));
        Assert.Throws<InvalidDataException>(() => Install.Manifest([valid, valid.ToLowerInvariant()]));
    }
    [Fact]
    public void ReviewedHardwareRecordsStopCountingButNewOnesStill()
    {
        var at = new DateTimeOffset(2026, 11, 21, 4, 30, 49, TimeSpan.Zero);
        Evidence Fatal(int record, DateTimeOffset when) => new("Hardware", "machine", Health.Critical, "WHEA-Logger",
            $"Event 1 · record {record} · fatal · {when:u} · boot notification", when, "Last 30 days, up to 64 records", "Historical record.");
        var old = Fatal(2066, at);
        var reviewed = new HashSet<string> { WinSteady.Core.HardwareReview.Key(old) };
        Assert.Equal(Health.NotApplicable, WinSteady.Core.HardwareReview.Apply(old, reviewed).Health);
        Assert.Equal(Health.Critical, WinSteady.Core.HardwareReview.Apply(Fatal(2067, at.AddDays(3)), reviewed).Health);
        // The same record number after the log wraps is another event.
        Assert.Equal(Health.Critical, WinSteady.Core.HardwareReview.Apply(Fatal(2066, at.AddDays(40)), reviewed).Health);
        var limit = new Evidence("Hardware", "machine", Health.Unknown, "WHEA-Logger", "Hardware event limit reached. Review the full log.", at);
        Assert.False(WinSteady.Core.HardwareReview.Reviewable(limit));
    }

    // A fatal record holds maintenance only with a crash or unexpected restart within a day of it.
    [Fact]
    public void FatalHardwareRecordHoldsOnlyNearACrash()
    {
        var at = new DateTimeOffset(2026, 11, 21, 5, 30, 0, TimeSpan.Zero);
        Assert.Equal(Health.Warning, StorageEvents.WithCrashes(Health.Critical, at, []));
        Assert.Equal(Health.Warning, StorageEvents.WithCrashes(Health.Critical, at, [at.AddDays(9)]));
        Assert.Equal(Health.Critical, StorageEvents.WithCrashes(Health.Critical, at, [at.AddMinutes(-3)]));
        // Crash history unreadable: it still holds.
        Assert.Equal(Health.Critical, StorageEvents.WithCrashes(Health.Critical, at, null));
        Assert.Equal(Health.Warning, StorageEvents.WithCrashes(Health.Warning, at, [at]));
    }
    // A flood of corrected errors lists the newest 64 and still finds an older fatal one.
    [Fact]
    public void CorrectedErrorFloodStillFindsOlderFatalOnes()
    {
        int listed = 0, serious = 0, kept = 0;
        for (int n = 0; n < 1000; n++) if (StorageEvents.Keep(Health.Warning, ref listed, ref serious)) kept++;
        Assert.Equal(64, kept);
        Assert.True(StorageEvents.Keep(Health.Critical, ref listed, ref serious));
        for (int n = 0; n < 100; n++) StorageEvents.Keep(Health.Critical, ref listed, ref serious);
        Assert.Equal(64, serious);
        Assert.False(StorageEvents.Keep(Health.Critical, ref listed, ref serious));
    }

    [Fact]
    public void ARefusedRegistryReadDoesNotStopTheCheck() =>
        Assert.True(WinSteady.Windows.Queries.Expected(new System.Security.SecurityException("Requested registry access is not allowed.")));

    [Fact]
    public void SystemProtectionIsReadPerDrive()
    {
        string[] volumes = [@"\\?\Volume{357cdb58-987e-4758-9328-5985dc0bdd16}\:NVME (C%3A)"];
        Assert.True(Recovery.ProtectedIn(volumes, "C:"));
        Assert.False(Recovery.ProtectedIn(volumes, "D:"));
        Assert.False(Recovery.ProtectedIn([], "C:"));
    }

    [Fact]
    public void TaskAcl()
    {
        Install.CheckTaskAcl("O:BAG:BAD:P(A;;FA;;;SY)(A;;FA;;;BA)");
        Assert.Throws<UnauthorizedAccessException>(() => Install.CheckTaskAcl("O:BAG:BAD:P(A;;FA;;;BU)"));
        Assert.Throws<UnauthorizedAccessException>(() => Install.CheckTaskAcl("O:BUG:BAD:P(A;;FA;;;SY)"));
    }

    [Fact]
    public void TaskNotFoundAcceptsTheManagedInteropMappingOnlyForTheMissingObjectCode()
    {
        Assert.True(Install.IsMissingTaskObject(new FileNotFoundException()));
        Assert.True(Install.IsMissingTaskObject(new System.Runtime.InteropServices.COMException(null, unchecked((int)0x80070002))));
        Assert.False(Install.IsMissingTaskObject(new UnauthorizedAccessException()));
        Assert.False(Install.IsMissingTaskObject(new DirectoryNotFoundException()));
    }

    [Theory]
    [InlineData(@"\\?\Volume{11111111-2222-3333-4444-555555555555}\", @"\\?\Volume{11111111-2222-3333-4444-555555555555}")]
    [InlineData(@"\\?\Volume{11111111-2222-3333-4444-555555555555}", @"\\?\Volume{11111111-2222-3333-4444-555555555555}")]
    [InlineData(@"\\?\Volume{11111111-2222-3333-4444-555555555555}\Windows", null)]
    [InlineData(@"C:\", null)]
    [InlineData(@"\\?\Volume{00000000-0000-0000-0000-000000000000}\", null)]
    public void CheckDiskUsesTheExactVolumeIdentityWithoutDirectorySuffix(string id, string? expected) =>
        Assert.Equal(expected, Native.CheckDiskVolumeArgument(id));
    [Fact]
    public void FileIdentity()
    {
        Assert.True(Cleanup.Same(1, 0, 2, 1, 0, 2));
        Assert.False(Cleanup.Same(1, 0, 2, 3, 0, 2));
        Assert.False(Cleanup.Same(1, 0, 2, 1, 0, 3));
        Assert.False(Cleanup.Same(1, 0, 0, 1, 0, 0));
        Assert.False(Cleanup.Eligible(Category.UserTemp, "CON.tmp", 0, 1, DateTime.UtcNow.AddYears(-1), DateTime.UtcNow, new()));
        Assert.False(Cleanup.Eligible(Category.WindowsTemp, "..\\unsafe.tmp", 0, 1, DateTime.UtcNow.AddYears(-1), DateTime.UtcNow, new()));
    }
    [Fact]
    public void PublishedSnapshot()
    {
        var now = DateTimeOffset.UtcNow;
        Result r = new(new(Job.Retrim, "secret"), Outcome.Deferred, Health.Unknown, "hold");
        Summary last = new(now, [new("Retrim", "secret", Health.Unknown, "Maintenance record", "hold", now)], [r], now.AddHours(1))
        {
            Preferences = new(),
            Plan = [r],
            PlannedAt = now
        };
        var saved = last.Redacted();
        Assert.DoesNotContain("secret", Wire.Json(saved));
        Summary live = new(now, [new("SMART", "local", Health.Critical, "test", "critical", now)], [], null);
        var merged = live.WithPublished(saved);
        Assert.Equal(2, merged.Checks.Count);
        Assert.Equal(Outcome.Deferred, Assert.Single(merged.History).Status);
        Assert.Equal(now, merged.PlannedAt);
        Assert.Contains("Critical", merged.Overall(now));
    }
}
