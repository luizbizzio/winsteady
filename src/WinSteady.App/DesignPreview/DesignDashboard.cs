using WinSteady.Core;

namespace WinSteady.App;

internal enum DesignScenario { Healthy, Warning, Critical, Unknown, Blocked, Failed, Interrupted }

// No machine providers, filesystem, Windows assembly or dispatcher references.
internal sealed class DesignDashboard : IDashboardBackend
{
    Settings settings = new();
    readonly List<Result> history = [];
    readonly Dictionary<string, string> changes = [];
    readonly HashSet<string> repaired = [];
    int theme;
    bool monitoring = true;
    TimeOnly registeredTime = new Settings().Maintenance;
    DesignScenario scenario;
    public DesignScenario Scenario { get => scenario; set { scenario = value; Seed(); } }

    // Each scenario starts with a believable past, the way a protection history would: what ran, when, and how it ended.
    void Seed()
    {
        history.Clear();
        var now = DateTimeOffset.UtcNow;
        void Add(Job job, Outcome outcome, Health health, string detail, double hoursAgo, double minutes)
        {
            var started = now.AddHours(-hoursAgo);
            history.Add(new Result(new(job), outcome, health, detail) { Started = started, Ended = started.AddMinutes(minutes) });
        }
        Add(Job.Cleanup, Outcome.Completed, Health.Healthy, "Removed 1.2 GiB of temporary files and expired logs.", 24 * 6, 2);
        Add(Job.CheckDisk, Outcome.Completed, Health.Healthy, "No file system errors found on drive C.", 24 * 4, 9);
        Add(Job.Sfc, Scenario == DesignScenario.Healthy ? Outcome.Repaired : Outcome.Completed, Health.Healthy,
            Scenario == DesignScenario.Healthy ? "Corrupt system files were found and 3 were repaired. The next automatic check confirms they stay clean." : "No integrity violations found.", 24 * 2 + 3, 11);
        switch (scenario)
        {
            case DesignScenario.Warning:
                Add(Job.ScanHealth, Outcome.Completed, Health.Warning, "Windows reported a repairable component-store problem.", 5, 4);
                Add(Job.RestoreHealth, Outcome.Deferred, Health.Warning, "Waiting for the PC to be idle before repairing.", 4, 0);
                break;
            case DesignScenario.Critical:
                Add(Job.ScanHealth, Outcome.Completed, Health.Healthy, "No component corruption detected.", 24 + 2, 4);
                Add(Job.Retrim, Outcome.Deferred, Health.Critical, "Skipped because the drive reported a critical warning.", 3, 0);
                break;
            case DesignScenario.Unknown:
                Add(Job.ScanHealth, Outcome.Inconclusive, Health.Unknown, "The scan ended without a clear result.", 6, 3);
                break;
            case DesignScenario.Blocked:
                Add(Job.ScanHealth, Outcome.Deferred, Health.Healthy, "An active power request deferred this routine.", 26, 0);
                Add(Job.ScanHealth, Outcome.Deferred, Health.Healthy, "An active power request deferred this routine.", 2, 0);
                break;
            case DesignScenario.Failed:
                Add(Job.ScanHealth, Outcome.Completed, Health.Warning, "Windows reported a repairable component-store problem.", 26, 4);
                Add(Job.RestoreHealth, Outcome.Failed, Health.Warning, "Windows could not repair the component store (error 0x800f081f).", 3, 14);
                break;
            case DesignScenario.Interrupted:
                Add(Job.Sfc, Outcome.Interrupted, Health.Unknown, "The scan stopped before it finished, after the PC restarted.", 2, 6);
                break;
            default:
                Add(Job.ScanHealth, Outcome.Completed, Health.Healthy, "No component corruption detected.", 5, 4);
                break;
        }
    }

