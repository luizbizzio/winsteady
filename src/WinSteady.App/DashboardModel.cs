using System.Globalization;
using WinSteady.Core;
#if !WINSTEADY_DESIGN_PREVIEW
using WinSteady.Windows;
#endif

namespace WinSteady.App;

public record Row(string Title, string Status, string Detail, string Source, string? Technical = null);
internal record DashboardAction(string Label, string[] Arguments, bool Preview = false, bool Administrator = false, string? Preference = null);

internal static class DashboardModel
{
    internal static readonly Dictionary<string, string[]> Sections = new()
    {
        ["Overview"] = [],
        ["Maintenance"] = [],
        ["Windows integrity"] = ["Windows", "ScanHealth", "Sfc", "RestoreHealth", "CheckDisk", "Volume verification", "Volume flags", "Offline repair", "NTFS review", "BootCheck"],
        ["Storage"] = ["Disk", "SMART", "Storage events", "Storage event", "Mapping", "Free space", "TRIM", "Retrim", "Write cache", "Cache capabilities", "Buffer flushing", "Trend"],
        ["Hardware"] = ["Hardware", "Devices", "Drivers", "Battery", "Pagefile", "BugCheck", "Unexpected shutdown"],
        ["Windows Update"] = ["Updates", "Restart", "Servicing", "Timeline"],
        ["Power"] = ["Sleep", "Uptime", "Full boot", "Fast Startup", "Hibernation", "Power"],
        ["Recovery"] = ["WinRE", "Quick recovery", "Restore points", "RestorePoint", "System Protection", "VSS"],
        ["Security"] = ["Defender", "Antivirus", "Encryption"],
        ["Cleanup"] = ["Cleanup"],
        ["History"] = [],
        ["Settings"] = [],
        ["About"] = []
    };

    internal static DashboardAction[] Actions(string page, bool installed,
        (bool Settings, bool Offline, bool Restart, bool Cleanup, bool Automation) features)
    {
        var actions = new List<DashboardAction>();
        void Read(string label, params string[] arguments) => actions.Add(new(label, arguments, Preview: true));
        void Write(string label, params string[] arguments)
        {
            if (!features.Automation && arguments is ["repair", _]) return;
            if (!features.Settings && arguments is ["hibernate" or "rollback", _]) return;
            if (installed) actions.Add(new(label, arguments, Administrator: true));
        }
        void Preference(string label, string key)
        {
            if (installed) actions.Add(new(label, ["configure", key], Administrator: true, Preference: key));
        }
        switch (page)
        {
            case "Windows integrity":
                Write("Scan Windows component store", "repair", "ScanHealth");
                Write("Repair Windows component store and check system files", "repair", "RestoreHealth");
                Write("Check protected system files", "repair", "Sfc");
                Write("Scan system volume online", "repair", "CheckDisk");
                Write("Clean up the Windows component store", "repair", "ComponentCleanup");
                Read("Check if a boot-time scan can run", "boot-check");
                if (features.Offline) Write("Schedule conditional boot check", "boot-check");
                break;
            case "Storage":
                Write("Trim a supported system SSD", "repair", "Retrim");
                Write("Optimize a hard drive", "repair", "Defrag");
                Read("Inspect TRIM policy", "trim", "enable");
                if (features.Settings)
                {
                    Write("Enable TRIM notifications", "trim", "enable");
                    Write("Restore previous TRIM policy", "rollback", "trim");
                }
                break;
            case "Power":
                Read("Check restart eligibility", "restart");
                if (features.Restart) Write("Restart now", "restart", "now");
                Preference("Hibernate when plugged in", "HibernateMinutes");
                Preference("Hibernate on battery", "HibernateBatteryMinutes");
                Write("Apply AC hibernation timeout", "hibernate", "ac");
                Write("Apply battery hibernation timeout", "hibernate", "dc");
                Write("Reset plugged-in timeout", "rollback", "ac");
                Write("Reset battery timeout", "rollback", "dc");
                Read("Inspect hibernation mode", "hibernate", "full");
                if (features.Settings)
                {
                    Write("Enable full hibernation mode", "hibernate", "full");
                    Write("Turn off full hibernation", "rollback", "type");
                }
                if (features.Settings)
                {
                    Write("Turn on Full shutdown", "faststartup", "disable");
                    Write("Turn off Full shutdown", "faststartup", "enable");
                    Write("Undo Full shutdown change", "rollback", "faststartup");
                }
                if (features.Restart)
                {
                    Preference("Restart the PC", "RestartDays");
                    Preference("Restart window starts", "WindowStart");
                    Preference("Restart window ends", "WindowEnd");
                    Preference("Idle time before restart", "IdleMinutes");
                    Preference("Restart countdown", "CountdownMinutes");
                }
                break;
            case "Security":
                Write("Run a Microsoft Defender quick scan", "repair", "DefenderScan");
                Write("Run a Microsoft Defender full scan", "repair", "DefenderFullScan");
                break;
            case "Recovery":
                Write("Create a restore point", "repair", "RestorePoint");
                Preference("Restore points", "RestorePoints");
                break;
            case "Cleanup":
                Read("Estimate user temporary files", "cleanup", "UserTemp");
                Read("Estimate Windows temporary files", "cleanup", "WindowsTemp");
                Read("Estimate expired WinSteady logs", "cleanup", "Logs");
                if (features.Cleanup) Write("Clean Windows temporary files and old logs", "cleanup", "WindowsTemp");
                Preference("Minimum temporary file age", "TempDays");
                Preference("WinSteady log retention", "LogDays");
                break;
            case "History":
                Write("Review and reconcile an interrupted operation", "reconcile");
                Preference("History retention", "HistoryDays");
                break;
            case "Maintenance":
                Write("Apply or refresh scheduled monitoring", "schedule", "enable");
                Write("Disable scheduled monitoring", "schedule", "disable");
                if (features.Automation)
                {
                    Write("Run maintenance now", "run");
                    Preference("Notify when maintenance succeeds", "NotifySuccess");
                }
                Preference("Daily maintenance time", "Maintenance");
                Preference("Pause automatic maintenance", "PauseDays");
                Preference("Only on AC power", "OnlyOnAc");
                Preference("Automatic maintenance", "Automatic");
                Preference("Never run during this period", "BlockWindow");
                Preference("Blocked period starts", "BlockedStart");
                Preference("Blocked period ends", "BlockedEnd");
                Preference("Restore point frequency", "WeeklyDays");
                Preference("DISM /ScanHealth", "ScanHealthDays");
                Preference("SFC /scannow", "SfcDays");
                Preference("DISM /RestoreHealth", "RestoreHealthPolicy");
                Preference("CHKDSK /scan", "CheckDiskDays");
                Preference("SSD Trim", "RetrimDays");
                Preference("Defender quick scan", "DefenderScanDays");
                Preference("Defender full scan", "DefenderFullScanDays");
                Preference("Hard drive optimization", "DefragDays");
                Preference("Temporary file cleanup", "CleanupDays");
                Preference("Component store cleanup", "ComponentCleanupDays");
                Preference("Wait while the CPU is busy", "MaxCpuPercent");
                Preference("Repair retry limit", "RetryLimit");
                Preference("Low space warning", "WarningGiB");
                Preference("Critical space", "CriticalGiB");
                Preference("Low space warning (share of drive)", "WarningPercent");
                Preference("Critical space (share of drive)", "CriticalPercent");
                Preference("Use Windows Update for repairs", "AllowWindowsUpdateSource");
                break;
            case "Hardware":
                Write("Mark hardware errors as reviewed", "hardware", "reviewed");
                break;
            case "Settings":
                Write("Clear history", "history", "clear");
                break;
        }
        return actions.ToArray();
    }

