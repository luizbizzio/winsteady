namespace WinSteady.Core;

public record Volume(string Id, string Letter, string FileSystem, bool Fixed, bool System, bool Protected,
    bool Mapped, bool Ssd, bool SupportsTrim, Health Health, ulong Total, ulong Free, bool Hdd = false)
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
    public bool HasOfflineEvidence { get; set; }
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
        bool diskRisk = Volumes.Any(x => x.Fixed && !x.Protected && x.Health == Health.Critical) ||
            Checks.Any(e => e.Health == Health.Critical && e.Module is "Disk" or "SMART" or "Storage events" or "Trend");
        bool valid = v is { Eligible: true, Mapped: true, Health: Health.Healthy } && StorageLogAvailable
            && now >= Captured && now - Captured <= TimeSpan.FromMinutes(5);
        return new(valid, diskRisk, Ac, Servicing, Reboot, v != null && Space(v, cfg) == Health.Healthy,
            HasOfflineEvidence, ExternalWork, LoadOk: LowLoad, HardwareRisk: Checks.Any(e => e.Module == "Hardware" && e.Health is Health.Critical or Health.Unknown));
    }
    public void Add(string module, string target, Health health, string source, string detail, string? next = null,
        Dictionary<string, double>? metrics = null) =>
        Checks.Add(new(module, target, health, source, detail, Captured, Recommendation: next, Metrics: metrics));
    public void Compare(History history)
    {
        // Missing telemetry cannot resolve the last critical reading.
        foreach (var risk in history.CriticalHolds(Captured))
        {
            bool Verified(Evidence x) => x.Module == risk.Module && x.Source == risk.Source && x.Target == risk.Target &&
                x.Observed > risk.Observed && x.Observed <= Captured && x.Health == Health.Healthy;
            if (!Checks.Any(Verified) &&
                !Checks.Any(x => x.Module == risk.Module && x.Source == risk.Source && x.Target == risk.Target && x.Health == Health.Critical))
                Add("Trend", risk.Target, Health.Critical, "Device history", $"Unresolved critical {risk.Module} reading at {risk.Observed:u}",
                    "Back up now. Recheck the device with the same provider before maintenance.");
        }
        foreach (var e in Checks.Where(x => x.Module == "SMART" && x.Metrics != null).ToArray())
        {
            var prev = history.Trends.LastOrDefault(x => x.Module == e.Module && x.Target == e.Target && x.Source == e.Source && x.Observed < Captured);
            if (prev?.Metrics == null) continue;
            foreach (var pair in e.Metrics!)
                if (pair.Key != "PowerOnHours" && prev.Metrics.TryGetValue(pair.Key, out var old) && (pair.Key == "AvailableSpare" ? pair.Value < old : pair.Value > old))
                    Add("Trend", e.Target, pair.Key.Contains("Uncorrected") || pair.Key == "MediaErrors" ? Health.Critical :
                        pair.Key is "Temperature" or "PercentageUsed" or "Wear" or "TemperatureMax" ? Health.NotApplicable : Health.Warning,
                        "Device history", $"{pair.Key}: {old} → {pair.Value}", "Check recent storage telemetry and back up important data.");
        }
    }
}
