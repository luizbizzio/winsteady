using System.Diagnostics;
using System.Runtime.InteropServices;
using WinSteady.Core;
using static WinSteady.Windows.Queries;
namespace WinSteady.Windows;

public sealed class Probe(Settings config) : IPreflight
{
    public Safety Inspect(Request r)
    {
        ServicingActivity.WaitUntilQuiet(TimeSpan.FromMinutes(5));
        return Capture(patient: true).For(r, config, DateTimeOffset.UtcNow);
    }
    public Inventory Capture(bool storageOnly = false, CancellationToken cancel = default, Action<int, string>? report = null, bool patient = false)
    {
        var i = new Inventory();
        if (storageOnly) { Try(i, "Disk", () => Disks(i)); return i; }
        cancel.ThrowIfCancellationRequested();
        report?.Invoke(4, "Reading system and power state");
        Try(i, "Windows", () =>
        {
            var os = Rows("SELECT Caption,BuildNumber,OSArchitecture,OperatingSystemSKU FROM Win32_OperatingSystem").Single();
            i.Add("Windows", "machine", Health.NotApplicable, "CIM", $"{os["Caption"]} · build {os["BuildNumber"]} · {RuntimeInformation.OSArchitecture} · SKU {os["OperatingSystemSKU"]}");
        });
        Try(i, "Power", () =>
        {
            if (Power.GetSystemPowerStatus(out var s) != 0) i.Ac = s.Line switch { 0 => false, 1 => true, _ => null };
            i.Add("Power", "machine", i.Ac switch { true => Health.Healthy, false => Health.Warning, _ => Health.Unknown },
                "GetSystemPowerStatus", i.Ac switch { true => "AC connected", false => "Battery power", _ => "Power unknown" });
        });
        Try(i, "Load", () =>
        {
            double? Read()
            {
                var data = Rows("SELECT LoadPercentage FROM Win32_Processor");
                var values = data.Select(x => int.TryParse(x["LoadPercentage"], out var n) ? n : (int?)null).ToArray();
                return values.Length > 0 && values.All(x => x.HasValue) ? values.Max(x => (double)x!.Value) : null;
            }
            // Off: the CPU is not measured and never holds maintenance back.
            if (config.MaxCpuPercent == 0) { i.LowLoad = true; return; }
            var samples = new List<double?> { Read() };
            // One busy instant should not postpone a repair: before an action, judge a minute of activity.
            if (patient && samples[0] > config.MaxCpuPercent)
                for (int n = 0; n < 11; n++)
                {
                    if (cancel.WaitHandle.WaitOne(TimeSpan.FromSeconds(5))) break;
                    samples.Add(Read());
                }
            i.LowLoad = LowLoad(samples, config.MaxCpuPercent);
        });
        report?.Invoke(15, "Checking drives");
        Try(i, "Disk", () => Disks(i));
        cancel.ThrowIfCancellationRequested();
        report?.Invoke(28, "Checking storage policy and hardware events");
        Try(i, "TRIM", () => Protection.Trim(i));
        Try(i, "Power", () => Protection.InspectPower(i));
        Try(i, "Storage events", () => StorageEvents.Recent(i));
        Try(i, "Hardware", () => StorageEvents.Hardware(i));
        cancel.ThrowIfCancellationRequested();
        report?.Invoke(40, "Checking volumes");
        foreach (var v in i.Volumes.Where(x => x.Ntfs))
            Try(i, "Offline repair", () =>
            {
                var dirty = Protection.Dirty(v);
                if (dirty == true) i.HasOfflineEvidence = true;
                i.Add("Volume flags", v.Id, dirty switch { true => Health.Warning, false => Health.NotApplicable, _ => Health.Unknown },
                    "FSCTL_IS_VOLUME_DIRTY", dirty switch { true => "Dirty volume. Review existing boot checks.", false => "Dirty flag clear. This does not verify a repair.", _ => "Dirty flag unavailable." });
                if (v.Letter.Length != 2 || !char.IsAsciiLetter(v.Letter[0]) || v.Letter[1] != ':') return;
                var existing = Native.Run(Tool.Chkntfs, v.Letter);
                var status = Offline.Parse(existing, v.Letter);
                bool evidence = status is BootStatus.Dirty or BootStatus.Scheduled ||
                    System.Text.RegularExpressions.Regex.IsMatch(existing.Text, @"(?im)(scheduled to be checked|manually scheduled|is dirty\b)");
                if (evidence) i.HasOfflineEvidence = true;
                i.Add("Offline repair", v.Id, evidence ? Health.Warning : Health.Unknown, "chkntfs",
                    $"Generic check status {status}. Targeted offline repair status unverified.",
                    "Review existing requests and match Wininit or Chkdsk events to this volume after reboot. Do not schedule duplicates.");
            });
        report?.Invoke(50, "Checking restart and servicing state");
        Try(i, "Restart", () => Queries.Com("Microsoft.Update.SystemInfo", s => i.Reboot = (bool)s.RebootRequired));
        Try(i, "Servicing", () =>
        {
            bool busy = ServicingActivity.Busy();
            i.ExternalWork = busy;
            Queries.Com("Microsoft.Update.Installer", s => i.Servicing = busy || (bool)s.IsBusy);
        });
        i.Add("Servicing", "machine", i.Servicing switch { true => Health.NotApplicable, _ => Health.Unknown }, "WUA and process observations",
            i.Servicing switch { true => "Windows is installing updates or running its own maintenance right now. WinSteady waits for it.", false => "No current WUA or observed worker conflict. Other servicing may be hidden.", _ => "Could not verify servicing" });
        i.Add("Restart", "machine", i.Reboot switch { true => Health.Warning, false => Health.Healthy, _ => Health.Unknown }, "WUA only",
            i.Reboot switch { true => "Update reboot required", false => "No WUA reboot request", _ => "Unknown" });
        return i;
    }
    internal static bool LowLoad(IReadOnlyList<double?> samples, int limit) =>
        samples.Count > 0 && samples.All(x => x.HasValue) && samples.Average(x => x!.Value) <= limit;
    static Health Classify(string value) => value switch { "0" => Health.Healthy, "1" => Health.Warning, "2" => Health.Critical, _ => Health.Unknown };
    static string Key(Dictionary<string, string> row) => row["UniqueId"].Trim();
    void Disks(Inventory i)
    {
        var disks = Rows("SELECT * FROM MSFT_Disk", Storage);
        var physical = Rows("SELECT * FROM MSFT_PhysicalDisk", Storage);
        var parts = Rows("SELECT * FROM MSFT_Partition", Storage);
        var trimByDisk = new Dictionary<string, bool>();
        List<Dictionary<string, string>> reliability = [];
        Try(i, "SMART", () => reliability = Rows("SELECT * FROM MSFT_StorageReliabilityCounter", Storage));
        foreach (var d in physical)
        {
            string target = Key(d).Length == 0 ? "unidentified" : Hash(Key(d));
            var h = Classify(d["HealthStatus"]);
            i.Add("Disk", target, h, "MSFT_PhysicalDisk", $"{d["FriendlyName"]} · bus {d["BusType"]} · operational {d["OperationalStatus"]}",
                h == Health.Critical ? "Back up immediately and inspect the device." : null);
            if (reliability.Count > 0) Try(i, "SMART", () => Reliability(i, d, target, reliability));
            var matches = disks.Where(x => Key(d).Length > 0 && Key(x) == Key(d)).ToArray();
            if (matches.Length != 1 || physical.Count(p => Key(p) == Key(d)) != 1)
            {
                i.Add("SMART", target, Health.Unknown, "Mapping", "No unique disk association. Direct queries skipped.");
                continue;
            }
            string number = matches[0]["Number"];
            if (matches[0]["BusType"] == "17") Try(i, "SMART", () => Protection.Nvme(i, number, target));
            else if (reliability.Count == 0) i.Add("SMART", target, Health.Unknown, "CIM", "No device counters available.");
            Try(i, "Write cache", () => trimByDisk[number] = Protection.Device(i, number, target));
        }
        string os = Path.GetPathRoot(Environment.SystemDirectory)![..2];
        foreach (var v in Rows("SELECT * FROM MSFT_Volume", Storage))
        {
            var id = v["Path"];
            if (string.IsNullOrEmpty(id)) continue;
            var letter = v["DriveLetter"].Trim('\0') is { Length: 1 } l ? l + ":" : "";
            var linked = parts.Where(p => p["AccessPaths"].Split('|').Contains(id, StringComparer.OrdinalIgnoreCase)).ToList();
            var part = linked.Count == 1 ? linked[0] : null;
            var disk = disks.SingleOrDefault(d => part != null && d["Number"] == part["DiskNumber"]);
            var match = physical.Where(d => disk != null && Key(d).Length > 0 && Key(d) == Key(disk)).ToArray();
            var phys = match.Length == 1 ? match[0] : null;
            bool mapped = phys != null && disk != null && disks.Count(d => Key(d) == Key(disk)) == 1 && disk["BusType"] is "3" or "10" or "11" or "17"
                && disk["IsOffline"] == "False" && disk["IsReadOnly"] == "False";
            bool reserved = part == null || part["IsHidden"] != "False" || part["IsReadOnly"] != "False" ||
                (part["GptType"].Length > 0 && !part["GptType"].Trim('{', '}').Equals("EBD0A0A2-B9E5-4433-87C0-68B6B72699C7", StringComparison.OrdinalIgnoreCase)) ||
                part["MbrType"] == "39";
            bool totalKnown = ulong.TryParse(v["Size"], out var total);
            bool freeKnown = ulong.TryParse(v["SizeRemaining"], out var free);
            Health health = Classify(v["HealthStatus"]);
            if (mapped) health = CombinedHealth(health, Classify(phys!["HealthStatus"]), Classify(disk!["HealthStatus"]));
            bool trim = mapped && trimByDisk.GetValueOrDefault(disk!["Number"]);
            var volume = new Volume(id, letter, v["FileSystem"], v["DriveType"] == "3", letter.Equals(os, StringComparison.OrdinalIgnoreCase),
                reserved, mapped, phys?["MediaType"] == "4", trim, health, total, free, phys?["MediaType"] == "3");
            i.Volumes.Add(volume);
            if (!volume.Fixed || reserved) continue;
            if (totalKnown && freeKnown && total > 0 && free <= total)
                i.Add("Free space", id, Inventory.Space(volume, config), "MSFT_Volume", $"{letter} {volume.FileSystem} · {free / 1073741824d:F1} GiB available of {total / 1073741824d:F1} GiB",
                    metrics: new() { ["FreeBytes"] = free, ["CapacityBytes"] = total, ["WindowsVolume"] = volume.System ? 1 : 0 });
            else i.Add("Free space", id, Health.Unknown, "MSFT_Volume", $"{letter} {volume.FileSystem} · Capacity could not be verified.");
            i.Add("Mapping", id, mapped ? health : Health.Unknown, "Storage CIM", mapped ? $"Disk {Hash(Key(phys!))}" : "Physical association unavailable or complex",
                metrics: mapped ? new() { ["Ssd"] = phys!["MediaType"] == "4" ? 1 : 0 } : null);
        }
        if (physical.Count == 0) i.Add("Disk", "machine", Health.Unknown, "CIM", "No physical devices exposed");
    }
    internal static Health CombinedHealth(params Health[] signals) =>
        signals.Contains(Health.Critical) ? Health.Critical : signals.Contains(Health.Warning) ? Health.Warning :
        signals.Length > 0 && signals.All(x => x == Health.Healthy) ? Health.Healthy : Health.Unknown;
    static void Reliability(Inventory i, Dictionary<string, string> disk, string target, List<Dictionary<string, string>> rows)
    {
        var matches = rows.Where(r => r["DeviceId"] == disk["DeviceId"]).ToArray();
        var metrics = new Dictionary<string, double>();
        if (matches.Length == 1)
            foreach (string key in new[] { "Temperature", "TemperatureMax", "Wear", "PowerOnHours", "ReadErrorsTotal", "WriteErrorsTotal", "ReadErrorsUncorrected", "WriteErrorsUncorrected" })
                if (double.TryParse(matches[0].GetValueOrDefault(key), out var n)) metrics[key] = n;
        bool errors = metrics.Any(x => x.Key.EndsWith("Uncorrected", StringComparison.Ordinal) && x.Value > 0);
        i.Add("SMART", target, errors ? Health.Critical : Health.Unknown, "MSFT_StorageReliabilityCounter",
            metrics.Count == 0 ? "Counters not exposed" : string.Join(", ", metrics.Select(x => $"{x.Key} {x.Value}")),
            errors ? "Back up immediately. Review uncorrectable errors." : "Vendor-specific coverage. No universal wear threshold.", metrics);
    }
}