    public DesignDashboard() => Seed();
    public bool Installed => true; // Show the installed control catalog.
    public bool Administrator => true; // Show the administrator controls without changing the token.
    public (bool Settings, bool Offline, bool Restart, bool Cleanup, bool Automation) Features => (true, true, true, true, true);
    // The preview shows the welcome guide only when asked, so automation is not blocked by a dialog.
    ShellPrefs shell = new();
    public ShellPrefs ReadShell() => shell;
    public void SaveShell(ShellPrefs value) => shell = value;
    public bool ReadSetupDone() => Environment.GetEnvironmentVariable("WINSTEADY_PREVIEW_WELCOME") != "1";
    public string Version => Updater.CurrentVersion();
    // Simulated: no network. A newer version is always "published", and installing it only reports what it would do.
    public async Task<UpdateOffer?> CheckForUpdate(CancellationToken cancel)
    {
        await Task.Delay(600, cancel);
        return new("0.2.0", new("https://github.com/luizbizzio/winsteady/releases/download/v0.2.0/WinSteady-Setup-x64.exe"), new("https://github.com/luizbizzio/winsteady/releases/download/v0.2.0/SHA256SUMS.txt"));
    }
    public async Task<PreparedUpdate> PrepareUpdate(UpdateOffer offer, IProgress<string> progress, CancellationToken cancel)
    {
        foreach (var step in new[] { "Downloading the update…", "Verifying the update…" }) { progress.Report(step); await Task.Delay(700, cancel); }
        return new("", "", offer.Version);
    }
    public void InstallUpdate(PreparedUpdate update) { }
    public int ReadTheme() => theme;
    public MonitoringReading ReadMonitoring()
    {
        var now = DateTimeOffset.Now;
        var next = now.Date + registeredTime.ToTimeSpan();
        if (next <= now.LocalDateTime) next = next.AddDays(1);
        return new(monitoring ? "Enabled (simulated)" : "Off (simulated)", monitoring ? new DateTimeOffset(next) : null, now, monitoring);
    }
    public void SaveTheme(int value) => theme = value;
    public string Export(Summary summary, string path) => "Simulated export complete. No file was written.";

    Health ScenarioHealth => Scenario switch
    {
        DesignScenario.Healthy => Health.Healthy,
        DesignScenario.Warning => Health.Warning,
        DesignScenario.Critical => Health.Critical,
        _ => Health.Unknown
    };

