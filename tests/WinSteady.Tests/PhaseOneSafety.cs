using System.Security.AccessControl;
using System.Security.Principal;
using WinSteady.Core;
using WinSteady.Windows;

namespace WinSteady.Tests;

public class PhaseOneSafety
{
    static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
    static readonly Volume Os = SafetyTests.Os;
    static Inventory Ready() => new()
    {
        Captured = Now, StorageLogAvailable = true, Volumes = [Os], Ac = true, Servicing = false, Reboot = false, LowLoad = true
    };
    static Result Finished(Request action, Outcome status) =>
        new(action, status, Health.Unknown, "fixture") { Started = Now.AddHours(-2), Ended = Now.AddHours(-1) };

    [Theory]
    [InlineData("SMART")]
    [InlineData("Disk")]
    public void ClearingHistoryKeepsOnlyUnresolvedCriticalReadingsAndEventCheckpoints(string module)
    {
        var risk = new Evidence(module, "disk1", Health.Critical, "provider", "", Now.AddYears(-1));
        var healthy = risk with { Health = Health.Healthy, Observed = Now };
        var checkpoint = new Evidence("Storage event", "disk1", Health.Warning, "System/7", "", Now);
        var h = new History
        {
            Trends = [risk, healthy with { Target = "disk2" }, healthy with { Source = "other" },
                healthy with { Observed = risk.Observed }, healthy with { Observed = Now.AddMinutes(1) }, checkpoint],
            Recent = [Finished(new(Job.Cleanup), Outcome.Completed)]
        };
        h.ClearVisibleHistory(Now);
        Assert.Empty(h.Recent);
        Assert.Equal([risk, checkpoint], h.Trends);
        var data = Ready();
        data.Add("Unrelated", risk.Target, Health.Critical, risk.Source, "");
        data.Compare(h);
        Assert.True(data.For(new(Job.Cleanup), new(), Now).CriticalDisk);
        h.Trends.Add(healthy);
        h.ClearVisibleHistory(Now);
        Assert.Equal([checkpoint], h.Trends);
    }

    [Fact]
    public void CleanupRequiresBothReleaseGates()
    {
        Gates.RequireTarget();
#if WINSTEADY_VALIDATED_CLEANUP && WINSTEADY_VALIDATED_AUTOMATION
        Assert.Equal("Release", Gates.Profile);
        Assert.True(Gates.Cleanup && Gates.Automation);
#else
        Assert.Equal("Preview", Gates.Profile);
        Assert.Null(Cleanup.UserTemp(null, null));
#endif
    }

    [Fact]
    public void AutomaticSweepNeedsCurrentPolicyAndRecentMachinePermission()
    {
        var cfg = new Settings();
        bool Allowed(Settings settings, DateTimeOffset? previous = null, bool ac = true, int age = 1) =>
            Cleanup.MaySweep(new(Guid.NewGuid(), null, Now.AddMinutes(-age), settings), settings, null,
                previous, Now, TimeZoneInfo.Utc, ac);
        Assert.True(Allowed(cfg));
        Assert.False(Allowed(cfg with { Automatic = false }));
        Assert.False(Allowed(cfg with { PausedUntil = Now.AddHours(1) }));
        Assert.False(Allowed(cfg with { BlockWindow = true, BlockedStart = new(11, 0), BlockedEnd = new(13, 0) }));
        Assert.False(Allowed(cfg with { CleanupDays = 0 }));
        Assert.False(Allowed(cfg, Now.AddDays(-1)));
        Assert.False(Allowed(cfg, ac: false));
        Assert.False(Allowed(cfg, age: 6));
        Assert.False(Allowed(cfg, age: -1));
        Assert.False(Cleanup.MaySweep(new(Guid.NewGuid(), null, Now, cfg), cfg with { TempDays = 90 },
            null, null, Now, TimeZoneInfo.Utc, true));
    }

