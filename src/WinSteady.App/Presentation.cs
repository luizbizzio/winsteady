using System.Globalization;
using WinSteady.Core;

namespace WinSteady.App;

// Name is how the code finds a page; Label is what the sidebar shows, in the chosen language.
internal record PageInfo(string Name, string Icon, string Description)
{
    public string Label => Loc.T(Name);
    public string Alert => Loc.T("Something needs attention");
}

internal static class Presentation
{
    internal static (double Free, double Capacity)? Capacity(Evidence evidence)
    {
        if (evidence.Metrics is not { } metrics || !metrics.TryGetValue("FreeBytes", out double free) ||
            !metrics.TryGetValue("CapacityBytes", out double capacity) || !double.IsFinite(free) ||
            !double.IsFinite(capacity) || capacity <= 0 || free < 0 || free > capacity) return null;
        return (free, capacity);
    }

    internal static Result? LatestIntegrityRun(IEnumerable<Result> history) => history
        .Where(result => result.Action.Job is Job.ScanHealth or Job.RestoreHealth or Job.Sfc or Job.CheckDisk &&
            result.Status is not (Outcome.NotDue or Outcome.Skipped))
        .MaxBy(result => result.Started);

    // A user selection authorizes only the exact preference being edited.
    internal static bool MatchesEdit(DashboardAction action, string? value, string prompt) =>
        action is { Administrator: true, Preview: false, Preference: { } key, Arguments: ["configure", var field] } &&
        field == key && !string.IsNullOrWhiteSpace(value) && prompt == $"Change machine setting {key} to {value.Trim()}?";

    internal static string ActionVerb(DashboardAction action) => action.Arguments switch
    {
        ["repair", "RestorePoint"] => "Create",
        ["repair", _] => "Run",
        ["cleanup", _] => action.Preview ? "Run" : "Clean",
        ["reconcile"] => "Review",
        // Full shutdown is the opposite of Fast Startup: turning it on turns Fast Startup off.
        ["faststartup", "disable"] => "Turn on",
        ["faststartup", _] => "Turn off",
        ["rollback", _] => "Undo",
        ["schedule", "enable"] => "Apply",
        ["schedule", "disable"] => "Disable",
        ["boot-check"] => action.Preview ? "Run" : "Schedule",
        ["trim", _] or ["hibernate", "full"] => action.Preview ? "Run" : "Enable",
        ["hibernate", _] => "Apply",
        ["run"] => "Run",
        ["hardware", "reviewed"] => "Mark as reviewed",
        ["restart", "now"] => "Restart",
        ["design-restart"] => "Simulate",
        _ => "Check"
    };
    internal static readonly PageInfo[] Pages =
    [
        new("Overview", "\uE80F", "How your PC is doing."),
        new("Maintenance", "\uE787", "Choose what runs automatically, and when."),
        new("Windows integrity", "\uE9F9", "Check Windows system files and the system drive."),
        new("Storage", "\uEDA2", "Free space and drive health."),
        new("Hardware", "\uE950", "Devices, hardware errors and unexpected shutdowns."),
        new("Windows Update", "\uE895", "Update history, and whether a restart is waiting."),
        new("Power", "\uE7E8", "Startup, hibernation and restarts."),
        new("Recovery", "\uE777", "Recovery tools and restore points."),
        new("Security", "\uEA18", "Antivirus, Defender and BitLocker."),
        new("History", "\uE81C", "What WinSteady has run, and how it went."),
        new("Settings", "\uE713", "Appearance and optional drive monitoring."),
        new("About", "\uE946", "Version, source code and license.")
    ];

    // Every page lives under exactly one sidebar destination. Health and Storage group several pages behind tabs.
    internal static readonly string[] HealthPages = ["Windows integrity", "Hardware", "Windows Update", "Security", "Recovery", "Storage", "Power"];
    internal static string Destination(string page) => HealthPages.Contains(page) ? "Health" :
        page == "Cleanup" ? "Maintenance" : page; // Cleanup only holds actions now; they are shown in Maintenance and Settings.

    internal static PageInfo? Shortcut(System.Windows.Input.Key key)
    {
        int index = key - System.Windows.Input.Key.D1;
        return index >= 0 && index < Navigation.Length && index < 9 ? Navigation[index] : null;
    }