    public Summary Last()
    {
        var now = DateTimeOffset.UtcNow;
        var readings = new List<Evidence>();
        void Reading(string module, Health health, string detail, string? action = null, int ago = 1, Dictionary<string, double>? metrics = null, string target = "example PC") =>
            readings.Add(new(module, target, health, "Design fixture", detail, now.AddMinutes(-ago), "Simulated example", action, metrics));

        bool unknown = Scenario == DesignScenario.Unknown;
        Reading("Windows", Health.NotApplicable, "Windows 11 Enterprise · x64");
        bool scanProblem = Scenario == DesignScenario.Warning && !repaired.Contains("RestoreHealth");
        Reading("ScanHealth", unknown ? Health.Unknown : scanProblem ? Health.Warning : Health.Healthy,
            unknown ? "No current component-store scan is available." : scanProblem ? "Windows reported a repairable component-store problem." : "No component corruption detected.",
            scanProblem ? "Review Windows integrity and back up your files before planning repairs." : null);
        Reading("Sfc", unknown ? Health.Unknown : Health.Healthy, unknown ? "The previous scan could not establish system file integrity." : "The system file check reported no integrity violations.");
        Reading("Volume verification", Health.NotApplicable, "Windows volume C: is mapped to a fixed NTFS volume.");
        Reading("CheckDisk", Health.Healthy, "The last online scan reported no filesystem errors.");
        Reading("Free space", Scenario == DesignScenario.Warning ? Health.Warning : Health.Healthy,
            Scenario == DesignScenario.Warning ? "C: · NTFS · 13.4 GiB available of 476.9 GiB" : "C: · NTFS · 172.4 GiB available of 476.9 GiB",
            Scenario == DesignScenario.Warning ? "Review cleanup estimates or move large files before servicing Windows." : null,
            metrics: new() { ["FreeBytes"] = (Scenario == DesignScenario.Warning ? 13.4 : 172.4) * 1073741824, ["CapacityBytes"] = 476.9 * 1073741824, ["WindowsVolume"] = 1 }, target: "C:");
        Reading("Mapping", Health.Healthy, "Disk disk-1", metrics: new() { ["Ssd"] = 1 }, target: "C:");
        Reading("Free space", Health.Healthy, "E: NTFS · 140.2 GiB available of 200.0 GiB",
            metrics: new() { ["FreeBytes"] = 140.2 * 1073741824, ["CapacityBytes"] = 200.0 * 1073741824 }, target: "E:");
        Reading("Mapping", Health.Healthy, "Disk disk-1", metrics: new() { ["Ssd"] = 1 }, target: "E:");
        Reading("Disk", Health.Healthy, "Example NVMe SSD 512 GB · bus 17 · operational 2", target: "disk-1");
        Reading("Disk", Health.Healthy, "Example hard drive 1 TB · bus 11 · operational 2", target: "disk-2");
        Reading("Mapping", Health.Healthy, "Disk disk-2", metrics: new() { ["Ssd"] = 0 }, target: "D:");
        Reading("Free space", Health.Healthy, "D: NTFS · 612.3 GiB available of 931.5 GiB",
            metrics: new() { ["FreeBytes"] = 612.3 * 1073741824, ["CapacityBytes"] = 931.5 * 1073741824 }, target: "D:");
        Reading("SMART", unknown ? Health.Unsupported : Scenario == DesignScenario.Critical ? Health.Critical : Health.Healthy,
            unknown ? "The example storage controller does not expose a readable drive health log." : Scenario == DesignScenario.Critical ? "The NVMe drive reported a critical reliability warning." : "NVMe SSD · 34 °C · no warnings.",
            Scenario == DesignScenario.Critical ? "Back up important data before running storage maintenance." : null,
            metrics: unknown ? null : new() { ["Temperature"] = 34, ["PercentageUsed"] = Scenario == DesignScenario.Critical ? 92 : 3 }, target: "disk-1");
        string trim = changes.GetValueOrDefault("trim", Scenario == DesignScenario.Healthy ? "enabled" : "disabled");
        Reading("TRIM", trim == "enabled" ? Health.Healthy : Health.Warning, $"NTFS delete notifications are {trim} on the example PC.");
        Reading("Write cache", Health.NotApplicable, unknown ? "The example drive reports write caching enabled." : "The example drive reports write caching disabled.");
        Reading("Buffer flushing", unknown ? Health.Unsupported : Health.NotApplicable,
            unknown ? "The example storage controller does not expose the effective buffering policy." : "Buffer flushing does not apply to the inactive write cache on the example drive.");
        if (Scenario == DesignScenario.Critical) Reading("Hardware", Health.Critical, "Windows logged a fatal hardware error. The available record does not identify a failed component.",
            "Review the hardware event and its timestamp before making changes.", 660);
        Reading("Devices", Health.Healthy, "No device errors reported.");
        Reading("Battery", Health.NotApplicable, "The example PC has no battery.");
        Reading("Updates", Health.NotApplicable, "Latest quality update installed.", ago: 170);
        Reading("Servicing", Health.Healthy, "Windows did not report active component servicing.");
        Reading("Restart", Scenario == DesignScenario.Blocked ? Health.Warning : Health.NotApplicable,
            Scenario == DesignScenario.Blocked ? "The restart is on hold: you are signed in and Windows has an active power request." : "No restart is pending in this assessment.");
        Reading("Power", Health.Healthy, "Connected to AC power.");
        Reading("Full boot", Health.NotApplicable, "3 days, 5 hours ago");
        bool fastStartup = changes.GetValueOrDefault("faststartup", "enabled") == "enabled";
        Reading("Fast Startup", Health.NotApplicable, fastStartup ? "Fast Startup is on." : "Fast Startup is off.", metrics: new() { ["Enabled"] = fastStartup ? 1 : 0 });
        Reading("Hibernation", Health.NotApplicable, $"Example mode: {changes.GetValueOrDefault("type", "reduced")} · plugged in: {changes.GetValueOrDefault("ac", "not set")} · battery: {changes.GetValueOrDefault("dc", "not set")}.",
            metrics: new() { ["Full"] = changes.GetValueOrDefault("type", "reduced") == "full" ? 1 : 0,
                ["AcSeconds"] = changes.ContainsKey("ac") ? settings.HibernateMinutes * 60 : 0, ["DcSeconds"] = changes.ContainsKey("dc") ? settings.HibernateBatteryMinutes * 60 : 0 });
        Reading("WinRE", Health.Healthy, "Recovery tools are enabled.");
        Reading("Restore points", Health.NotApplicable, "Last created yesterday.");
        Reading("Antivirus", unknown ? Health.Unknown : Health.Healthy, unknown ? "The registered provider state is unavailable." : "Microsoft Defender is active.");
        Reading("Defender", Health.Healthy, "Real-time protection is on. Security intelligence is current.");
        Reading("Encryption", Health.Healthy, "C: is encrypted. BitLocker protection is on.");

        return new Summary(now.AddMinutes(-1), readings, history.ToList(), monitoring ? now.AddHours(1) : null) { Preferences = settings };
    }