    internal static string PreferenceValue(Settings settings, string key) => key == "CleanupDays" ?
        (settings.CleanupDays ?? settings.WeeklyDays).ToString(CultureInfo.InvariantCulture) : typeof(Settings).GetProperty(key)?.GetValue(settings) switch
    {
        TimeOnly time => time.ToString("HH:mm", CultureInfo.InvariantCulture),
        bool value => value ? "true" : "false",
        IFormattable value => value.ToString(null, CultureInfo.InvariantCulture),
        string value => value,
        _ => ""
    };

    internal static Row[] SettingsRows(Settings settings, (bool, bool, bool, bool, bool) features) =>
        Sections.Keys.SelectMany(page => Actions(page, true, features)).Where(a => a.Preference != null)
            .Select(a => new Row(a.Label, "Saved", PreferenceValue(settings, a.Preference!), "Current configuration")).ToArray();

#if !WINSTEADY_DESIGN_PREVIEW
    internal static Row[] Results(CommandResult command) => command.Data switch
    {
        IEnumerable<Result> results => results.Select(r => new Row(Presentation.JobLabel(r.Action.Job), r.Status.ToString(), r.Detail,
            r.NativeCode is { } code ? Loc.T("Windows exit code {0}", Presentation.ExitCode(code)) : r.Permission)).ToArray(),
        Result result => Results(new CommandResult(new[] { result }, command.Code)),
        CleanupSummary cleanup => [new(Presentation.CleanupLabel(cleanup.Category.ToString()), "Estimate", Loc.T("{0} estimated · {1:N0} eligible files · {2:N0} skipped", Presentation.FileSize(cleanup.Estimated), cleanup.Candidates, cleanup.Skipped), cleanup.Detail)],
        Settings settings => SettingsRows(settings, MaintenanceCommands.Features),
        string message => [new("WinSteady", command.Code == 0 ? "Result" : Loc.T("Exit {0}", command.Code), message, "Local operation")],
        _ => Assessment(command)
    };

    static Row[] Assessment(CommandResult command)
    {
        var data = System.Text.Json.JsonSerializer.SerializeToElement(command.Data);
        var technical = Wire.Json(command.Data);
        if (data.ValueKind != System.Text.Json.JsonValueKind.Object)
            return [new("Additional information", "", "Review the technical operation details.", "", technical)];

        string Display(string key, string missing = "Unverified") => data.TryGetProperty(key, out var value) && value.ValueKind != System.Text.Json.JsonValueKind.Null
            ? value.ToString() : missing;
        string? Reason(string key) => data.TryGetProperty(key, out var item) && item.TryGetProperty("Reason", out var reason) ? reason.GetString() : null;
        if (Reason("assessment") is { } offline)
            return [new("Boot-time disk check", "Eligibility", offline, "Windows volume and NTFS evidence", technical)];
        if (Reason("Policy") is { } restart)
            return [new("Scheduled restart", "Eligibility", restart,
                Loc.T("Interactive sessions: {0} · Locked: {1} · Disconnected: {2}", Display("Interactive"), Display("Locked"), Display("Disconnected")), technical)];
        if (data.TryGetProperty("Setting", out _))
            return [new("Observed Windows setting", "Readback", Loc.T("Current: {0} · Proposed: {1}", Loc.T(Display("Current")), Loc.T(Display("Desired", "No verified change"))), Display("Warning", ""), technical)];
        return [new("Additional information", "", "Review the technical operation details.", "", technical)];
    }
#endif
}
