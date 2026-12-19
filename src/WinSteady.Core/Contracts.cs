using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinSteady.Core;

public enum Health { Healthy, Warning, Critical, Unknown, Unsupported, NotApplicable }
public enum Outcome { NotDue, Deferred, Running, Completed, Repaired, Failed, PendingRestart, Skipped, Interrupted, Inconclusive, Cancelled }
public enum Job
{
    ScanHealth, RestoreHealth, Sfc, CheckDisk, SpotFix, Fix, Surface, BadClusters,
    Retrim, Cleanup, RestorePoint, Restart, TrimEnable, Hibernate, QuickRecovery, Rollback, BootCheck, Defrag, ComponentCleanup, DefenderScan, DefenderFullScan
}
public enum Permit { Allow, Defer, Block, Approval, Manual }
public record Evidence(string Module, string Target, Health Health, string Source, string Detail,
    DateTimeOffset Observed, string Coverage = "Available fields", string? Recommendation = null,
    Dictionary<string, double>? Metrics = null)
{
    public bool Stale(DateTimeOffset now, TimeSpan age) => Observed > now || now - Observed > age;
    // Most readings are taken at every check. Recovery and battery readings are slow, so they are taken on their own
    // schedule (every 14 days by default, battery monthly) and carried over in between: those are only old after 91 days.
    public static bool Slow(string module) => module is "WinRE" or "Restore points" or "System Protection" or "VSS" or "Quick recovery" or "Encryption" or "Battery";
    // A Windows event is dated when it happened. It is a past fact, so it never goes out of date.
    public static bool Past(string module) => module is "Updates" or "Unexpected shutdown" or "BugCheck" or "Storage event" or "Volume verification" or "Driver" or "Boot" or "Timeline";
    public bool Expired(DateTimeOffset now) => Past(Module) ? Observed > now : Stale(now, Slow(Module) ? TimeSpan.FromDays(91) : TimeSpan.FromHours(32));
}
public record Request(Job Job, string Target = "machine", bool Manual = false, bool Approved = false);
public record Decision(Permit Permit, string Reason);
public record Result(Request Action, Outcome Status, Health Health, string Detail,
    int? NativeCode = null, bool Reboot = false, string? Diagnostic = null)
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public DateTimeOffset Started { get; init; }
    public DateTimeOffset? Ended { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool UnrepairedFiles { get; init; }
    public string? BootCheckLetter { get; init; }
    public string Permission => "Administrator or installed SYSTEM worker";
    public bool Success => (Status is Outcome.Completed or Outcome.Repaired) &&
        (Action.Job != Job.Sfc || Health == Health.Healthy);
}