    public (Summary Snapshot, List<Result>? Plan) Collect(bool preview, CancellationToken cancel, IProgress<(int Percent, string Stage)>? progress = null)
    {
        cancel.ThrowIfCancellationRequested();
        // The example has no real work, so walk through the same stages with short pauses to show the progress display.
        foreach (var (percent, stage) in new[] { (4, "Reading system and power state"), (15, "Checking drives"), (28, "Checking storage policy and hardware events"),
            (40, "Checking volumes"), (50, "Checking restart and servicing state"), (60, "Reading update and event history"), (76, "Reading power settings"),
            (86, "Checking recovery and security"), (96, "Preparing results") })
        {
            progress?.Report((percent, stage));
            if (progress != null) cancel.WaitHandle.WaitOne(350);
            cancel.ThrowIfCancellationRequested();
        }
        Result Interval(Job job, int days) => new(new(job), days == 0 ? Outcome.Skipped :
            Scenario == DesignScenario.Blocked ? Outcome.Deferred : Outcome.NotDue, ScenarioHealth,
            days == 0 ? "Periodic execution is off." : Scenario == DesignScenario.Blocked ?
                "An active power request deferred this routine." : $"Simulated interval: {Presentation.FormatSaved("Days", days.ToString(System.Globalization.CultureInfo.InvariantCulture))}.");
        var scan = new Result(new(Job.ScanHealth), Outcome.Completed, ScenarioHealth, "Simulated scan") { Ended = DateTimeOffset.UtcNow };
        var journal = new History();
        foreach (var item in history) journal.Record(item, TimeZoneInfo.Local, settings);
        string? reason = RestoreSchedule.Reason(settings, journal, new Inventory(), scan, DateTimeOffset.UtcNow, TimeZoneInfo.Local);
        var restore = new Result(new(Job.RestoreHealth), reason == null ? Outcome.NotDue :
            Scenario == DesignScenario.Blocked ? Outcome.Deferred : Outcome.Skipped, ScenarioHealth,
            reason == null ? Presentation.RestoreHint(settings.RestoreHealthPolicy) : $"Simulation only. {reason}.");
        return (Last(), preview ? [
            Interval(Job.Sfc, settings.SfcDays), Interval(Job.ScanHealth, settings.ScanHealthDays), restore,
            Interval(Job.CheckDisk, settings.CheckDiskDays), Interval(Job.Retrim, settings.RetrimDays),
            Interval(Job.Cleanup, settings.CleanupDays ?? settings.WeeklyDays), Interval(Job.ComponentCleanup, settings.ComponentCleanupDays)] : null);
    }