    [Fact]
    public void OnlyCompletedAndSafeCleanupCanAuthorizeTheMatchingWindow()
    {
        var id = Guid.NewGuid();
        var result = Finished(new(Job.Cleanup, Manual: true, Approved: true), Outcome.Completed);
        var data = Ready();
        var cfg = new Settings();
        Cleanup.Receipt? Authorize(Result r) => Cleanup.Authorize(r, id, cfg, data, new(), Now);
        foreach (var status in new[] { Outcome.Deferred, Outcome.Running, Outcome.Interrupted, Outcome.Failed, Outcome.Skipped })
            Assert.Null(Authorize(result with { Status = status }));
        Assert.Null(Cleanup.Authorize(result, null, cfg, data, new(), Now));
        var receipt = Assert.IsType<Cleanup.Receipt>(Authorize(result));
        bool Allowed(Guid? request) => Cleanup.MaySweep(receipt, cfg, request, null, Now, TimeZoneInfo.Utc, true);
        Assert.True(Allowed(id));
        Assert.False(Allowed(null));
        Assert.False(Allowed(Guid.NewGuid()));
        data.Servicing = null;
        Assert.Null(Authorize(result));
        data.Servicing = false;
        data.Add("SMART", "disk1", Health.Critical, "device", "Back up");
        Assert.Null(Authorize(result));
    }

    [Theory]
    [InlineData("eligible.tmp", true)]
    [InlineData("important.db", false)]
    [InlineData(@"nested\eligible.tmp", false)]
    public void UserCleanupOnlyAcceptsTopLevelTemporaryFiles(string file, bool expected)
    {
        bool Eligible(FileAttributes attributes, uint links) =>
            Cleanup.Eligible(Category.UserTemp, file, attributes, links, Now.UtcDateTime.AddDays(-8), Now.UtcDateTime, new());
        Assert.Equal(expected, Eligible(0, 1));
        Assert.False(Eligible(FileAttributes.ReparsePoint, 1));
        Assert.False(Eligible(FileAttributes.Directory, 1));
        Assert.False(Eligible(0, 2));
    }

    [Theory]
    [InlineData(Job.Hibernate)]
    [InlineData(Job.Rollback)]
    [InlineData(Job.CheckDisk)]
    [InlineData(Job.Sfc)]
    public void ReviewedHoldIsNotSuccessAndDoesNotSatisfyOutstandingSfc(Job job)
    {
        var h = new History { SfcOwed = Now.AddDays(-1) };
        var r = Finished(new(job, job == Job.CheckDisk ? Os.Id : "machine"), Outcome.Interrupted);
        h.Record(r, TimeZoneInfo.Utc, new());
        Assert.Equal(r, Assert.Single(h.Outstanding()));
        Assert.Throws<InvalidDataException>(() => h.Acknowledge(r with { Id = Guid.NewGuid() }, Now));
        var review = h.Acknowledge(r, Now);
        Assert.Empty(h.Outstanding());
        Assert.Equal(Outcome.Inconclusive, review.Status);
        Assert.False(review.Success);
        Assert.Null(h.Get(r.Action).Success);
        Assert.Equal(r.Started, h.Get(r.Action).Attempt);
        Assert.Equal(Now.AddDays(-1), h.SfcOwed);
        Assert.Equal([r, review], h.Recent);
        Assert.Throws<InvalidDataException>(() => h.Acknowledge(r, Now));
    }

    [Theory]
    [InlineData(Outcome.Interrupted)]
    [InlineData(Outcome.PendingRestart)]
    public void SupervisedBootReviewRequiresFreshBootAndMatchingCleanVolume(Outcome status)
    {
        var r = Finished(new(Job.BootCheck, Os.Id), status) with { BootCheckLetter = Os.Letter };
        var data = Ready();
        var boot = Now.AddMinutes(-20);
        bool MayReview(DateTimeOffset? observed, bool mounted = true, bool? dirty = false) =>
            Offline.CanReview(r, data, observed, mounted, BootStatus.Clear, dirty);
        Assert.True(MayReview(boot));
        Assert.False(MayReview(null));
        Assert.False(MayReview(r.Ended));
        Assert.False(MayReview(Now.AddHours(1)));
        Assert.False(MayReview(boot, mounted: false));
        Assert.False(MayReview(boot, dirty: null));
        Assert.False(MayReview(boot, dirty: true));
        Assert.False(Offline.CanReview(r, data, boot, true, BootStatus.Scheduled, false));
        Assert.False(Offline.CanReview(r, data, boot, true, BootStatus.Unknown, false));
        data.Servicing = true;
        Assert.False(MayReview(boot));
        data.Servicing = false;
        data.Volumes[0] = Os with { Letter = "X:" };
        Assert.False(MayReview(boot));
    }

