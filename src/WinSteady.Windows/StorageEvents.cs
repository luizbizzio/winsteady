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
        List<DateTimeOffset>? crashes = null;
        Queries.Try(i, "Hardware", () => crashes = Crashes());
        Queries.Try(i, "Hardware", () => ReadHardware(i, reported, false, crashes));
        Queries.Try(i, "Firmware history", () => ReadHardware(i, reported, true, crashes));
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
    // Blue screens (WER 1001) and unexpected restarts (Kernel-Power 41) of the last 31 days.
    static List<DateTimeOffset> Crashes()
    {
        var times = new List<DateTimeOffset>();
        using var r = new EventLogReader(new EventLogQuery("System", PathType.LogName,
            "*[System[TimeCreated[timediff(@SystemTime) <= 2678400000] and ((Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and EventID=1001) or (Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41))]]"));
        for (int n = 0; n < 1024; n++)
        {
            using var e = r.ReadEvent();
            if (e == null) break;
            if (e.TimeCreated is { } t) times.Add(t.ToUniversalTime());
        }
        return times;
    }
    // A fatal record alone is common (Windows logs one at boot from power-management telemetry) and holds nothing.
    // It holds maintenance only when Windows also crashed or restarted unexpectedly within a day of it, or when the
    // crash history could not be read.
    internal static Health WithCrashes(Health health, DateTimeOffset? at, IReadOnlyList<DateTimeOffset>? crashes) =>
        health == Health.Critical && crashes != null && (at is not { } when || !crashes.Any(c => (c - when).Duration() <= TimeSpan.FromDays(1)))
            ? Health.Warning : health;
    static void ReadHardware(Inventory i, HashSet<string> reported, bool kernel, IReadOnlyList<DateTimeOffset>? crashes)
    {
        string filter = kernel ? "Provider[@Name='Microsoft-Windows-Kernel-WHEA'] and EventID=20" : "Provider[@Name='Microsoft-Windows-WHEA-Logger']";
        using var r = new EventLogReader(new EventLogQuery(kernel ? "Microsoft-Windows-Kernel-WHEA/Errors" : "System", PathType.LogName,
            $"*[System[{filter} and TimeCreated[timediff(@SystemTime) <= 2592000000]]]")
        { ReverseDirection = true });
        // Some boards log corrected PCIe errors by the hundred. The newest 64 are listed. Older ones are still read so a
        // fatal error among them shows too, but a flood of corrected errors alone must not leave hardware unverified,
        // because unverified hardware holds all maintenance.
        int listed = 0, serious = 0;
        for (int j = 0; j < 4096; j++)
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
            var health = WithCrashes(HardwareHealth(severity, e.Level), e.TimeCreated?.ToUniversalTime(), crashes);
            if (!Keep(health, ref listed, ref serious)) continue;
            var label = severity switch { 0 => "recoverable", 1 => "fatal", 2 => "corrected", 3 => "informational", _ => "unclassified" };
            string sections = Cper.Describe(raw);
            bool telemetry = Cper.PowerTelemetry(sections);
            i.Checks.Add(new("Hardware", "machine", health,
                kernel ? "Kernel-WHEA/Errors" : "WHEA-Logger", $"Event {e.Id} · record {e.RecordId} · {label} · {e.TimeCreated?.ToUniversalTime():u} · {sections}",
                e.TimeCreated?.ToUniversalTime() ?? i.Captured, "Last 30 days, up to 64 records",
                (telemetry ? "Intel power-management sections are present. " : "") +
                "Historical record. Back up important data and investigate before intensive maintenance. Component and cause unconfirmed."));
        }
        // Thousands of records are a flood of corrected errors. The newest were all checked for severe ones, and a fatal
        // error also stops Windows, which the BugCheck history shows. A warning, so it does not hold maintenance for good.
        i.Add("Hardware", "machine", Health.Warning, "WHEA-Logger", "Hardware event limit reached. Review the full log.");
    }
    // The newest 64 records, then only critical ones, at most 64 more.
    internal static bool Keep(Health health, ref int listed, ref int serious)
    {
        if (listed < 64) { listed++; return true; }
        if (health != Health.Critical || serious >= 64) return false;
        serious++;
        return true;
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
    static Volume? NtfsVolume(EventRecord e, IReadOnlyList<Volume> volumes)
    {
        var fields = System.Xml.Linq.XDocument.Parse(e.ToXml()).Descendants().Where(x => x.Name.LocalName == "Data").Select(x => x.Value).ToList();
        return Monitoring.MatchVolume(volumes, fields) ?? MatchDevice(volumes, fields, Device);
    }
    // NTFS names the volume by its device ("\Device\HarddiskVolume3"). Windows maps a volume GUID to that name.
    internal static Volume? MatchDevice(IReadOnlyList<Volume> volumes, IEnumerable<string> fields, Func<Volume, string?> device)
    {
        var names = fields.Where(f => f.StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var matches = volumes.Where(v => v.Ntfs && device(v) is { } name && names.Contains(name)).Take(2).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    static extern uint QueryDosDeviceW(string name, char[] target, uint size);
    static string? Device(Volume v)
    {
        var buffer = new char[1024];
        uint n = QueryDosDeviceW(v.Id[4..^1], buffer, (uint)buffer.Length);
        return n == 0 ? null : new string(buffer, 0, (int)n).Split('\0')[0];
    }
    static string DiskOf(EventRecord e, IReadOnlyList<Volume> volumes)
    {
        if (e.ProviderName?.Equals("disk", StringComparison.OrdinalIgnoreCase) != true) return "machine";
        var fields = System.Xml.Linq.XDocument.Parse(e.ToXml()).Descendants().Where(x => x.Name.LocalName == "Data").Select(x => x.Value);
        return DiskTarget(fields, volumes);
    }
    // The disk's identity when one of its volumes is known, else a name that matches no maintained disk.
    // "machine" (counts everywhere) when the event names no disk.
    internal static string DiskTarget(IEnumerable<string> fields, IReadOnlyList<Volume> volumes)
    {
        var numbers = fields.Select(f => System.Text.RegularExpressions.Regex.Match(f, @"\\Device\\Harddisk(\d{1,3})\\", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            .Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).Distinct().ToList();
        if (numbers.Count != 1) return "machine";
        var keys = volumes.Where(v => v.DiskNumber == numbers[0] && v.DiskKey != null).Select(v => v.DiskKey!).Distinct().ToList();
        return keys.Count == 1 ? keys[0] : $"disk {numbers[0]}";
    }
    public static void Recent(Inventory i)
    {
        // Only the storage providers: other drivers reuse these IDs (a GPU driver can log hundreds of 153s), and
        // reaching the record limit would leave storage unverified and every disk job deferred.
        const string query = "*[System[TimeCreated[timediff(@SystemTime) <= 604800000] and (EventID=7 or EventID=51 or EventID=55 or EventID=98 or EventID=129 or EventID=153 or EventID=157) and " +
            "Provider[@Name='disk' or @Name='Ntfs' or @Name='Microsoft-Windows-Ntfs' or @Name='stornvme' or @Name='storahci' or @Name='iaStorA' or @Name='iaStorAC' or @Name='iaStorVD']]]";
        using var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, query) { ReverseDirection = true });
        int count = 0;
        var io = new Dictionary<string, int>();
        // Newest first. Windows logs "volume is healthy" (98) when it mounts a volume, after a repair at startup too.
        // An older NTFS error on that volume was dealt with, so it no longer holds maintenance for the rest of the week.
        var healthy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (count++ < 4096)
        {
            using var e = reader.ReadEvent();
            if (e == null) { i.StorageLogAvailable = true; break; }
            if (!Matches(e.ProviderName, e.Id)) continue;
            if (IsClear(e))
            {
                if (NtfsVolume(e, i.Volumes) is { } fine) healthy.Add(fine.Id);
                continue;
            }
            // Disk events name the disk ("\Device\Harddisk2\DR2"). The finding is about that disk, so a USB stick's
            // errors do not hold maintenance on the drive Windows runs from.
            string disk = DiskOf(e, i.Volumes);
            // An NTFS error holds work on its own volume. One about a volume that is not here (a USB stick taken out,
            // a shadow copy) holds nothing: the scheduled maintenance must not wait for a drive it does not maintain.
            var ntfs = e.Id is 55 or 98 ? NtfsVolume(e, i.Volumes) : null;
            if (ntfs != null && healthy.Contains(ntfs.Id)) continue;
            if (ntfs != null) i.OfflineVolumes.Add(ntfs.Id);
            if (e.Id is 55 or 98 && e.Level is 1 or 2 && e.TimeCreated is { } time)
            {
                var volume = ntfs;
                if (volume != null) i.Checks.Add(new("NTFS review", volume.Id, Health.Warning, "System",
                    $"Volume-matched NTFS error {e.Id}. Review existing checks before scheduling.", time.ToUniversalTime()));
            }
            if (e.Id is 51 or 129 or 153 or 157) io[disk] = io.GetValueOrDefault(disk) + 1;
            // 157 is a disk that disappeared, most often a USB drive pulled out without ejecting. It is a warning on its
            // own, and with other I/O errors it adds up to a critical one.
            bool serious = e.Id is 7 or 51 || io.GetValueOrDefault(disk) >= 3;
            // A logged I/O error is a warning, never a hold: a driver hiccup, power saving or a cable can log one without
            // the disk failing. A failing disk shows in its own health and counters, which do hold maintenance.
            i.Add("Storage events", disk, Health.Warning, "System",
                $"{e.TimeCreated:u} · {e.ProviderName} · {e.Id} · record {e.RecordId}",
                serious ? "Back up immediately and investigate I/O failures." : "Review device and file system history.");
        }
        // A flood (a loose USB drive can log thousands in a week) leaves the oldest unread. Those are warnings at most, and a
        // volume that still needs repair stays marked dirty, so the newest 4096 are enough to go on.
        if (!i.StorageLogAvailable)
        {
            i.Add("Storage events", "machine", Health.Unknown, "System", "Evidence limit reached");
            i.StorageLogAvailable = true;
        }
    }
}