    internal static readonly PageInfo[] Navigation =
    [
        Pages[0], new("Health", "\uE9D9", "Windows files, hardware, updates, security, recovery, storage and power."),
        Pages[1], Pages[^3], Pages[^2], Pages[^1]
    ];

    // Remaining life of an SSD, from the percentage the drive reports as used.
    internal static double? LifeLeft(Evidence? e)
    {
        if (e?.Metrics is not { } m) return null;
        foreach (var key in new[] { "PercentageUsed", "Wear" })
            if (m.TryGetValue(key, out var used) && double.IsFinite(used) && used is >= 0 and <= 100) return 100 - used;
        return null;
    }

    internal static int[] Intervals(bool allowOff) =>
        [.. (allowOff ? new[] { 0 } : Array.Empty<int>()), 1, 3, 7, 14, 30,
            .. Enumerable.Range(2, 89).Where(n => n is not (3 or 7 or 14 or 30))];

    internal static string RoutineHistory(Job job, IEnumerable<Result> history, int days, DateTimeOffset now)
    {
        var last = history.Where(r => r.Action.Job == job && r.Status is not (Outcome.NotDue or Outcome.Skipped))
            .MaxBy(r => r.Started);
        if (last == null) return "";
        string status = job == Job.Sfc && last.Status == Outcome.Completed && !last.Success ? "Inconclusive" : last.Status.ToString();
        string label = $"{Loc.T(OutcomeLabel(status))} · {Time(last.Ended ?? last.Started)}";
        // Per-volume jobs can have different due dates. A policy interval is never a verified task run.
        if (days is < 1 or > 90 || !last.Success || last.Ended is not { } end || end > now ||
            job is not (Job.Sfc or Job.ScanHealth) || end.Year >= 9999) return label;
        var due = days == 1 ? end.LocalDateTime.Date.AddDays(1) : end.AddDays(days).LocalDateTime;
        return label + " · " + (due <= now.LocalDateTime ? Loc.T("Interval reached") : Loc.T("Due {0:d}", due));
    }

    // Problems from the previous check that the new check no longer reports.
    // Older history lists what each cleanup step counted. Only the total matters.
    internal static string PlainCleanup(string detail)
    {
        var old = System.Text.RegularExpressions.Regex.Match(detail, @"^Windows Temp (\d+) files, (\d+) old error reports and (\d+) expired");
        if (!old.Success) return detail;
        long removed = Enumerable.Range(1, 3).Sum(i => long.Parse(old.Groups[i].Value, System.Globalization.CultureInfo.InvariantCulture));
        return removed == 0 ? Loc.T("Nothing old to remove.") : removed == 1 ? Loc.T("Removed 1 old file.") : Loc.T("Removed {0} old files.", removed);
    }

    internal static string[] Resolved(IEnumerable<Evidence> before, IEnumerable<Evidence> after)
    {
        var now = after.ToArray();
        return before.Where(b => b.Health is Health.Warning or Health.Critical)
            .Where(b => now.Any(a => a.Module == b.Module && a.Target == b.Target && a.Health is Health.Healthy or Health.NotApplicable) &&
                !now.Any(a => a.Module == b.Module && a.Health is Health.Warning or Health.Critical))
            .Select(b => EvidenceLabel(b.Module)).Distinct().ToArray();
    }

    internal static string HealthLabel(Health health) => health switch
    {
        Health.Healthy => "Healthy", Health.Warning => "Attention", Health.Critical => "Critical",
        Health.Unsupported => "Unsupported", Health.NotApplicable => "Informational", _ => "Unknown"
    };

    internal static string OutcomeLabel(string status) => status switch
    {
        "NotDue" => "Not due", "Deferred" => "Deferred", "PendingRestart" => "Restart required",
        "Inconclusive" => "Could not confirm", "NotApplicable" => "For information", _ => status
    };

    // Windows error codes are known by their hexadecimal form (0x800F0915), the one to search for. Small exit codes stay as they are.
    internal static string ExitCode(int code) => code < 0 ? $"0x{code:X8}" : code.ToString(CultureInfo.InvariantCulture);

    // The latest run of some job stopped midway or waits for a restart.
    internal static bool NeedsReview(IEnumerable<Result> history) => history.GroupBy(r => (r.Action.Job, r.Action.Target))
        .Any(g => g.MaxBy(r => r.Started)!.Status is Outcome.Interrupted or Outcome.PendingRestart);