public static class OperationExit
{
    public static int Code(IEnumerable<Result> results)
    {
        var items = results.ToArray();
        if (items.Any(x => x.Status is Outcome.Interrupted or Outcome.Running)) return 10;
        if (items.Any(x => x.Status == Outcome.Failed)) return 7;
        if (items.Any(x => x.Reboot || x.Status == Outcome.PendingRestart)) return 8;
        if (items.Any(x => x.Status == Outcome.Inconclusive || x.Action.Job == Job.Sfc && x.Status == Outcome.Completed && !x.Success)) return 12;
        if (items.Any(x => x.Status == Outcome.Cancelled)) return 13;
        if (items.Any(x => x.Status == Outcome.Deferred)) return 5;
        return items.Any(x => x.Health == Health.Unsupported) ? 4 : 0;
    }
}
public record Settings
{
    [JsonRequired] public int Version { get; init; } = 1;
    public TimeOnly Maintenance { get; init; } = new(6, 0);
    public int WeeklyDays { get; init; } = 14;
    public string RestoreHealthPolicy { get; init; } = RestoreSchedule.Smart;
    public int ScanHealthDays { get; init; } = 3;
    public int SfcDays { get; init; } = 3;
    public int CheckDiskDays { get; init; } = 14;
    public int RetrimDays { get; init; } = 3;
    // Only hard drives are defragmented. Windows already does it weekly, so this is a monthly extra.
    public int DefragDays { get; init; } = 30;
    public int ComponentCleanupDays { get; init; } = 30;
    // Defender already runs its own quick scans, so this starts off. Turning it on uses every 7 days.
    public int DefenderScanDays { get; init; }
    // Off too. Turning it on uses every 30 days.
    public int DefenderFullScanDays { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? CleanupDays { get; init; } = 7;
    public int TempDays { get; init; } = 7;
    public int ErrorDays { get; init; } = 30;
    public int LogDays { get; init; } = 60;
    public int HistoryDays { get; init; } = 365;
    public int WarningGiB { get; init; } = 50;
    // Below the critical level, the jobs that need room (RestoreHealth, restore points, defragmentation) wait.
    public int CriticalGiB { get; init; } = 10;
    public int WarningPercent { get; init; } = 10;
    public int CriticalPercent { get; init; } = 1;
    public int RetryLimit { get; init; } = 3;
    public int RestartDays { get; init; }
    public TimeOnly? WindowStart { get; init; } = new(3, 0);
    public TimeOnly? WindowEnd { get; init; } = new(12, 0);
    public int IdleMinutes { get; init; } = 120;
    public int CountdownMinutes { get; init; } = 15;
    // 0 is off: maintenance runs however busy the CPU is. Otherwise it waits while the whole CPU is busier than this.
    public int MaxCpuPercent { get; init; }
    public int HibernateMinutes { get; init; } = 180;
    public int HibernateBatteryMinutes { get; init; } = 120;
    // Conditions for the automatic run. A manual Run ignores all of them.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? PausedUntil { get; init; }
    public bool OnlyOnAc { get; init; } = true;
    public bool Automatic { get; init; } = true;
    public bool BlockWindow { get; init; }
    public TimeOnly BlockedStart { get; init; } = new(18, 0);
    public TimeOnly BlockedEnd { get; init; } = new(23, 0);
    // Days of pause left, rounded up. Zero when not paused.
    [JsonIgnore] public int PauseDays => PausedUntil is { } until && until > DateTimeOffset.UtcNow ? (int)Math.Ceiling((until - DateTimeOffset.UtcNow).TotalDays) : 0;
    public bool RestorePoints { get; init; } = true;
    public bool NotifySuccess { get; init; }
    public bool AllowWindowsUpdateSource { get; init; } = true;
    // Settings saved by earlier builds still carry these. They are read, ignored and never written again.
    public bool ShaderCache { init { } }
    public bool RecycleBin { init { } }
    public int RecycleDays { init { } }
    public bool UseSmartctl { init { } }
    public string? SmartctlSha256 { init { } }
    public void Validate()
    {
        if (Version != 1 || !RestoreSchedule.Valid(RestoreHealthPolicy) || WeeklyDays is < 1 or > 90 || ScanHealthDays is < 0 or > 90 || SfcDays is < 0 or > 90 ||
            CheckDiskDays is < 0 or > 90 || RetrimDays is < 0 or > 90 || DefenderScanDays is < 0 or > 90 || DefenderFullScanDays is < 0 or > 90 || DefragDays is < 0 or > 90 || ComponentCleanupDays is < 0 or > 90 || CleanupDays is < 0 or > 90 || TempDays is < 7 or > 3650 ||
            ErrorDays is < 30 or > 3650 || LogDays is < 7 or > 3650 || HistoryDays is < 30 or > 3650 ||
            CriticalGiB <= 0 || WarningGiB <= CriticalGiB || WarningGiB > 10000 ||
            CriticalPercent <= 0 || WarningPercent <= CriticalPercent || WarningPercent > 95 ||
            RetryLimit is < 0 or > 3 || RestartDays is not (0 or 3 or 5 or 7 or 10 or 14 or 21 or 30 or 45 or 60 or 90) ||
            BlockWindow && BlockedStart == BlockedEnd ||
            RestartDays > 0 && (WindowStart == null || WindowEnd == null || WindowStart == WindowEnd) ||
            IdleMinutes is < 1 or > 1440 || CountdownMinutes is < 1 or > 60 || MaxCpuPercent is < 0 or > 100 ||
            HibernateMinutes is < 1 or > 1440 || HibernateBatteryMinutes is < 1 or > 1440)
            throw new InvalidDataException("Invalid WinSteady configuration or unsupported version.");
    }
}
public static class Wire
{
    public static readonly JsonSerializerOptions Options = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        MaxDepth = 32,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };
    public static T Read<T>(string text) where T : class =>
        JsonSerializer.Deserialize<T>(text, Options) ?? throw new InvalidDataException("Missing object.");
    public static string Json<T>(T value) => JsonSerializer.Serialize(value, Options);
}
public record Safety(bool StorageKnown, bool CriticalDisk, bool? OnAc, bool? Servicing, bool? Reboot,
    bool? SpaceOk, bool OfflineRepair, bool OperationActive, bool Managed = false, bool? LoadOk = true, bool HardwareRisk = false);
