using System.Diagnostics.Eventing.Reader;
using WinSteady.Core;
namespace WinSteady.Windows;

public static class StorageEvents
{
    // Read just the CPER signature, header length, section count and severity.
    // No raw hardware data goes to history or diagnostics.
    internal static int? Severity(string? raw)
    {
        if (raw == null || raw.Length < 256 || raw.Length % 2 != 0 || !raw.StartsWith("43504552", StringComparison.OrdinalIgnoreCase)) return null;
        Span<byte> header = stackalloc byte[24];
        if (Convert.FromHexString(raw.AsSpan(0, 48), header, out _, out _) != System.Buffers.OperationStatus.Done) return null;
        uint length = BitConverter.ToUInt32(header[20..]);
        int sections = BitConverter.ToUInt16(header[10..]);
        int severity = BitConverter.ToInt32(header[12..]);
        if (BitConverter.ToUInt32(header[6..]) != uint.MaxValue || length != raw.Length / 2 || sections == 0 ||
            length < 128 + 72 * sections || severity is < 0 or > 3) return null;
        return severity;
    }
    internal static void Hardware(Inventory i)
    {
        HashSet<string> reported = [];
        Queries.Try(i, "Hardware", () => ReadHardware(i, reported, false));
        Queries.Try(i, "Firmware history", () => ReadHardware(i, reported, true));
        var reviewed = Reviewed();
        for (int n = 0; n < i.Checks.Count; n++) i.Checks[n] = HardwareReview.Apply(i.Checks[n], reviewed);
    }

