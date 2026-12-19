using WinSteady.Core;
using WinSteady.Windows;
namespace WinSteady.Tests;

public class Continuation
{
    [Fact]
    public void ExecutorFailureAfterDurableBeginLeavesTheOperationForReviewedRecovery()
    {
        var dir = Directory.CreateTempSubdirectory("WinSteady-test-");
        try
        {
            var store = new SecureStore(dir.FullName);
            store.Put("history.json", new History());
            var settings = new Settings();
            using (store.Acquire())
            {
                var test = new FailingExecutor();
                var cycle = new Cycle(settings, new(), TimeProvider.System, test, test, store);
                Assert.Throws<IOException>(() => cycle.Run(new(), single: new(Job.RestoreHealth, Manual: true, Approved: true)));
                Assert.Equal(Job.RestoreHealth, store.Pending().Action.Job);
                Assert.Throws<InvalidDataException>(() => store.Load());
            }
            using (store.Acquire())
            {
                var running = store.Pending();
                var result = store.Reconcile(running.Id, settings);
                Assert.Equal(10, OperationExit.Code([result]));
                Assert.Equal(Outcome.Interrupted, result.Status);
                var history = store.Load();
                Assert.Null(history.Get(running.Action).Success);
                Assert.Equal(running.Started, history.SfcOwed);
            }
        }
        finally { dir.Delete(true); }
    }

    sealed class FailingExecutor : IPreflight, IExecutor
    {
        public Safety Inspect(Request r) => new(true, false, true, false, false, true, false, false);
        public Result Execute(Request r, Settings settings) => throw new IOException("Fixture process failure after journal begin");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReconcileOnce(bool committed)
    {
        var dir = Directory.CreateTempSubdirectory("WinSteady-test-");
        try
        {
            var store = new SecureStore(dir.FullName);
            using var guard = store.Acquire();
            var job = new Result(new(Job.RestoreHealth), Outcome.Running, Health.Unknown, "fixture") { Started = DateTimeOffset.UtcNow };
            History h = new();
            if (committed) h.Record(job with { Ended = job.Started, Status = Outcome.Completed }, TimeZoneInfo.Local, new());
            store.Put("history.json", h);
            store.Begin(job);
            Assert.Throws<InvalidDataException>(() => store.Load());
            Assert.Throws<InvalidDataException>(() => store.Reconcile(Guid.NewGuid(), new()));
            var result = store.Reconcile(job.Id, new());
            Assert.Equal(committed ? Outcome.Completed : Outcome.Interrupted, result.Status);
            var recovered = store.Load();
            Assert.Single(recovered.Recent);
            Assert.Equal(committed, recovered.Get(job.Action).Success != null);
            if (!committed) Assert.False(Calendar.Due(recovered.Get(job.Action), true, job.Started.AddDays(10), TimeZoneInfo.Local, new()));
        }
        finally { dir.Delete(true); }
    }
    [Fact]
    public void BootAfterOperation()
    {
        var now = DateTimeOffset.UtcNow;
        History h = new();
        Request job = new(Job.RestoreHealth);
        h.Record(new(job, Outcome.PendingRestart, Health.Unknown, "pending") { Started = now, Ended = now }, TimeZoneInfo.Local, new());
        h.ConfirmBoot(now.AddDays(-1), now);
        Assert.Equal(Outcome.PendingRestart, h.Get(job).Last?.Status);
        h.ConfirmBoot(now.AddHours(1), now.AddHours(2));
        Assert.Null(h.Get(job).Success);
        Assert.True(Calendar.Due(h.Get(job), true, now.AddHours(2), TimeZoneInfo.Local, new()));
    }
    // After a full boot an interrupted tool is not running, so the step no longer holds the repairs.
    [Fact]
    public void BootClearsAnInterruptedStep()
    {
        var now = DateTimeOffset.UtcNow;
        History h = new();
        Request job = new(Job.ScanHealth);
        h.Record(new(job, Outcome.Interrupted, Health.Unknown, "lost") { Started = now, Ended = now }, TimeZoneInfo.Local, new());
        Assert.NotEmpty(h.Outstanding());
        h.ConfirmBoot(now.AddHours(1), now.AddHours(2));
        Assert.Empty(h.Outstanding());
        Assert.True(Calendar.Due(h.Get(job), true, now.AddHours(2), TimeZoneInfo.Local, new()));
    }
    [Fact]
    public void FullBootAloneDoesNotClearPendingOfflineCheck()
    {
        var now = DateTimeOffset.UtcNow;
        History history = new();
        var target = SafetyTests.Os;
        Request check = new(Job.BootCheck, target.Id, true, true);
        history.Record(new(check, Outcome.PendingRestart, Health.Unknown, "pending") { Started = now, Ended = now },
            TimeZoneInfo.Utc, new());
        history.ConfirmBoot(now.AddMinutes(5), now.AddMinutes(10));
        Assert.Equal(Outcome.PendingRestart, history.Get(check).Last?.Status);
        const string complete = "Windows has scanned the file system and found no problems.";
        Assert.False(Offline.HasMatchingBootReport(target, [$"Checking file system on {target.Letter}\n{complete}"]));
        Assert.True(Offline.HasMatchingBootReport(target, [$"Checking file system on {target.Letter}\n{complete}"], target.Letter));
        Assert.False(Offline.HasMatchingBootReport(target, [$"Checking file system on C:\n{complete}"], target.Letter));
        Assert.False(Offline.HasMatchingBootReport(target, [$"Checking file system on {target.Letter}\n{complete}"], "C:"));
        Assert.False(Offline.HasMatchingBootReport(target, [$"Checking file system on {target.Id}\nCheck cancelled."]));
        Assert.False(Offline.HasMatchingBootReport(target, [$"Checking file system on {target.Id}\nChecking file system on C:\n{complete}"]));
        Assert.True(Offline.HasMatchingBootReport(target, [$"Checking file system on {target.Id.ToUpperInvariant()}\n{complete}"]));
        // A report in another language counts when it names this volume, by its verified letter or its volume name.
        Assert.True(Offline.HasMatchingBootReport(target, [$"Verificando sistema de arquivos em {target.Letter}\nO Windows verificou o sistema de arquivos."], target.Letter));
        Assert.True(Offline.HasMatchingBootReport(target, [$"Verificando sistema de arquivos em {target.Id}\nConcluído."]));
        Assert.False(Offline.HasMatchingBootReport(target, [$"Verificando sistema de arquivos em {target.Letter}\nConcluído."]));
        Assert.False(Offline.HasMatchingBootReport(target, ["Verificando sistema de arquivos em C:\nConcluído."], target.Letter));
    }
    [Fact]
    public void VolumeIdentity()
    {
        var v = SafetyTests.Os;
        Assert.Null(Monitoring.MatchVolume([v], [v.Letter]));
        Assert.Equal(v, Monitoring.MatchVolume([v], [v.Id.ToUpperInvariant()]));
        Assert.Null(Monitoring.MatchVolume([v, v], [v.Id]));
    }
    [Fact]
    public void CacheSize()
    {
        var data = new byte[28]; data[0] = data[4] = 28;
        Assert.True(Protection.ValidProperty(data, 28, 4));
        Assert.False(Protection.ValidProperty(data, 26, 4));
        data[4] = 64;
        Assert.False(Protection.ValidProperty(data, 28, 4));
    }
}