    [Fact]
    public void ReconciliationSurvivesReopeningAndClearingVisibleHistory()
    {
        var fixture = Directory.CreateTempSubdirectory("WinSteady-review-");
        try
        {
            var store = new SecureStore(fixture.FullName);
            var cfg = new Settings();
            var running = new Result(new(Job.TrimEnable, Os.Id), Outcome.Running, Health.Unknown, "fixture")
                { Started = DateTimeOffset.UtcNow.AddMinutes(-1) };
            using (store.Acquire())
            {
                store.Put("history.json", new History());
                store.Begin(running);
                Assert.Equal(running, store.ReviewCandidate());
                store.Reconcile(running.Id, cfg);
                var h = store.Load();
                h.ClearVisibleHistory(DateTimeOffset.UtcNow);
                store.Put("history.json", h);
            }
            var reopened = new SecureStore(fixture.FullName);
            using (reopened.Acquire())
            {
                var held = Assert.IsType<Result>(reopened.ReviewCandidate());
                Assert.Equal(Outcome.Interrupted, held.Status);
                var h = reopened.Load();
                h.Acknowledge(held, DateTimeOffset.UtcNow);
                reopened.Put("history.json", h);
                Assert.Null(reopened.ReviewCandidate());
                Assert.Null(reopened.Load().Get(running.Action).Success);
            }
        }
        finally { fixture.Delete(true); }
    }

    [Fact]
    public void BootObservationCannotCertifyRepairOrResolveAnotherOperation()
    {
        var history = new History();
        var r = Finished(new(Job.BootCheck, Os.Id), Outcome.PendingRestart);
        history.Record(r, TimeZoneInfo.Utc, new());
        Assert.Throws<InvalidDataException>(() => history.Acknowledge(r, Now, "success"));
        var result = history.Acknowledge(r, Now, "cancelled");
        Assert.Contains("cancelled", result.Detail);
        Assert.False(result.Success);
        Assert.Equal(12, OperationExit.Code([result]));
    }

    [Fact]
    public void TaskAccessIsOnlyAdministratorsAndSystem()
    {
        const string restricted = "O:BAG:BAD:P(A;;FA;;;SY)(A;;FA;;;BA)";
        Install.VerifyTaskAcl(restricted);
        Assert.Throws<UnauthorizedAccessException>(() => Install.VerifyTaskAcl(restricted + "(A;;GRGX;;;BU)"));
        Assert.Throws<UnauthorizedAccessException>(() => Install.VerifyTaskAcl(restricted + "(A;;0x1200a9;;;S-1-5-21-1-2-3-1001)"));
        Assert.Throws<UnauthorizedAccessException>(() => Install.VerifyTaskAcl("O:BAG:BAD:P(A;;FA;;;BA)"));
    }

    [Fact]
    public void TaskRemovalRestoresOnlySuccessfullyRemovedTasksInReverseOrder()
    {
        List<string> restored = [];
        Assert.Throws<IOException>(() => Install.RemoveWithRollback(["Apply", "Maintenance", "RestartEvaluation"],
            name => { if (name == "RestartEvaluation") throw new IOException(); }, restored.Add));
        Assert.Equal(["Maintenance", "Apply"], restored);
    }

    [Fact]
    public void SharedPermissionsRejectRetainedWriteGrant()
    {
        var locked = new FileSecurity();
        locked.SetAccessRuleProtection(true, false);
        locked.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        locked.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.Read, AccessControlType.Allow));
        var writable = new FileSecurity();
        writable.SetSecurityDescriptorBinaryForm(locked.GetSecurityDescriptorBinaryForm());
        Shared.VerifyRules(writable, locked);
        writable.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.Write, AccessControlType.Allow));
        Assert.Throws<UnauthorizedAccessException>(() => Shared.VerifyRules(writable, locked));
    }
}