    public DashboardResponse Execute(string[] args, bool preview, Func<string, bool> confirm, IProgress<string> progress)
    {
        DashboardResponse Text(string detail, int code = 0) => new(code, [new("Design preview", "Simulated", detail, "In-memory design state")]);
        DashboardResponse Preferences() => new(0, DashboardModel.SettingsRows(settings, Features), settings, Last());
        if (args is ["configure"]) return Preferences();
        if (args is ["configure", var key, var value])
        {
            Settings next;
            try { next = SettingsEditor.Change(settings, key, value); }
            catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException) { return Text("Invalid configuration value.", 2); }
            if (!preview && !confirm($"Change machine setting {key} to {value}?")) return Text("Confirmation declined.", 6);
            if (!preview) settings = next;
            return Preferences();
        }
        if (preview)
        {
            string assessment = args switch
            {
                ["cleanup", var category] => $"{Presentation.CleanupLabel(category)}: 24 files, 12 MiB, 3 skipped.",
                ["restart"] => $"{Scenario} restart eligibility. Two interactive sessions.",
                ["boot-check"] => $"{Scenario} conditional boot check assessment for the example system volume.",
                ["trim", _] => $"Example delete notifications: {changes.GetValueOrDefault("trim", "disabled")}.",
                ["hibernate", _] => $"Example hibernation mode: {changes.GetValueOrDefault("type", "reduced")}.",
                ["faststartup", _] => $"Example Fast Startup: {changes.GetValueOrDefault("faststartup", "enabled")}.",
                _ => $"{Scenario} assessment."
            };
            return Text(assessment);
        }
        if (!DashboardModel.Sections.Keys.SelectMany(page => DashboardModel.Actions(page, true, Features))
            .Any(action => !action.Preview && action.Preference == null && action.Arguments.SequenceEqual(args)) && args is not ["design-restart"])
            return Text("Unknown design action.", 2);
        var action = DashboardModel.Sections.Keys.SelectMany(page => DashboardModel.Actions(page, true, Features))
            .FirstOrDefault(candidate => !candidate.Preview && candidate.Arguments.SequenceEqual(args));
        var label = action?.Label ?? "Simulate scheduled restart";
        if (!confirm($"{label}? This affects only the current design session.")) return Text("Confirmation declined.", 6);
        var started = DateTimeOffset.UtcNow;
        for (int step = 1; step <= 3; step++)
        {
            progress.Report($"{label} · {step * 100 / 3}% simulated");
            Thread.Sleep(250);
        }
        var outcome = Scenario switch
        {
            DesignScenario.Blocked or DesignScenario.Critical => Outcome.Deferred,
            DesignScenario.Failed => Outcome.Failed,
            DesignScenario.Interrupted => Outcome.Interrupted,
            DesignScenario.Unknown => Outcome.Inconclusive,
            _ => Outcome.Completed
        };
        var job = args switch
        {
            ["repair", var name] when Enum.TryParse<Job>(name, out var repair) => repair,
            ["boot-check"] => Job.BootCheck,
            ["cleanup", _] => Job.Cleanup,
            ["trim", _] => Job.TrimEnable,
            ["hibernate", _] or ["faststartup", _] => Job.Hibernate,
            ["rollback", _] or ["reconcile"] => Job.Rollback,
            ["design-restart"] or ["restart", "now"] => Job.Restart,
            _ => Job.ScanHealth
        };
        if (outcome == Outcome.Completed)
        {
            if (args is ["schedule", var mode])
            {
                monitoring = mode == "enable";
                if (monitoring) registeredTime = settings.Maintenance;
            }
            if (args is ["repair", "RestoreHealth"]) repaired.Add("RestoreHealth");
            if (args is ["trim", _]) changes["trim"] = "enabled";
            if (args is ["faststartup", var startupMode]) changes["faststartup"] = startupMode == "enable" ? "enabled" : "disabled";
            if (args is ["hibernate", var modeValue]) changes[modeValue == "full" ? "type" : modeValue] = modeValue == "full" ? "full" : $"{(modeValue == "dc" ? settings.HibernateBatteryMinutes : settings.HibernateMinutes)} minutes";
            if (args is ["rollback", var setting]) changes.Remove(setting);
        }
        var detail = outcome switch
        {
            Outcome.Deferred => "The simulated safety check deferred the operation. No change was applied.",
            Outcome.Failed => "The example operation returned a failure. Check the result before retrying.",
            Outcome.Interrupted => "The example operation ended before it finished. See History.",
            Outcome.Inconclusive => "The example operation finished, but the result could not be confirmed.",
            _ => "The simulated operation completed. No Windows changes were made."
        };
        var result = new Result(new(job), outcome, ScenarioHealth, detail)
        { Started = started, Ended = DateTimeOffset.UtcNow };
        if (args is not (["schedule", _] or ["run"])) history.Add(result);
        return new(OperationExit.Code([result]), [new(Presentation.JobLabel(job), outcome.ToString(), result.Detail, "Simulated operation")], Snapshot: Last());
    }
}