    internal static string JobLabel(Job job) => job switch
    {
        Job.ScanHealth => "Scan Windows components", Job.RestoreHealth => "Repair Windows components",
        Job.Sfc => "Check system files", Job.CheckDisk => "Scan system drive", Job.SpotFix => "Targeted disk repair",
        Job.Fix => "Disk repair", Job.Surface or Job.BadClusters => "Extended disk scan", Job.Retrim => "Trim system SSD", Job.DefenderScan => "Defender quick scan", Job.DefenderFullScan => "Defender full scan", Job.Defrag => "Optimize hard drive",
        Job.Cleanup => "Temporary file cleanup", Job.ComponentCleanup => "Clean Windows components", Job.RestorePoint => "Create restore point", Job.Restart => "Scheduled restart",
        Job.TrimEnable => "TRIM policy change", Job.Hibernate => "Hibernation change", Job.QuickRecovery => "Quick machine recovery",
        Job.Rollback => "Recovery or rollback", Job.BootCheck => "Boot-time disk check", _ => "Maintenance"
    };

    internal static string CleanupLabel(string name) => name switch
    {
        "UserTemp" => "User temporary files", "WindowsTemp" => "Windows temporary files", "Logs" => "WinSteady logs", _ => "Cleanup estimate"
    };

    internal static string FileSize(long bytes) => bytes switch
    {
        // GB as File Explorer shows it (powers of 1024), so the numbers match what Windows says.
        >= 1073741824 => Loc.T("{0:N1} GB", bytes / 1073741824d), >= 1048576 => Loc.T("{0:N1} MB", bytes / 1048576d),
        >= 1024 => Loc.T("{0:N1} KB", bytes / 1024d), _ => Loc.T("{0:N0} bytes", bytes)
    };

    internal static string EvidenceLabel(string module) => module switch
    {
        "Windows" => "Windows platform", "ScanHealth" => "Scan Windows components", "RestoreHealth" => "Repair Windows components", "Sfc" => "Check system files",
        "CheckDisk" => "Scan system drive", "BootCheck" or "Offline repair" => "Boot-time disk check",
        "Volume flags" => "Volume flags and dirty status", "NTFS review" => "NTFS file system",
        "SMART" => "Drive health indicators", "Disk" => "Physical drives", "Mapping" => "Volume-to-drive mapping",
        "Retrim" => "Trim system SSD", "DefenderScan" => "Defender quick scan", "DefenderFullScan" => "Defender full scan", "Fast Startup" => "Full shutdown", "Trend" => "Changes since the last check",
        "Devices" or "Drivers" => "Device and driver status", "Driver" => "Driver load event",
        "Hardware" => "Hardware events", "Pagefile" => "Virtual memory", "BugCheck" => "Windows stop error", "Boot" => "Boot event",
        "Updates" => "Update history", "Timeline" => "Correlated Windows events", "Restart" => "Restart needed",
        "Power" => "Power source", "Uptime" => "Reported uptime", "Full boot" => "Full boot verification",
        "WinRE" => "Windows recovery tools", "Quick recovery" => "Quick recovery options", "Servicing" => "Update service", "VSS" => "Shadow copies", "RestorePoint" => "Restore point creation",
        "Defender" => "Microsoft Defender", "Antivirus" => "Antivirus programs", "Encryption" => "BitLocker", _ => module
    };

    internal static IEnumerable<Evidence> EvidenceFor(string page, IEnumerable<Evidence> checks) => page switch
    {
        "Hardware" => checks.Where(e => e.Module != "Driver" && DashboardModel.Sections[page].Contains(e.Module)),
        "History" => checks.Where(e => e.Module == "Driver" || !DashboardModel.Sections.Values.Any(modules => modules.Contains(e.Module))),
        _ => checks.Where(e => DashboardModel.Sections[page].Contains(e.Module))
    };

    internal static Evidence? OverviewReading(IEnumerable<Evidence> checks, string[] modules, DateTimeOffset now) =>
        checks.Where(e => modules.Contains(e.Module))
            .OrderBy(e => e.Health switch
            {
                Health.Critical => 0, Health.Warning => 1, Health.Unknown => 2, Health.Unsupported => 3,
                _ => e.Expired(now) ? 5 : 4
            })
            .ThenByDescending(e => e.Metrics?.GetValueOrDefault("WindowsVolume") == 1)
            .ThenBy(e => Array.IndexOf(modules, e.Module))
            .ThenByDescending(e => e.Observed).FirstOrDefault();