public interface IPreflight { Safety Inspect(Request action); }
public interface IExecutor { Result Execute(Request action, Settings config); }
public static class Policy
{
    public static Decision Decide(Request r, Safety s, Settings? cfg = null)
    {
        if (!Enum.IsDefined(r.Job) || string.IsNullOrWhiteSpace(r.Target)) return new(Permit.Block, "Invalid request");
        if (s.CriticalDisk) return new(Permit.Block, "Back up immediately. Critical storage evidence.");
        if (s.HardwareRisk) return new(Permit.Defer, "Recent severe or unverified hardware evidence. Back up and review WHEA before maintenance.");
        // Windows Update installing (often for a long time right after the PC starts) holds Windows and disk repairs and
        // restore points. TRIM, defragmentation, cleanup of old files and Defender scans do not touch servicing.
        bool independent = r.Job is Job.Retrim or Job.Defrag or Job.Cleanup or Job.DefenderScan or Job.DefenderFullScan;
        if (s.OperationActive || s.Servicing != false && !independent) return new(Permit.Defer, "Active or uncertain servicing or maintenance");
        if (s.Managed) return new(Permit.Manual, "Check organization policy");
        // Only these need room: RestoreHealth downloads and stages repair files, a restore point needs shadow storage and
        // defragmentation needs free space to move files into. The rest write little more than a log, and cleanup frees space.
        bool needsSpace = r.Job is Job.RestoreHealth or Job.RestorePoint or Job.Defrag;
        if (!s.StorageKnown || s.SpaceOk != true && needsSpace || s.OfflineRepair && r.Job is not (Job.SpotFix or Job.Fix or Job.Restart or Job.BootCheck))
            return new(Permit.Defer, "Storage mapping, space or offline repair prerequisite");
        bool batteryDiagnostic = s.OnAc == false && cfg?.OnlyOnAc == false && r.Job is Job.ScanHealth or Job.DefenderScan;
        if ((s.OnAc != true && !batteryDiagnostic) || s.LoadOk != true) return new(Permit.Defer, "Power or load prerequisite");
        // An update waiting for a restart only matters to jobs that use Windows servicing or repair files. Many PCs wait
        // weeks for that restart, and TRIM, defragmentation, cleanup and Defender scans do not touch servicing.
        bool anyRestart = r.Job is Job.Retrim or Job.Defrag or Job.Cleanup or Job.DefenderScan or Job.DefenderFullScan;
        if (s.Reboot != false && r.Job != Job.Restart && !anyRestart) return new(Permit.Defer, "Restart required or status unknown");
        if (r.Job is Job.SpotFix or Job.BootCheck or Job.Fix or Job.Surface or Job.BadClusters or Job.TrimEnable or Job.Hibernate or Job.QuickRecovery or Job.Rollback)
        {
            if (!r.Manual) return new(Permit.Manual, "Manual operation only");
            if (!r.Approved) return new(Permit.Approval, "Explicit approval required");
        }
        if (r.Job == Job.Restart) return new(Permit.Manual, "Separate session-aware evaluation required");
        return new(Permit.Allow, "Preflight passed");
    }
}
