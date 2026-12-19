using System.Globalization;
using WinSteady.Core;
using WinSteady.Windows;

namespace WinSteady.Tests;

public class ProductionScenarios
{
    static readonly DateTimeOffset Now = DateTimeOffset.UtcNow.AddSeconds(-10);
    static Inventory Ready() => new()
    {
        Captured = Now, StorageLogAvailable = true, Volumes = [SafetyTests.Os],
        Ac = true, Servicing = false, Reboot = false, LowLoad = true
    };
    sealed class Provider(Job stopAt, Outcome outcome) : IExecutor, IPreflight, IJournal
    {
        public readonly List<Job> Calls = [];
        public int Writes;
        public Safety Inspect(Request request) => new(true, false, true, false, false, true, false, false);
        public Result Execute(Request request, Settings cfg)
        {
            Calls.Add(request.Job);
            return request.Job == stopAt
                ? new(request, outcome, Health.Unknown, "provider stopped")
                : new(request, Outcome.Completed, Health.Healthy, "fixture");
        }
        public void Begin(Result running) => Writes++;
        public void Commit(History history) => Writes++;
    }

    [Theory]
    [InlineData(Job.Retrim, Outcome.Interrupted)]
    [InlineData(Job.Retrim, Outcome.PendingRestart)]
    [InlineData(Job.Cleanup, Outcome.Interrupted)]
    [InlineData(Job.ComponentCleanup, Outcome.Interrupted)]
    public void NoMoreProvidersAfterAHold(Job stop, Outcome status)
    {
        var cfg = new Settings { RestoreHealthPolicy = RestoreSchedule.ManualOnly, DefenderScanDays = 1 };
        var machine = Ready();
        machine.Add("Defender", "machine", Health.Healthy, "fixture", "available");
        var history = new History();
        var provider = new Provider(stop, status);
        var cycle = new Cycle(cfg, history, TimeProvider.System, provider, provider, provider);
        cycle.Run(machine, force: true);
        Assert.Contains(stop, provider.Calls);
        Assert.Equal(stop, provider.Calls.Last());
        Assert.Equal(status, Assert.Single(history.Outstanding()).Status);
    }

    [Fact]
    public void ManualPreviewIsSideEffectFreeAndMatchesSuccessfulCycle()
    {
        var machine = Ready();
        machine.Add("Defender", "machine", Health.Healthy, "fixture", "available");
        var cfg = new Settings { RestoreHealthPolicy = RestoreSchedule.ManualOnly, DefenderScanDays = 7 };
        var provider = new Provider(Job.Restart, Outcome.Interrupted);
        var history = new History();
        history.Record(new(new(Job.ScanHealth), Outcome.Completed, Health.Healthy, "recent") { Started = Now, Ended = Now }, TimeZoneInfo.Utc, cfg);
        var cycle = new Cycle(cfg, history, TimeProvider.System, provider, provider, provider);
        var before = Wire.Json(history);
        Assert.DoesNotContain(cycle.Run(machine, preview: true), r => r.Action.Job == Job.ScanHealth);
        var plan = cycle.Run(machine, preview: true, force: true);
        Assert.Empty(provider.Calls);
        Assert.Equal(0, provider.Writes);
        Assert.Equal(before, Wire.Json(history));
        cycle.Run(machine, force: true);
        Assert.Contains(Job.ScanHealth, provider.Calls);
        Assert.Equal(plan.Where(r => r.Status == Outcome.Skipped).Select(r => r.Action.Job), provider.Calls);
    }

    public static IEnumerable<object[]> Operations() =>
        Enum.GetValues<Job>().SelectMany(job => new[] { new object[] { job, false }, new object[] { job, true } });

