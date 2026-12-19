using WinSteady.App;
using WinSteady.Core;
using WinSteady.Windows;

namespace WinSteady.Tests;

public class OperationalSafety : IPreflight, IExecutor, IJournal
{
    static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    static Inventory Ready() => new()
    {
        Captured = Now, StorageLogAvailable = true, Volumes = [SafetyTests.Os],
        Ac = true, Servicing = false, Reboot = false, LowLoad = true
    };

    [Fact]
    public void FailedRegistrationRemainsPendingEvenWhenSettingsAreAlreadySaved()
    {
        var folder = Directory.CreateTempSubdirectory("WinSteady-schedule-");
        try
        {
            var store = new SecureStore(folder.FullName);
            var old = new Settings { Automatic = false };
            var changed = old with { Maintenance = new(9, 0), RestartDays = 14 };
            Install.RecordSchedule(store, old, () => { });
            store.Put("settings.json", changed);
            Assert.Throws<IOException>(() => Install.RecordSchedule(store, changed, () => throw new IOException()));
            var reopened = new SecureStore(folder.FullName);
            Assert.False(Install.Synchronized(reopened, old));
            Assert.False(Install.Synchronized(reopened, changed));
            Install.RecordSchedule(reopened, reopened.Read<Settings>("settings.json"), () => { });
            Assert.True(Install.Synchronized(store, changed));
            Assert.False(Install.Synchronized(store, changed with { WindowStart = new(4, 0) }));
            Assert.False(Install.Synchronized(store, changed with { RestartDays = 0 }));
            Assert.False(store.Read<Settings>("settings.json").Automatic);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void RegisteredTriggerMustAgreeWithRequestedTimeAndRepetition()
    {
        var time = new TimeOnly(7, 45);
        var xml = Tasks.Definition(@"C:\Program Files\WinSteady\cli\WinSteady.Cli.exe", false, time);
        Assert.True(Tasks.Matches(xml, time));
        Assert.False(Tasks.Matches(xml, new(7, 46)));
        Assert.False(Tasks.Matches(xml.Replace("PT2H", "PT1H"), time));
        Assert.False(Tasks.Matches(xml.Replace("<CalendarTrigger>", "<CalendarTrigger><Enabled>false</Enabled>"), time));
        // Maintenance repeats all day; the restart check keeps its 8-hour window.
        Assert.False(Tasks.Matches(xml.Replace("PT22H", "PT8H"), time));
        var restart = Tasks.Definition(@"C:\Program Files\WinSteady\cli\WinSteady.Cli.exe", true, time);
        Assert.True(Tasks.Matches(restart, time, restart: true));
        Assert.False(Tasks.Matches(restart, time));
    }
    // A Windows call that never answers is given up on instead of keeping the scheduled task running for good.
    [Fact]
    public void CallThatNeverAnswersTimesOut()
    {
        Assert.Equal(3, Queries.Within(TimeSpan.FromSeconds(5), () => 3));
        Assert.Throws<TimeoutException>(() => Queries.Within(TimeSpan.FromMilliseconds(200), () => { Thread.Sleep(5000); return 1; }));
        Assert.Throws<InvalidOperationException>(() => Queries.Within<int>(TimeSpan.FromSeconds(5), () => throw new InvalidOperationException()));
    }
    // A step that is safe to cut short is ended at its limit instead of holding the scheduled task.
    [Fact]
    public void LimitedRunIsEndedAtItsLimit()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var output = Native.RunWithin(Tool.PowerShell, TimeSpan.FromSeconds(2), "-NoProfile", "-NonInteractive", "-Command", "Start-Sleep -Seconds 60");
        Assert.Equal(-1, output.Exit);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30));
        Assert.Equal(0, Native.RunWithin(Tool.PowerShell, TimeSpan.FromSeconds(60), "-NoProfile", "-NonInteractive", "-Command", "exit 0").Exit);
    }
    // Keeping the PC awake starts and ends with maintenance, and ending it never waits long.
    [Fact]
    public void KeepingAwakeEndsPromptly()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        using (Awake.Start()) Thread.Sleep(100);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
    }
    [Fact]
    public void UnknownPowerLineWithNoBatteryIsMains()
    {
        Assert.True(Power.OnMains(new() { Line = 255, Battery = 128 }));
        Assert.Null(Power.OnMains(new() { Line = 255, Battery = 8 }));
        Assert.False(Power.OnMains(new() { Line = 0, Battery = 128 }));
        Assert.True(Power.OnMains(new() { Line = 1, Battery = 1 }));
    }
    [Fact]
    public void MaintenanceDayStartsAtTheMaintenanceTime()
    {
        var zone = TimeZoneInfo.Utc;
        DateOnly Day(int d, int h) => WinSteady.Core.Calendar.MaintenanceDay(new DateTimeOffset(2026, 12, d, h, 0, 0, TimeSpan.Zero), zone, new(3, 0));
        Assert.Equal(Day(18, 5), Day(19, 1));
        Assert.NotEqual(Day(19, 1), Day(19, 3));
        Assert.Equal(Day(19, 3), Day(19, 23));
    }

    [Fact]
    public void GuideRoutesRestartToPowerAndHonorsBuildRestrictions()
    {
        var features = (true, true, true, true, true);
        var restart = MainWindow.GuidePreference("RestartDays", features);
        Assert.Equal("Power", restart?.Page);
        Assert.Equal("RestartDays", restart?.Action.Preference);
        Assert.Null(MainWindow.GuidePreference("RestartDays", (true, true, false, true, true)));
        Assert.Equal("Automatic", MainWindow.GuidePreference("schedule", features)?.Action.Preference);
        foreach (var key in new[] { "SfcDays", "ScanHealthDays", "CheckDiskDays", "RestoreHealthPolicy", "RetrimDays",
            "DefragDays", "ComponentCleanupDays", "CleanupDays", "WeeklyDays", "RestorePoints", "NotifySuccess", "Maintenance" })
            Assert.Equal(key, MainWindow.GuidePreference(key, features)?.Action.Preference);
    }

    [Theory]
    [InlineData("HibernateAC")]
    [InlineData("HibernateDC")]
    public void TimeoutOwnershipAndPolicyUseDifferentTargets(string key)
    {
        var plan = Guid.NewGuid().ToString("D");
        var change = new SettingChange(key, plan, "0", "1800");
        Assert.True(PowerPlan.ValidTimeout(change));
        Assert.False(PowerPlan.ValidTimeout(change with { Applied = "1801" }));
        Assert.False(PowerPlan.ValidTimeout(change with { Applied = "0" }));
        Assert.True(change.Drifted("0", plan));
        Assert.False(change.Drifted("0", Guid.NewGuid().ToString("D")));
        var request = SettingsChange.Restoration(key, plan);
        Assert.Equal(Permit.Allow, Policy.Decide(request, Ready().For(request, new(), Now)).Permit);
    }

    readonly List<Job> executed = [];
    public Safety Inspect(Request r) => new(true, false, false, false, false, true, false, false);
    public Result Execute(Request request, Settings cfg)
    {
        executed.Add(request.Job);
        return new(request, Outcome.Completed, Health.Healthy, "fixture");
    }
    void IJournal.Begin(Result result) { }
    void IJournal.Commit(History history) { }

    [Fact]
    public void OnlyOptedInDiagnosticsMayRunOnKnownBatteryPower()
    {
        var cfg = new Settings { OnlyOnAc = false, DefenderScanDays = 7, RestoreHealthPolicy = RestoreSchedule.ManualOnly };
        var inventory = Ready();
        inventory.Ac = false;
        inventory.Add("Defender", "machine", Health.Healthy, "fixture", "active");
        var cycle = new Cycle(cfg, new History(), TimeProvider.System, this, this, this);
        var preview = cycle.Run(inventory, preview: true, force: true);
        Assert.Empty(executed);
        cycle.Run(inventory, force: true);
        Assert.Equal(new[] { Job.ScanHealth, Job.DefenderScan }, executed);
        Assert.Equal(executed, preview.Where(r => r.Status == Outcome.Skipped).Select(r => r.Action.Job));
        foreach (var job in Enum.GetValues<Job>())
        {
            var request = new Request(job, Manual: true, Approved: true);
            Assert.NotEqual(Permit.Allow, Policy.Decide(request, Inspect(request), new()).Permit);
            Assert.NotEqual(Permit.Allow, Policy.Decide(request, Inspect(request) with { OnAc = null }, cfg).Permit);
            Assert.NotEqual(Permit.Allow, Policy.Decide(request, Inspect(request) with { LoadOk = false }, cfg).Permit);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public void CancellationNeverAdvancesSuccessfulScan(int exit)
    {
        var id = Guid.NewGuid();
        var action = new Request(Job.DefenderScan);
        var cfg = new Settings { NotifySuccess = true };
        var history = new History();
        var prior = new Result(action, Outcome.Completed, Health.Healthy, "fixture") { Started = Now.AddDays(-9), Ended = Now.AddDays(-8) };
        history.Record(prior, TimeZoneInfo.Utc, cfg);
        var cancelled = DefenderScan.Classify(action, exit, [new(1000, id), new(1002, id)]) with { Started = Now, Ended = Now };
        history.Record(cancelled, TimeZoneInfo.Utc, cfg);
        Assert.Equal(Outcome.Cancelled, cancelled.Status);
        Assert.Equal(13, OperationExit.Code([cancelled]));
        Assert.False(cancelled.Success);
        Assert.Equal(prior.Ended, history.Get(action).Success);
        Assert.False(Sessions.ShouldNotifyCompletion(cfg, [prior, cancelled]));
    }

    [Fact]
    public void DefenderRequiresUnambiguousStartAndEnd()
    {
        var id = Guid.NewGuid();
        var action = new Request(Job.DefenderFullScan);
        Assert.Equal(id, DefenderScan.ParseId($"<Event xmlns='urn:test'><EventData><Data Name='Scan ID'>{{{id}}}</Data></EventData></Event>"));
        Assert.Null(DefenderScan.ParseId("<Event/>"));
        Assert.Equal(Outcome.Inconclusive, DefenderScan.Classify(action, 0, []).Status);
        // The wait reached its limit: unverified, even if Defender later logs a finished scan.
        var id2 = Guid.NewGuid();
        Assert.Equal(Outcome.Inconclusive, DefenderScan.Classify(action, -1, [new(1000, id2), new(1001, id2)]).Status);
        Assert.False(DefenderScan.Classify(action, 0, [new(1000, id), new(1001, Guid.NewGuid())]).Success);
        Assert.False(DefenderScan.Classify(action, 0, [new(1000, id), new(1002, id), new(1001, id)]).Success);
        Assert.True(DefenderScan.Classify(action, 0, [new(1000, id), new(1001, id)]).Success);
        Assert.Equal(Health.Warning, DefenderScan.Classify(action, 3, [new(1000, id), new(1001, id)]).Health);
    }

    [Fact]
    public void FirmwareSectionsCannotOverrideFatalSeverity()
    {
        const string sections = "boot notification · 1 sections · Intel PMC ×1";
        Assert.True(Cper.PowerTelemetry(sections));
        Assert.Equal(Health.Critical, StorageEvents.HardwareHealth(1, 4));
        Assert.Equal(Health.Critical, StorageEvents.HardwareHealth(null, 2));
        var legacy = new Evidence("Hardware", "machine", Health.NotApplicable, "WHEA-Logger", "Event 1 · fatal · " + sections, Now);
        var current = Readable.Apply(legacy);
        Assert.Equal(Health.Critical, current.Health);
        var inventory = Ready();
        inventory.Checks.Add(current);
        Assert.True(inventory.For(new(Job.Sfc), new(), Now).HardwareRisk);
    }

    [Theory]
    [InlineData("VSS", "Service Stopped, startup Disabled. Writer health unverified.", Health.Warning)]
    [InlineData("System Protection", "Configuration available. Verify per-drive protection in System Protection.", Health.Unknown)]
    [InlineData("SMART", "CriticalWarning 0 · MediaErrors 2", Health.Critical)]
    public void ReadingPreservesUncertaintyAndAdvice(string module, string detail, Health health)
    {
        var original = new Evidence(module, "machine", health, "fixture", detail, Now, Recommendation: "Review");
        Assert.Equal(original, Readable.Apply(original));
    }

    [Fact]
    public void RedactedHardwareDoesNotClaimSuccessOrDriverVerification()
    {
        var driver = new Evidence("Drivers", "local", Health.Warning, "Signed driver inventory", "Device or update details omitted", Now, Recommendation: "Review");
        var shown = Readable.Apply(driver);
        Assert.Equal(Health.Warning, shown.Health);
        Assert.Equal(driver.Recommendation, shown.Recommendation);
        Assert.DoesNotContain("are signed", shown.Detail);
        var device = driver with { Module = "Devices", Health = Health.Unknown };
        Assert.Equal(device, Readable.Apply(device));
        var flushing = driver with { Module = "Buffer flushing", Health = Health.Unsupported };
        Assert.Equal(Health.Unsupported, Readable.Apply(flushing).Health);
    }

    [Fact]
    public void OnlyTheScanWinSteadyStartedCanBeCancelled()
    {
        var start = new DateTime(2026, 12, 18, 10, 0, 0, DateTimeKind.Utc);
        Guid ours = Guid.NewGuid(), other = Guid.NewGuid();
        DefenderScan.LogEntry Begin(Guid id, int kind, int minutes) => new(1000, id, kind, start.AddMinutes(minutes));
        Assert.Equal(ours, DefenderScan.Owned(start, 1, [Begin(ours, 1, 1)]));
        // Wrong kind, started before WinSteady's run, or already finished: never cancelled.
        Assert.Null(DefenderScan.Owned(start, 2, [Begin(ours, 1, 1)]));
        Assert.Null(DefenderScan.Owned(start, 1, [Begin(ours, 1, -1)]));
        Assert.Null(DefenderScan.Owned(start, 1, [Begin(ours, 1, 1), new(1001, ours, null, start.AddMinutes(2))]));
        // Another scan still running makes it ambiguous, even when ours is there too.
        Assert.Null(DefenderScan.Owned(start, 1, [Begin(other, 2, -30), Begin(ours, 1, 1)]));
        Assert.Equal(ours, DefenderScan.Owned(start, 1, [Begin(other, 2, -30), new(1002, other, null, start.AddMinutes(-5)), Begin(ours, 1, 1)]));
        Assert.Null(DefenderScan.Owned(start, 1, []));
    }

    [Fact]
    public void DismissedDefenderWarningStaysDismissedAsDefinitionsAge()
    {
        // The reading as it comes from a real PC with real-time protection turned off.
        Evidence today = new("Defender", "machine", Health.Warning, "Defender",
            "Mode Normal, antivirus True, signature age 0 days, real-time False, on-access False, behavior monitoring False", Now);
        HashSet<string> hidden = [Dismissals.Key(today)];
        Assert.True(Dismissals.Hidden(today with { Observed = Now.AddDays(2), Detail = today.Detail.Replace("age 0", "age 2") }, hidden));
        // Turning other protection on or off is a different issue and shows again.
        Assert.False(Dismissals.Hidden(today with { Detail = today.Detail.Replace("antivirus True", "antivirus False") }, hidden));
    }
    [Fact]
    public void DismissingOneIssueNeverHidesAnother()
    {
        var first = new Evidence("SMART", "one", Health.Warning, "fixture", "wear 81%", Now);
        HashSet<string> hidden = [Dismissals.Key(first)];
        Assert.True(Dismissals.Hidden(first, hidden));
        // The same issue seen again later, with a new number, stays dismissed.
        Assert.True(Dismissals.Hidden(first with { Observed = Now.AddDays(3), Detail = "wear 84%" }, hidden));
        Assert.False(Dismissals.Hidden(first with { Target = "two" }, hidden));
        Assert.False(Dismissals.Hidden(first with { Module = "Disk" }, hidden));
        Assert.False(Dismissals.Hidden(first with { Detail = "spare blocks low" }, hidden));
        Assert.False(Dismissals.Hidden(first with { Recommendation = "Replace the drive." }, hidden));
        Assert.False(Dismissals.Hidden(first with { Health = Health.Critical }, hidden));
        // A machine-wide warning read from the published summary (target "local") is the same issue.
        var defender = new Evidence("Defender", "machine", Health.Warning, "Defender", "Real-time protection is off.", Now);
        HashSet<string> saved = [.. Dismissals.Keys(defender)];
        Assert.True(Dismissals.Hidden(defender with { Target = "local", Observed = Now.AddHours(2) }, saved));
        // Definitions getting a day older is the same issue; out-of-date definitions are a new one.
        var dated = defender with { Detail = "Real-time protection is off, so threats are only caught by scans. Definitions are up to date." };
        HashSet<string> day = [.. Dismissals.Keys(dated)];
        Assert.True(Dismissals.Hidden(dated with { Detail = "Real-time protection is off, so threats are only caught by scans. Definitions are 1 day old." }, day));
        Assert.False(Dismissals.Hidden(dated with { Detail = "Real-time protection is off, so threats are only caught by scans. Definitions are 9 days old." }, day));
        // A device warning dismissed in one view also hides in the published one, but not on another device.
        HashSet<string> disk = [.. Dismissals.Keys(first)];
        Assert.True(Dismissals.Hidden(first with { Target = "local" }, disk));
        Assert.False(Dismissals.Hidden(first with { Target = "two" }, disk));
        Assert.Equal(Health.Warning, first.Health);
    }

    [Fact]
    public void PowerReadingWindowsRefusesKeepsTheReportedOne()
    {
        var sleep = new Evidence("Sleep", "machine", Health.NotApplicable, "Power plan", "Sleep timeout · AC 1800 s", Now);
        var caps = new Evidence("Sleep", "machine", Health.NotApplicable, "GetPwrCapabilities", "S3 True", Now);
        var startup = new Evidence("Fast Startup", "machine", Health.NotApplicable, "powercfg /a and registry", "Fast Startup is on.", Now);
        var summary = new Summary(Now, [sleep, caps, startup], [], null);
        // Only Fast Startup came back: the sleep timer and the power capabilities stay as reported.
        var merged = PowerPlan.Merge(summary, [startup with { Detail = "Fast Startup is off." },
            new("Sleep", "machine", Health.Unknown, "Windows", "Unavailable (0x80004005).", Now)]);
        Assert.Contains(sleep, merged.Checks);
        Assert.Contains(caps, merged.Checks);
        Assert.Equal("Fast Startup is off.", Assert.Single(merged.Checks, e => e.Module == "Fast Startup").Detail);
        Assert.DoesNotContain(merged.Checks, e => e.Source == "Windows");
    }

    [Fact]
    public void LocalAliasesPreserveDriveJoinsWithoutPublishingIds()
    {
        var summary = new Summary(Now, [], [], null);
        foreach (string id in new[] { "A", "B" })
        {
            summary.Checks.Add(new("Free space", "privateVolume" + id, Health.Healthy, "fixture", "", Now));
            summary.Checks.Add(new("Mapping", "privateVolume" + id, Health.Healthy, "fixture", "Disk privateDisk" + id, Now));
            summary.Checks.Add(new("SMART", "privateDisk" + id, Health.Warning, "fixture", "", Now));
        }
        var published = summary.Published();
        Assert.DoesNotContain("private", Wire.Json(published));
        Assert.Equal(Wire.Json(published), Wire.Json(published.Published()));
        Assert.NotEqual(published.Checks[0].Target, published.Checks[3].Target);
        Assert.Equal(published.Checks[0].Target, published.Checks[1].Target);
        Assert.Equal("Disk " + published.Checks[2].Target, published.Checks[1].Detail);
        Assert.All(published.Redacted().Checks, e => Assert.Equal("local", e.Target));
    }

    [Fact]
    public void InstallerCannotLaunchBeforeSignaturePinVersionAndChecksumChecks()
    {
        string pin = new('B', 64);
        var package = new PreparedUpdate(@"C:\O'Brien\setup.exe", new('A', 64), "2.0.0");
        Assert.Throws<InvalidOperationException>(() => Updater.VerificationScript(package, "", "app.exe"));
        Assert.Throws<InvalidOperationException>(() => Updater.VerificationScript(package with { Sha256 = "bad" }, pin, null));
        var verify = Updater.VerificationScript(package, pin, null);
        Assert.DoesNotContain("RunAs", verify);
        var launch = Updater.VerificationScript(package, pin, "app.exe");
        Assert.DoesNotContain(package.Setup, launch);
        Assert.Contains(Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(package.Setup)), launch);
        int run = launch.IndexOf("-Verb RunAs", StringComparison.Ordinal);
        foreach (var check in new[] { "Get-AuthenticodeSignature", "SignatureType", "ProductVersion", "ProductName", "Build($cert)", pin, package.Sha256 })
        {
            Assert.Contains(check, verify);
            Assert.InRange(launch.IndexOf(check, StringComparison.Ordinal), 0, run - 1);
        }
        Assert.True(launch.IndexOf("$lock.Dispose()", StringComparison.Ordinal) > run);
    }
}
