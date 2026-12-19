using System.Diagnostics.Eventing.Reader;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using WinSteady.Core;
using static WinSteady.Windows.Queries;
namespace WinSteady.Windows;

public static partial class Monitoring
{
    [LibraryImport("wscapi.dll")]
    private static partial int WscGetSecurityProviderHealth(uint providers, out int health);
    public static string? Kind(string channel, string provider, int id)
    {
        if (channel == "Application" && provider is "Microsoft-Windows-Wininit" or "Chkdsk" or "Microsoft-Windows-Chkdsk")
            return "Volume verification";
        if (channel != "System") return null;
        if (StorageEvents.Matches(provider, id)) return "Storage event";
        return (provider, id) switch
        {
            ("Microsoft-Windows-WHEA-Logger", _) => "Hardware",
            ("Microsoft-Windows-Kernel-Power", 41) => "Unexpected shutdown",
            ("Microsoft-Windows-WER-SystemErrorReporting", 1001) => "BugCheck",
            ("Microsoft-Windows-WindowsUpdateClient", 19 or 20) => "Update",
            ("Microsoft-Windows-Kernel-PnP", 219) => "Driver",
            ("Microsoft-Windows-Kernel-General", 12) => "Boot",
            _ => null
        };
    }
    public static void Collect(Inventory i, History state, Settings cfg)
    {
        Try(i, "Devices", () =>
        {
            var devices = Rows("SELECT Name,ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0");
            foreach (var d in devices.Take(50))
            {
                var code = d["ConfigManagerErrorCode"];
                i.Add("Devices", "machine", code == "22" ? Health.NotApplicable : Health.Warning, "PnP",
                    $"{d["Name"]} · code {code}", code == "22" ? "Device disabled. This may be intentional." : "Review this current code in Device Manager.");
            }
            if (devices.Count == 0) i.Add("Devices", "machine", Health.Healthy, "PnP", "No reported device problem codes.");
        });
        Try(i, "Drivers", () =>
        {
            var drivers = Rows("SELECT DeviceName,DriverVersion,DriverDate FROM Win32_PnPSignedDriver WHERE DeviceClass='SCSIAdapter' OR DeviceClass='HDC' OR DeviceClass='DiskDrive'");
            foreach (var d in drivers)
            {
                string key = Hash(d["DeviceName"]), version = d["DriverVersion"];
                var old = state.Trends.LastOrDefault(x => x.Module == "Drivers" && x.Target == key);
                i.Add("Drivers", key, old != null && old.Detail != version ? Health.Warning : Health.NotApplicable, "Signed driver inventory", version,
                    old != null && old.Detail != version ? "Storage driver version changed since the previous observation." : null);
            }
        });
        Try(i, "Pagefile", () =>
        {
            var files = Rows("SELECT AllocatedBaseSize,CurrentUsage,PeakUsage FROM Win32_PageFileUsage");
            i.Add("Pagefile", "machine", files.Count > 0 ? Health.NotApplicable : Health.Unknown, "CIM", files.Count == 0 ? "No active pagefile reported" :
                string.Join(", ", files.Select(f => $"{f["CurrentUsage"]} of {f["AllocatedBaseSize"]} MiB in use")));
        });
        Try(i, "Antivirus", () => Antivirus.Collect(i));
        Try(i, "Antivirus", () =>
        {
            int hr = WscGetSecurityProviderHealth(4, out int status);
            i.Add("Antivirus", "machine", hr != 0 ? Health.Unknown : status == 0 ? Health.NotApplicable : Health.Warning, "Security Center", $"Aggregate antivirus result {status}, HRESULT 0x{hr:X8}. Check individual providers.");
        });
        Try(i, "Defender", () =>
        {
            var d = Rows("SELECT AMRunningMode,AntivirusEnabled,AntivirusSignatureAge,RealTimeProtectionEnabled,OnAccessProtectionEnabled,BehaviorMonitorEnabled FROM MSFT_MpComputerStatus", @"root\Microsoft\Windows\Defender").Single();
            var health = Antivirus.Classify(d["AMRunningMode"], d["AntivirusEnabled"], d["AntivirusSignatureAge"]);
            // Defender in charge with real-time protection off leaves the PC unprotected between scans. It may be on purpose,
            // so it is a warning the user can dismiss, not a problem.
            bool unguarded = health == Health.Healthy && d["RealTimeProtectionEnabled"] == "False";
            if (unguarded) health = Health.Warning;
            i.Add("Defender", "machine", health, "Defender",
                $"Mode {d["AMRunningMode"]}, antivirus {d["AntivirusEnabled"]}, signature age {d["AntivirusSignatureAge"]} days, real-time {d["RealTimeProtectionEnabled"]}, on-access {d["OnAccessProtectionEnabled"]}, behavior monitoring {d["BehaviorMonitorEnabled"]}",
                "Check Virus & threat protection and any management policy. Passive mode requires separate provider review.");
            // Security Center calls Defender "off" when only real-time protection is, which is not reported here.
            if (unguarded)
                for (int n = 0; n < i.Checks.Count; n++)
                    if (i.Checks[n] is { Module: "Antivirus", Health: Health.Warning } off) i.Checks[n] = off with { Health = Health.NotApplicable };
        });
        // The Windows Update agent can stop answering while its service starts or is stuck. A call that never returns
        // would keep the scheduled task running for good and stop every later run, so it is given two minutes.
        Try(i, "Updates", () =>
        {
            var u = Queries.Within(TimeSpan.FromMinutes(2), () =>
            {
                var found = new Inventory { Captured = i.Captured };
                Queries.Com("Microsoft.Update.Session", s =>
        {
            dynamic search = s.CreateUpdateSearcher();
            try
            {
                int count = Math.Min(100, (int)search.GetTotalHistoryCount());
                if (count == 0) { found.Add("Updates", "machine", Health.Unknown, "WUA", "No history available"); return; }
                dynamic entries = search.QueryHistory(0, count);
                try
                {
                    var attempts = new List<UpdateAttempt>();
                    for (int j = 0; j < count; j++)
                    {
                        dynamic item = entries.Item(j);
                        try
                        {
                            var date = (DateTime)item.Date;
                            if (date < DateTime.UtcNow.AddDays(-cfg.HistoryDays)) continue;
                            int result = item.ResultCode, code = item.HResult;
                            if ((int)item.Operation == 1 && result is 2 or 4)
                            {
                                dynamic identity = item.UpdateIdentity;
                                try
                                {
                                    if (Guid.TryParse((string)identity.UpdateID, out Guid update))
                                        attempts.Add(new(update, new DateTimeOffset(DateTime.SpecifyKind(date, DateTimeKind.Utc)), result, code));
                                }
                                finally { Marshal.FinalReleaseComObject(identity); }
                            }
                            string title = (string)item.Title;
                            // Defender definitions and Store app packages ("9NRZT3Q9R3DL-Microsoft...") install several times a day
                            // and would always be the latest entry. Their failures still show.
                            if (result == 2 && (title.StartsWith("Security Intelligence Update", StringComparison.Ordinal) ||
                                System.Text.RegularExpressions.Regex.IsMatch(title, @"\A[0-9A-Z]{12}-"))) continue;
                            found.Checks.Add(new("Updates", "machine", result == 2 ? Health.NotApplicable : Health.Warning, "WUA",
                                $"{title} · operation {item.Operation} · result {result} · 0x{code:X8}", new DateTimeOffset(DateTime.SpecifyKind(date, DateTimeKind.Utc)), "Most recent 100 records"));
                        }
                        finally { Marshal.FinalReleaseComObject(item); }
                    }
                    found.UpdateAttempts.AddRange(attempts);
                }
                finally { Marshal.FinalReleaseComObject(entries); }
            }
            finally { Marshal.FinalReleaseComObject(search); }
                });
                return found;
            });
            i.Checks.AddRange(u.Checks);
            i.UpdateAttempts.AddRange(u.UpdateAttempts);
            Settle(i.Checks);
        });
        foreach (string channel in new[] { "System", "Application" }) Try(i, channel, () => Events(i, state, channel));
        Correlate(i);
    }
    // A failed update only matters until Windows gets past it: the same update installed later, or a newer
    // Windows update installed (monthly updates replace older ones). Retries of one failure are shown once.
    internal static void Settle(List<Evidence> checks)
    {
        static string Title(Evidence e) => e.Detail.Split(" · operation ")[0];
        static bool Windows(string title) => System.Text.RegularExpressions.Regex.IsMatch(title, @"^\d{4}-\d{2} (Cumulative |Security |Preview )*Update( Preview)? (for Windows .*)?\(KB\d+\)") ||
            // Windows names its updates in its own language ("2026-12 Atualização Cumulativa para Windows 11 ... (KB…)").
            // The month, the KB number and the Windows build ("(26300.10075)") stay the same in every language. Other
            // monthly updates (.NET, the Defender platform) carry no build, so they never stand in for a Windows one.
            System.Text.RegularExpressions.Regex.IsMatch(title, @"^\d{4}-\d{2} .*\(KB\d+\) \(\d{5}\.\d+\)\s*$");
        var updates = checks.Where(e => e.Module == "Updates" && e.Source == "WUA").ToList();
        var installed = updates.Where(e => e.Health == Health.NotApplicable).ToList();
        var failures = updates.Where(e => e.Health == Health.Warning).ToList();
        var keep = failures.GroupBy(Title).Select(g => g.MaxBy(e => e.Observed)!)
            .Where(f => !installed.Any(ok => ok.Observed > f.Observed && (Title(ok) == Title(f) || Windows(Title(f)) && Windows(Title(ok)))))
            .ToHashSet();
        checks.RemoveAll(e => failures.Contains(e) && !keep.Contains(e));
    }
    public static void Correlate(Inventory i)
    {
        // Defender definitions install several times a day, so only Windows and driver updates count, and only the day before.
        // The event itself is already listed, so the link is information, not another warning.
        var updates = i.Checks.Where(x => x.Module == "Updates" && x.Source == "WUA" && !x.Detail.StartsWith("Security Intelligence Update", StringComparison.Ordinal) &&
            // Defender definitions always carry this KB number, whatever the language of Windows.
            !x.Detail.Contains("KB2267602", StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var e in i.Checks.Where(x => x.Module is "BugCheck" or "Storage event" or "Unexpected shutdown").ToArray())
        {
            var update = updates.Where(x => x.Observed <= e.Observed && e.Observed - x.Observed < TimeSpan.FromDays(1)).MaxBy(x => x.Observed);
            if (update != null) i.Add("Timeline", "machine", Health.NotApplicable, "Local history",
                $"{e.Module} on {e.Observed:u} followed an update record on {update.Observed:u}. Correlation only. Cause unconfirmed.");
        }
    }
    static void Events(Inventory i, History h, string channel)
    {
        string filter = channel == "System" ? "EventID=7 or EventID=51 or EventID=55 or EventID=98 or EventID=129 or EventID=153 or EventID=157 or EventID=41 or EventID=1001 or EventID=219 or EventID=12 or Provider[@Name='Microsoft-Windows-WHEA-Logger']" :
            "Provider[@Name='Microsoft-Windows-Wininit'] or Provider[@Name='Chkdsk'] or Provider[@Name='Microsoft-Windows-Chkdsk']";
        using var reader = new EventLogReader(new EventLogQuery(channel, PathType.LogName, $"*[System[TimeCreated[timediff(@SystemTime) <= 2592000000] and ({filter})]]") { ReverseDirection = true });
        string? last = h.Checkpoints.GetValueOrDefault(channel), next = null;
        bool found = false;
        for (int n = 0; n < 512; n++)
        {
            using var e = reader.ReadEvent();
            if (e == null) break;
            string stamp = $"{channel}/{e.ProviderName}/{e.Id}/{e.Version}/{e.RecordId}/{e.TimeCreated?.ToUniversalTime().Ticks}";
            if (last == stamp) { found = true; break; }
            next ??= stamp;
            var kind = Kind(channel, e.ProviderName ?? "", e.Id);
            if (kind is null or "Hardware" || e.TimeCreated == null || h.Trends.Any(x => x.Source == stamp) || StorageEvents.IsClear(e)) continue;
            var data = XDocument.Parse(e.ToXml()).Descendants().Where(x => x.Name.LocalName == "Data").ToList();
            if (kind == "Volume verification")
            {
                var target = MatchVolume(i.Volumes, data.Select(d => d.Value));
                DateTimeOffset observed = e.TimeCreated.Value.ToUniversalTime();
                var prior = target == null ? null : new[]{h.Get(new(Job.CheckDisk,target.Id)).Attempt,h.Get(new(Job.BootCheck,target.Id)).Attempt,
                    target.System?h.Get(new(Job.CheckDisk)).Attempt:null}.Max();
                var boot = Sessions.Boot(i.Captured);
                bool after = prior != null && boot.Elapsed != null && prior < i.Captured - boot.Elapsed && observed >= i.Captured - boot.Elapsed && observed <= i.Captured;
                i.Checks.Add(new(kind, target?.Id ?? "machine", Health.Unknown, stamp,
                    target == null ? "Volume identity unavailable." : after ? "Matching post-boot event. Verify repair outcome in Windows." :
                    "Volume matched. Repair chronology unconfirmed.", observed, Recommendation: "An event or a clear dirty bit alone cannot establish successful targeted repair."));
                continue;
            }
            var values = data.Where(x => x.Name.LocalName == "Data" &&
                x.Attribute("Name")?.Value is "BugcheckCode" or "DiskNumber" or "Status" or "ErrorCode")
                .Where(x => System.Text.RegularExpressions.Regex.IsMatch(x.Value, @"\A(?:0x)?[0-9A-Fa-f]{1,16}\z"))
                .Select(x => $"{x.Attribute("Name")!.Value}={x.Value}");
            i.Checks.Add(new(kind, "machine", kind is "Boot" or "Driver" ? Health.NotApplicable : Health.Warning, stamp,
                $"{kind} · {e.ProviderName} {e.Id} {string.Join(" ", values)}", e.TimeCreated.Value.ToUniversalTime(), "30 days, up to 512 records"));
        }
        if (next != null) h.Checkpoints[channel] = next;
        if (last != null && !found) i.Add("Event history", channel, Health.Unknown, "Checkpoint", "Log cleared, rotated or outside retained window. Review coverage.");
    }
    internal static Volume? MatchVolume(IEnumerable<Volume> volumes, IEnumerable<string> fields)
    {
        var matches = volumes.Where(v => v.Ntfs && fields.Any(f => f.Contains(v.Id[4..^1], StringComparison.OrdinalIgnoreCase))).Take(2).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }
}