    internal static Health Coverage(IEnumerable<Evidence> evidence, DateTimeOffset now)
    {
        var checks = evidence.ToArray();
        if (checks.Any(c => c.Health == Health.Critical)) return Health.Critical;
        if (checks.Any(c => c.Health == Health.Warning)) return Health.Warning;
        if (checks.Length == 0 || checks.Any(c => c.Health == Health.Unknown || c.Expired(now))) return Health.Unknown;
        if (checks.Any(c => c.Health == Health.Unsupported)) return Health.Unsupported;
        return checks.Any(c => c.Health == Health.Healthy) ? Health.Healthy : Health.NotApplicable;
    }

    internal static Health Coverage(Summary? summary, DateTimeOffset now)
    {
        var observed = Coverage(summary?.Checks ?? [], now);
        if (observed is Health.Critical or Health.Warning) return observed;
        return summary == null || summary.Created > now || now - summary.Created > TimeSpan.FromHours(32) ? Health.Unknown : observed;
    }

    internal static string RestoreHint(string value) => value switch
    {
        RestoreSchedule.Smart => "Runs only when a scan finds damage, or when updates or scans keep failing (DISM /RestoreHealth).",
        RestoreSchedule.CorruptionOnly => "Only after ScanHealth reports repairable corruption.",
        RestoreSchedule.ManualOnly => "Run only when you choose Repair. SFC follows the repair.",
        "" => "Repair Windows components, then check system files.",
        _ => "Run when due or sooner if ScanHealth detects repairable corruption. SFC follows."
    };

    internal static string FormatSaved(string key, string value)
    {
        if (value.Length == 0) return "Not set";
        if (key == "PauseDays") return value switch { "0" => "Not paused", "1" => "1 day", "7" => "1 week", "30" => "1 month", _ => Loc.T("{0} days", value) };
        if (key == "RestoreHealthPolicy") return value switch
        {
            RestoreSchedule.Smart => "If damaged", RestoreSchedule.CorruptionOnly => "Only after a scan finds damage",
            RestoreSchedule.ManualOnly => "Never", RestoreSchedule.Weekly => "Every week",
            RestoreSchedule.Monthly => "Every month", "1" => "Every day", _ => Loc.T("Every {0} days", value)
        };
        if (value is "true" or "false") return value == "true" ? "On" : "Off";
        if (key is "TempDays" or "LogDays" or "HistoryDays") return Loc.T("{0} days", value);
        if (key.EndsWith("Days", StringComparison.Ordinal))
            return value switch { "0" => "Never", "1" => "Every day", "7" => "Every week", "30" => "Every month", _ => Loc.T("Every {0} days", value) };
        if (key.EndsWith("Minutes", StringComparison.Ordinal)) return Loc.T("{0} min", value);
        if (key.EndsWith("GiB", StringComparison.Ordinal)) return Loc.T("{0} GB", value);
        if (key == "MaxCpuPercent" && value == "0") return "Off";
        if (key.EndsWith("Percent", StringComparison.Ordinal)) return $"{value}%";
        return value;
    }