    // Simulate process loss immediately before vs after the durable history write.
    [Theory]
    [MemberData(nameof(Operations))]
    public void RecoverWithoutReplayingOrCertifyingAnUnknownOutcome(Job job, bool historyWritten)
    {
        var dir = Directory.CreateTempSubdirectory("WinSteady-journal-");
        try
        {
            var cfg = new Settings();
            var store = new SecureStore(dir.FullName);
            var request = new Request(job, job is Job.CheckDisk or Job.BootCheck ? SafetyTests.Os.Id : "machine", true, true);
            var running = new Result(request, Outcome.Running, Health.Unknown, "simulated") { Started = Now };
            var history = new History();
            using (store.Acquire())
            {
                store.Put("history.json", history);
                store.Begin(running);
                Assert.Throws<IOException>(() => { using var other = new SecureStore(dir.FullName).Acquire(); });
                Assert.Throws<InvalidDataException>(() => store.Begin(running));
                if (historyWritten)
                {
                    history.Record(running with { Status = Outcome.Failed, Ended = Now.AddSeconds(1) }, TimeZoneInfo.Utc, cfg);
                    store.Put("history.json", history);
                }
            }
            var reopened = new SecureStore(dir.FullName);
            using (reopened.Acquire())
            {
                Assert.Throws<InvalidDataException>(() => reopened.Load());
                Assert.Throws<InvalidDataException>(() => reopened.Reconcile(Guid.NewGuid(), cfg));
                Assert.Equal(running.Id, reopened.Pending().Id);
                var outcome = reopened.Reconcile(running.Id, cfg);
                Assert.Equal(historyWritten ? Outcome.Failed : Outcome.Interrupted, outcome.Status);
                var recovered = reopened.Load();
                Assert.Null(recovered.Get(request).Success);
                Assert.Equal(running.Id, Assert.Single(recovered.Recent).Id);
                if (!historyWritten)
                {
                    Assert.True(Core.Calendar.AutomaticHold(recovered.Get(request), cfg, DateTimeOffset.UtcNow));
                    if (job == Job.RestoreHealth) Assert.Equal(Now, recovered.SfcOwed);
                    recovered.Acknowledge(outcome, DateTimeOffset.UtcNow);
                    reopened.Commit(recovered);
                    Assert.Equal(Outcome.Inconclusive, reopened.Load().Get(request).Last?.Status);
                    Assert.Null(reopened.Load().Get(request).Success);
                }
                Assert.False(reopened.Exists("operation.json"));
                Assert.Null(reopened.ReviewCandidate());
            }
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void IncompleteOrConflictingEvidenceCannotProveSuccess()
    {
        Assert.Equal(BootStatus.Unknown, Offline.Parse(new(0, "C: is not dirty.", false), "C:"));
        Assert.False(IntegrityResults.Sfc(new(Job.Sfc), -1,
            "Windows Resource Protection found corrupt files and successfully repaired them.").Success);
    }

    [Fact]
    public void NoManualMaintenanceInPreview()
    {
#if !WINSTEADY_VALIDATED_AUTOMATION
        string[][] commands = [["run"], ["boot-check"], ["cleanup", "WindowsTemp"], ["restart", "now"],
            ["hibernate", "ac"], ["hibernate", "dc"], ["hibernate", "full"], ["trim", "enable"],
            ["rollback", "ac"], ["rollback", "dc"], ["rollback", "type"], ["rollback", "faststartup"],
            ["rollback", "trim"], ["faststartup", "enable"], ["faststartup", "disable"]];
        foreach (var args in commands.Concat(Enum.GetNames<Job>().Select(name => new[] { "repair", name })))
            Assert.Equal(4, MaintenanceCommands.Execute(args, false, _ => throw new InvalidOperationException("Unexpected prompt")).Code);
        foreach (var job in Enum.GetValues<Job>())
            Assert.Equal(Outcome.Deferred, new Executor().Execute(new(job, Manual: true, Approved: true), new()).Status);
        Assert.Null(Cleanup.UserTemp(null, null));
#else
        Assert.True(MaintenanceCommands.Features.Automation);
#endif
    }
}