    // Written only by an administrator; every account may read it, so each window shows the same verdict.
    public static IReadOnlySet<string> Reviewed()
    {
        try
        {
            if (!Install.Installed || !File.Exists(Path.Combine(Install.Public, HardwareReview.File))) return new HashSet<string>();
            Install.Trusted(Install.Public); Install.Trusted(Path.Combine(Install.Public, HardwareReview.File));
            return new SecureStore(Install.Public).Read<List<string>>(HardwareReview.File).ToHashSet();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        { return new HashSet<string>(); }
    }

    // Administrator: marks the critical hardware records shown now as reviewed and updates the published report.
    internal static int MarkReviewed()
    {
        var now = new Inventory();
        Hardware(now);
        var published = Install.Last();
        // Records older than the 30-day window no longer count, so their marks are dropped.
        var keys = Reviewed().Where(k => long.TryParse(k[(k.LastIndexOf('|') + 1)..], out long ticks) &&
            ticks > DateTimeOffset.UtcNow.AddDays(-60).UtcTicks).ToHashSet();
        int before = keys.Count;
        foreach (var e in now.Checks.Concat(published?.Checks ?? []).Where(HardwareReview.Reviewable)) keys.Add(HardwareReview.Key(e));
        var store = new SecureStore(Install.Public);
        store.Put(HardwareReview.File, keys.Order().ToList());
        if (published != null) store.Put("summary.json", published with { Checks = HardwareReview.Apply(published.Checks, keys) });
        return keys.Count - before;
    }
    static void ReadHardware(Inventory i, HashSet<string> reported, bool kernel)
    {
        string filter = kernel ? "Provider[@Name='Microsoft-Windows-Kernel-WHEA'] and EventID=20" : "Provider[@Name='Microsoft-Windows-WHEA-Logger']";
        using var r = new EventLogReader(new EventLogQuery(kernel ? "Microsoft-Windows-Kernel-WHEA/Errors" : "System", PathType.LogName,
            $"*[System[{filter} and TimeCreated[timediff(@SystemTime) <= 2592000000]]]")
        { ReverseDirection = true });
        for (int j = 0; j < 64; j++)
        {
            using var e = r.ReadEvent();
            if (e == null) return;
            var raw = System.Xml.Linq.XDocument.Parse(e.ToXml()).Descendants().FirstOrDefault(n => n.Attribute("Name")?.Value == "RawData")?.Value;
            var severity = Severity(raw);
            if (raw != null && severity != null)
            {
                var fingerprint = Queries.Hash(raw);
                if (kernel && reported.Contains(fingerprint)) continue;
                if (!kernel) reported.Add(fingerprint);
            }
            var label = severity switch { 0 => "recoverable", 1 => "fatal", 2 => "corrected", 3 => "informational", _ => "unclassified" };
            string sections = Cper.Describe(raw);
            bool telemetry = Cper.PowerTelemetry(sections);
            i.Checks.Add(new("Hardware", "machine", HardwareHealth(severity, e.Level),
                kernel ? "Kernel-WHEA/Errors" : "WHEA-Logger", $"Event {e.Id} · record {e.RecordId} · {label} · {e.TimeCreated?.ToUniversalTime():u} · {sections}",
                e.TimeCreated?.ToUniversalTime() ?? i.Captured, "Last 30 days, up to 64 records",
                (telemetry ? "Intel power-management sections are present. " : "") +
                "Historical record. Back up important data and investigate before intensive maintenance. Component and cause unconfirmed."));
        }
        i.Add("Hardware", "machine", Health.Unknown, "WHEA-Logger", "Hardware event limit reached. Review the full log.");
    }
    internal static Health HardwareHealth(int? severity, byte? level) =>
        severity == 1 || severity == null && level is 1 or 2 ? Health.Critical :
        severity == 3 ? Health.NotApplicable : Health.Warning;

    public static bool InformationalNtfs(string? provider, int id, byte? level, byte? version, string? state) =>
        id == 98 && Matches(provider, id) && level == 4 && version == 0 && state == "0";
    internal static bool IsClear(EventRecord e) =>
        e.Id == 98 && InformationalNtfs(e.ProviderName, e.Id, e.Level, e.Version,
            System.Xml.Linq.XDocument.Parse(e.ToXml()).Descendants().FirstOrDefault(n => n.Attribute("Name")?.Value == "CorruptionActionState")?.Value);
    public static bool Matches(string? p, int id) => (p?.ToLowerInvariant(), id) switch
    {
        ("disk", 7 or 51 or 153 or 157) => true,
        ("ntfs" or "microsoft-windows-ntfs", 55 or 98) => true,
        ("stornvme" or "storahci" or "iastora" or "iastorac" or "iastorvd", 129) => true,
        _ => false
    };
    public static void Recent(Inventory i)
    {
        const string query = "*[System[TimeCreated[timediff(@SystemTime) <= 604800000] and (EventID=7 or EventID=51 or EventID=55 or EventID=98 or EventID=129 or EventID=153 or EventID=157)]]";
        using var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, query) { ReverseDirection = true });
        int count = 0, io = 0;
        while (count++ < 512)
        {
            using var e = reader.ReadEvent();
            if (e == null) { i.StorageLogAvailable = true; break; }
            if (!Matches(e.ProviderName, e.Id) || IsClear(e)) continue;
            if (e.Id is 55 or 98) i.HasOfflineEvidence = true;
            if (e.Id is 55 or 98 && e.Level is 1 or 2 && e.TimeCreated is { } time)
            {
                var fields = System.Xml.Linq.XDocument.Parse(e.ToXml()).Descendants().Where(x => x.Name.LocalName == "Data").Select(x => x.Value);
                var volume = Monitoring.MatchVolume(i.Volumes, fields);
                if (volume != null) i.Checks.Add(new("NTFS review", volume.Id, Health.Warning, "System",
                    $"Volume-matched NTFS error {e.Id}. Review existing checks before scheduling.", time.ToUniversalTime()));
            }
            if (e.Id is 51 or 129 or 153 or 157) io++;
            bool serious = e.Id is 7 or 51 or 157 || io >= 3;
            i.Add("Storage events", "machine", serious ? Health.Critical : Health.Warning, "System",
                $"{e.TimeCreated:u} · {e.ProviderName} · {e.Id} · record {e.RecordId}",
                serious ? "Back up immediately and investigate I/O failures." : "Review device and file system history.");
        }
        if (!i.StorageLogAvailable) i.Add("Storage events", "machine", Health.Unknown, "System", "Evidence limit reached");
    }
}