    internal static string SettingDescription(string key) => key switch
    {
        "Maintenance" => "Local time. The Windows task follows when you change it.",
        "WeeklyDays" => "How often WinSteady creates a restore point. Needs Create restore points.",
        "ScanHealthDays" => "Checks Windows components for corruption (DISM /ScanHealth).",
        "SfcDays" => "Checks and repairs system files (sfc /scannow). Also runs after a DISM repair.",
        "CheckDiskDays" => "Scans the Windows drive for file system errors while you work (chkdsk /scan).",
        "CleanupDays" => "Deletes old temporary files and error reports, the update sharing cache and expired WinSteady logs.",
        "ComponentCleanupDays" => "Removes old versions left behind by Windows updates (DISM /StartComponentCleanup).",
        "DefragDays" => "Defragments hard drives. SSDs are never touched.",
        "DefenderScanDays" => "Microsoft Defender looks for threats in the usual places.",
        "DefenderFullScanDays" => "Checks every file. It can take hours.",
        "RetrimDays" => "Tells the SSD which blocks are free, so it stays fast (Optimize-Volume -ReTrim).",
        "MaxCpuPercent" => "When on, maintenance waits while the whole CPU is busier than this. Off: it runs however busy the PC is.",
        "PauseDays" => "Stops the automatic run for a while.",
        "Automatic" => "Runs what is due every day at the time shown.",
        "OnlyOnAc" => "When off, only the Windows component scan and Defender quick scan can run on battery. Repairs and cleanup still require AC power.",
        "BlockWindow" => "The automatic run is skipped between these times.",
        "BlockedStart" or "BlockedEnd" => "Local time. The period can cross midnight.",
        "RetryLimit" => "How many times something that failed is tried again within hours. After that, it waits for its usual interval.",
        "WarningGiB" => "Warns when a drive has less free space than this.",
        "CriticalGiB" => "Shows a problem below this. Keep it under the warning.",
        "WarningPercent" => "The same warning, as a share of the drive.",
        "CriticalPercent" => "The same problem level, as a share of the drive.",
        "AllowWindowsUpdateSource" => "Lets Windows download repair files when it needs them.",
        "NotifySuccess" => "Problems are always shown.",
        "HibernateMinutes" => "Minutes of sleep before the PC hibernates while plugged in.",
        "HibernateBatteryMinutes" => "Minutes of sleep before the PC hibernates on battery.",
        "RestartDays" => "Restarts after this many days, only inside the window below, when nobody is using the PC.",
        "WindowStart" or "WindowEnd" => "Local time. The window can cross midnight.",
        "IdleMinutes" => "Only restarts after this much idle time.",
        "CountdownMinutes" => "Time you have to cancel.",
        "RestorePoints" => "Lets WinSteady create restore points on the schedule below.",
        "TempDays" => "Newer files are left alone.",
        "LogDays" => "Older logs are deleted.",
        "HistoryDays" => "Older results are deleted.",
        _ => ""
    };

    internal static string ActionDescription(string[] args) => args switch
    {
        ["repair", "ScanHealth"] => "Check the component store for corruption.",
        ["repair", "RestoreHealth"] => "Repair the component store, then check protected system files.",
        ["repair", "Sfc"] => "Check protected files. Windows can repair them during the scan.",
        ["repair", "CheckDisk"] => "Scan the system NTFS volume online. Windows may repair files or metadata.",
        ["repair", "DefenderScan"] => "Run a Microsoft Defender quick scan.",
        ["repair", "DefenderFullScan"] => "Run a Microsoft Defender full scan.",
        ["repair", "Retrim"] => "Tell the SSD which blocks are free, if Windows confirms it is safe.",
        ["repair", "Defrag"] => "Defragment a hard drive, if Windows confirms it is a hard disk.",
        ["repair", "ComponentCleanup"] => "Remove old versions of Windows components left behind by updates.",
        ["repair", "RestorePoint"] => "Ask Windows to capture current system configuration, subject to System Protection.",
        ["boot-check"] => "Review the mapped Windows volume and existing requests. This does not schedule targeted SpotFix.",
        ["schedule", "enable"] => "Create or refresh WinSteady’s owned Windows monitoring task with the saved schedule.",
        ["schedule", "disable"] => "Remove WinSteady’s own scheduled monitoring tasks.",
        ["run"] => "Runs every routine that is turned on, right now, without waiting for the daily time or each routine\u2019s frequency.",
        ["cleanup", "UserTemp"] => "Measure the files in your temporary folder.",
        ["cleanup", "WindowsTemp"] => "Measure the Windows temporary files that can be removed.",
        ["cleanup", "Logs"] => "Measure the expired WinSteady logs.",
        ["reconcile"] => "Review the protected journal and record the uncertain result after verifying the operation has stopped.",
        ["restart"] => "Check full boot time, signed-in sessions and Windows power requests.",
        ["restart", "now"] => "Restart this PC after a 10 second countdown. You can cancel during it.",
        ["trim", _] => "Review the Windows delete notification policy and applicability to this system.",
        ["faststartup", _] => "Turn Full shutdown on or off. Full shutdown turns Windows Fast Startup off.",
        ["hibernate", "full"] => "Review full hibernation support and the system’s current mode.",
        ["hibernate", _] => "Apply the saved timeout to the active power plan.",
        ["rollback", _] => "Restore a previous value only when WinSteady can verify its owned change.",
        _ => ""
    };

