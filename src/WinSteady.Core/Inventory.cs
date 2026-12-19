namespace WinSteady.Core;

public record Volume(string Id, string Letter, string FileSystem, bool Fixed, bool System, bool Protected,
    bool Mapped, bool Ssd, bool SupportsTrim, Health Health, ulong Total, ulong Free, bool Hdd = false, bool ScanNeeded = false,
    string? DiskKey = null, int? DiskNumber = null)
{
    public bool Eligible => Fixed && !Protected && Id.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase)
        && Id.EndsWith(@"}\", StringComparison.Ordinal) && Id.Length == 49 && Guid.TryParseExact(Id.Substring(11, 36), "D", out _);
    public bool Ntfs => Eligible && FileSystem.Equals("NTFS", StringComparison.OrdinalIgnoreCase);
    // Only a drive Windows reports as a hard disk is defragmented. An unknown type never is.
    public bool CanDefrag => Eligible && Mapped && Hdd && Health == Health.Healthy;
    public bool CanTrim => Eligible && Mapped && Ssd && SupportsTrim && Health == Health.Healthy;
}
public sealed class Inventory
{
    public DateTimeOffset Captured { get; init; } = DateTimeOffset.UtcNow;
    public List<Evidence> Checks { get; init; } = [];
    public List<UpdateAttempt> UpdateAttempts { get; } = [];
    public List<Volume> Volumes { get; init; } = [];
    public bool? Ac { get; set; }
    public bool? Servicing { get; set; }
    public bool? Reboot { get; set; }
    public bool? LowLoad { get; set; }
    public bool StorageLogAvailable { get; set; }
    public bool ExternalWork { get; set; }
    // Offline repair evidence no volume can be named for (or WinSteady's own pending offline work). It holds everything.
    public bool HasOfflineEvidence { get; set; }
    // Volumes with their own offline repair evidence (dirty flag, scheduled check, NTFS error). Each holds work on that
    // volume, and the volume Windows runs from holds everything.
    public HashSet<string> OfflineVolumes { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool OfflineFor(Volume? v) => HasOfflineEvidence || v != null && OfflineVolumes.Contains(v.Id) ||
        Volumes.SingleOrDefault(x => x.System) is { } system && OfflineVolumes.Contains(system.Id);
    public Volume? Find(string target) => target == "machine" ? Volumes.SingleOrDefault(x => x.System)
        : Volumes.SingleOrDefault(x => x.Id.Equals(target, StringComparison.OrdinalIgnoreCase));
    public static Health Space(Volume v, Settings c)
    {
        if (v.Protected || !v.Fixed) return Health.NotApplicable;
        if (v.Total == 0 || v.Free > v.Total) return Health.Unknown;
        double percent = 100d * v.Free / v.Total, gib = v.Free / 1073741824d;
        return gib < c.CriticalGiB || percent < c.CriticalPercent ? Health.Critical :
            gib < c.WarningGiB || percent < c.WarningPercent ? Health.Warning : Health.Healthy;
    }
    public Safety For(Request r, Settings cfg, DateTimeOffset now)
    {
        var v = Find(r.Target);
        bool diskRisk = Volumes.Any(x => x.Fixed && !x.Protected && x.Health == Health.Critical && Concerns(x.DiskKey, v)) ||
            Checks.Any(e => e.Health == Health.Critical && e.Module is "Disk" or "SMART" or "Storage events" or "Trend" && Concerns(e.Target, v));
        // A file system that asks for a scan, on healthy disks, lets the online scan run: it is what clears the request.
        // Jobs on Windows as a whole (cleanup, Defender, the Windows repairs, restore points) do not act on the disk itself.
        // They run on a healthy Windows volume even when its disk cannot be matched one to one (Storage Spaces, an
        // unusual controller): any critical disk finding still holds them, as it then counts for every volume.
        bool whole = r.Target == "machine" && r.Job is Job.Cleanup or Job.DefenderScan or Job.DefenderFullScan or Job.ScanHealth or
            Job.Sfc or Job.RestoreHealth or Job.ComponentCleanup or Job.RestorePoint;
        bool valid = (v is { Eligible: true, Mapped: true, Health: Health.Healthy } ||
                whole && v is { Eligible: true, System: true, Health: Health.Healthy } ||
                r.Job == Job.CheckDisk && v is { Eligible: true, Mapped: true, Health: Health.Warning, ScanNeeded: true }) && StorageLogAvailable
            && now >= Captured && now - Captured <= TimeSpan.FromMinutes(5);
        // The warning level is an early alert (50 GiB by default, more than many small SSDs ever have free).
        // Only the critical level holds the jobs that need room.
        return new(valid, diskRisk, Ac, Servicing, Reboot, v != null && Space(v, cfg) is Health.Healthy or Health.Warning,
            OfflineFor(v), ExternalWork, LoadOk: LowLoad, // Only a severe hardware record holds work. A log that could not be read is shown as unknown but holds nothing,
            // or one bad read would stop the scheduled maintenance.
            HardwareRisk: Checks.Any(e => e.Module == "Hardware" && e.Health == Health.Critical));
    }
    // Whether a finding about a disk holds work on this volume: only the disk the volume is on and the disk Windows runs
    // from count. A full or failing USB stick, or another drive, is shown but holds nothing here. When the disks
    // cannot be told apart, every finding counts.
    bool Concerns(string? disk, Volume? v)
    {
        var system = Volumes.SingleOrDefault(x => x.System);
        if (v?.DiskKey == null || system?.DiskKey == null || disk is null or "machine" or "unidentified") return true;
        return disk == v.DiskKey || disk == system.DiskKey;
    }
    public void Add(string module, string target, Health health, string source, string detail, string? next = null,
        Dictionary<string, double>? metrics = null) =>
        Checks.Add(new(module, target, health, source, detail, Captured, Recommendation: next, Metrics: metrics));
    // How a change in a disk counter reads. Lost data is critical, and less spare or a new controller warning is a warning.
    // The rest only grow with normal use: many drives log routine error entries all the time, hard disks correct
    // read errors constantly, and an unsafe shutdown is already reported from the Windows event log.
    public static Health TrendHealth(string key) =>
        key.Contains("Uncorrected", StringComparison.Ordinal) || key == "MediaErrors" ? Health.Critical :
        key is "AvailableSpare" or "CriticalWarning" ? Health.Warning : Health.NotApplicable;
    public void Compare(History history)
    {
        // Missing telemetry cannot resolve the last critical reading.
        foreach (var risk in history.CriticalHolds(Captured))
        {
            bool Verified(Evidence x) => x.Module == risk.Module && x.Source == risk.Source && x.Target == risk.Target &&
                x.Observed > risk.Observed && x.Observed <= Captured && History.Clears(x, risk);
            if (!Checks.Any(Verified) &&
                !Checks.Any(x => x.Module == risk.Module && x.Source == risk.Source && x.Target == risk.Target && x.Health == Health.Critical))
                Add("Trend", risk.Target, Health.Critical, "Device history", $"Unresolved critical {risk.Module} reading at {risk.Observed:u}",
                    "Back up now. Recheck the device with the same provider before maintenance.");
        }
        foreach (var e in Checks.Where(x => x.Module == "SMART" && x.Metrics != null).ToArray())
        {
            var same = history.Trends.Where(x => x.Module == e.Module && x.Target == e.Target && x.Source == e.Source && x.Observed < Captured && x.Metrics != null).ToList();
            var prev = same.LastOrDefault();
            if (prev == null) continue;
            foreach (var pair in e.Metrics!)
            {
                // Lost data stays critical for 30 days after the count grew, measured from the oldest reading in that time,
                // so the hold does not end at the next check. Other counters compare with the previous reading.
                var since = TrendHealth(pair.Key) == Health.Critical
                    ? same.FirstOrDefault(x => x.Observed >= Captured.AddDays(-30) && x.Metrics!.ContainsKey(pair.Key)) : prev;
                if (pair.Key != "PowerOnHours" && since != null && since.Metrics!.TryGetValue(pair.Key, out var old) && (pair.Key == "AvailableSpare" ? pair.Value < old : pair.Value > old))
                    Add("Trend", e.Target, TrendHealth(pair.Key),
                        "Device history", $"{pair.Key}: {old} → {pair.Value}", "Check recent storage telemetry and back up important data.");
            }
        }
    }
}