    internal static string ActionLabel(DashboardAction action) => action.Arguments switch
    {
        ["run"] => "Run maintenance now",
        ["repair", "RestorePoint"] => "Create a restore point now",
        ["trim", _] when action.Preview => "TRIM status",
        ["restart"] => "Restart requirements",
        ["restart", "now"] => "Restart this PC now",
        ["hibernate", "full"] when action.Preview => "Hibernation mode",
        ["hibernate", "ac"] => "Plugged-in timeout",
        ["hibernate", "dc"] => "Battery timeout",
        ["faststartup", "disable"] => "Turn on Full shutdown",
        ["faststartup", _] => "Turn off Full shutdown",
        ["rollback", "faststartup"] => "Undo Full shutdown change",
        ["rollback", "ac"] => "Undo plugged-in timeout change",
        ["rollback", "dc"] => "Undo battery timeout change",
        ["repair", "ScanHealth"] => "Scan Windows components",
        ["repair", "RestoreHealth"] => "Repair Windows components",
        ["repair", "Sfc"] => "Check system files",
        ["repair", "CheckDisk"] => "Scan system drive",
        ["repair", "Retrim"] => "Trim system SSD",
        ["repair", "DefenderScan"] => "Defender quick scan",
        ["repair", "DefenderFullScan"] => "Defender full scan",
        ["repair", "Defrag"] => "Optimize hard drive",
        ["repair", "ComponentCleanup"] => "Clean Windows components",
        ["schedule", "enable"] => "Apply monitoring schedule",
        ["schedule", "disable"] => "Disable monitoring",
        ["boot-check"] => action.Preview ? "Check if a boot-time scan can run" : "Schedule boot-time scan",
        ["cleanup", "UserTemp"] => "User temporary files",
        ["cleanup", "WindowsTemp"] => action.Preview ? "Windows temporary files" : "Clean Windows temp and expired logs",
        ["cleanup", "Logs"] => "Expired WinSteady logs",
        ["reconcile"] => "Review interrupted operations",
        _ => action.Label
    };

    internal static string? ActionHint(DashboardAction action) => action.Arguments switch
    {
        ["repair", "RestoreHealth"] => "Includes a system file check.",
        ["repair", "CheckDisk" or "Sfc"] => "Windows may repair files during the scan.",
        ["boot-check"] when !action.Preview => "Runs at the next Windows boot if it is safe to.",
        ["cleanup", _] when !action.Preview => "File removal is permanent.",
        ["reconcile"] => "Verify the operation has stopped first.",
        _ => null
    };

    internal static string? UnitLabel(string key) => key switch
    {
        "TempDays" or "LogDays" or "HistoryDays" => "days",
        "RetryLimit" => "times",
        _ when key.EndsWith("Minutes", StringComparison.Ordinal) => "min",
        _ when key.EndsWith("GiB", StringComparison.Ordinal) => "GB",
        _ when key.EndsWith("Percent", StringComparison.Ordinal) => "%",
        _ => null
    };

    // How long a running step has left. The typical time comes from earlier successful runs of the same step;
    // without any, the pace so far is used once enough has been done to trust it.
    internal static TimeSpan? TimeLeft(IEnumerable<Result> history, Job job, int? percent, TimeSpan elapsed)
    {
        var lasts = history.Where(r => r.Action.Job == job && r.Success && r.Ended is { } end && end > r.Started && end - r.Started >= TimeSpan.FromSeconds(30))
            .OrderByDescending(r => r.Started).Take(5).Select(r => (r.Ended!.Value - r.Started).TotalSeconds).Order().ToArray();
        double? left = null;
        if (lasts.Length != 0)
        {
            double typical = lasts[lasts.Length / 2];
            left = percent is { } p ? typical * (100 - p) / 100 : typical - elapsed.TotalSeconds;
        }
        else if (percent is >= 15 and < 100) left = elapsed.TotalSeconds * (100 - percent.Value) / percent.Value;
        return left is >= 20 ? TimeSpan.FromSeconds(left.Value) : null;
    }

    internal static string LeftText(TimeSpan left) => left.TotalMinutes < 1.5 ? "about 1 min left" : Loc.T("about {0:0} min left", Math.Round(left.TotalMinutes));

    internal static string Time(DateTimeOffset date) => date.LocalDateTime.ToString("g", CultureInfo.CurrentCulture);
}
