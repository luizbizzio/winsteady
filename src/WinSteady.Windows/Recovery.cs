using System.Runtime.InteropServices;
using System.Xml;
using WinSteady.Core;
using static WinSteady.Windows.Queries;
namespace WinSteady.Windows;

public static partial class Recovery
{
    // Do not expose source text, Wi-Fi details or parser exceptions.
    public static bool? CloudState(string input)
    {
        try
        {
            int start = input.IndexOf("<WindowsRE", StringComparison.Ordinal);
            int end = input.IndexOf("</WindowsRE>", StringComparison.Ordinal);
            if (start < 0 || end <= start || input.Length > 65536) return null;
            using var r = XmlReader.Create(new StringReader(input[start..(end + 12)]), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 65536
            });
            bool? value = null;
            while (r.Read())
                if (r.NodeType == XmlNodeType.Element && r.Depth == 1 && r.Name == "CloudRemediation")
                {
                    if (value != null) return null;
                    string? attr = r.GetAttribute("state");
                    if (attr is not ("1" or "0")) return null;
                    value = attr == "1";
                }
            return value;
        }
        catch (XmlException) { return null; }
    }
    // reagentc prints its status in the language of Windows. Its own configuration file does not change with it.
    // The file can only confirm Windows RE is on: a missing or unclear entry stays unknown, never "off".
    public static bool? ReAgentEnabled(string input)
    {
        try
        {
            if (input.Length > 65536) return null;
            using var r = XmlReader.Create(new StringReader(input), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 65536
            });
            string? state = null, path = null, guid = null;
            int states = 0, locations = 0;
            while (r.Read())
            {
                if (r.NodeType != XmlNodeType.Element || r.Depth != 1) continue;
                if (r.Name == "InstallState") { states++; state = r.GetAttribute("state"); }
                if (r.Name == "WinreLocation") { locations++; path = r.GetAttribute("path"); guid = r.GetAttribute("guid"); }
            }
            return states == 1 && locations == 1 && state == "1" && !string.IsNullOrWhiteSpace(path) &&
                Guid.TryParse(guid, out var id) && id != Guid.Empty ? true : null;
        }
        catch (XmlException) { return null; }
    }
    static bool? ReAgentFile()
    {
        try { return ReAgentEnabled(File.ReadAllText(Path.Combine(Environment.SystemDirectory, "Recovery", "ReAgent.xml"))); }
        catch (Exception e) when (Expected(e)) { return null; }
    }
    public static int? Retention(double design, double full) => design > 0 && full > 0 && full <= design * 1.2 && double.IsFinite(design)
        ? (int)Math.Round(full / design * 100) : null;
    public static bool Created(IEnumerable<uint> before, IEnumerable<uint> after, uint requested) =>
        requested != 0 && !before.Contains(requested) && after.Contains(requested);
    // System Restore times look like "20261216190000.000000-000" (UTC).
    internal static bool Recent(string created, DateTimeOffset now) =>
        created.Length >= 14 && DateTimeOffset.TryParseExact(created[..14], "yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var at) && now - at >= TimeSpan.Zero && now - at < TimeSpan.FromHours(24);
    const string TurnOn = "Turn it on in System Properties → System Protection.";
    // Windows lists each protected volume under the System Restore client, with its drive letter as (C%3A).
    // Only administrators and SYSTEM can read that list; anyone else gets no answer.
    internal static bool? ProtectionOn(string drive, string? sessionInterval)
    {
        if (sessionInterval == "0") return false;
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SPP\Clients");
            if (key?.GetValue("{09F7EDC5-294E-4180-AF6A-FB0E6A0E9513}") is not string[] volumes) return key == null ? null : false;
            return ProtectedIn(volumes, drive);
        }
        // A normal window is refused. It must not stop the rest of the check; the published reading fills it in.
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException) { return null; }
    }
    internal static bool ProtectedIn(IEnumerable<string> volumes, string drive) =>
        volumes.Any(v => v.Contains("(" + drive.TrimEnd(':') + "%3A)", StringComparison.OrdinalIgnoreCase));

    static uint[] Points() => Rows("SELECT SequenceNumber FROM SystemRestore", @"root\default")
        .Select(x => uint.Parse(x["SequenceNumber"])).ToArray();
    // SrRestorePtApi.h packs both structures on one-byte boundaries.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
    internal struct RestoreInfo
    {
        internal uint Event, Type;
        internal long Sequence;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string Description;
    }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] internal struct Status { internal uint Error; internal long Sequence; }
    [DllImport("srclient.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern bool SRSetRestorePointW(ref RestoreInfo info, out Status status);
    // System Protection is off by default on many new Windows 11 installs. That is the user's choice, not a failure to retry.
    internal static Result Declined(Request r, uint error) => error switch
    {
        1058 => new(r, Outcome.Skipped, Health.NotApplicable, "System Protection is off, so Windows makes no restore points. Turn it on in System Protection to get them.", 1058),
        112 => new(r, Outcome.Skipped, Health.Warning, "System Restore is paused because the disk is almost full.", 112),
        _ => new(r, Outcome.Failed, Health.Unknown, "System Restore declined the request", unchecked((int)error))
    };
    internal static Result CreatePoint(Request r)
    {
        uint[] old = Points();
        var info = new RestoreInfo { Event = 100, Type = 12, Description = "WinSteady maintenance" };
        if (!SRSetRestorePointW(ref info, out var status) || status.Error != 0)
            return Declined(r, status.Error);
        info.Event = 101; info.Sequence = status.Sequence;
        bool closed = SRSetRestorePointW(ref info, out var end) && end.Error == 0;
        if (!closed || status.Sequence is <= 0 or > uint.MaxValue || !Created(old, Points(), (uint)status.Sequence))
            // Windows makes at most one point a day and reports success without creating another.
            return closed && Rows("SELECT CreationTime FROM SystemRestore", @"root\default").Any(x => Recent(x["CreationTime"], DateTimeOffset.UtcNow))
                ? new(r, Outcome.Completed, Health.Healthy, "A restore point from the last 24 hours already covers this change.")
                : new(r, Outcome.Deferred, Health.Unknown, "New point not verified. Windows may reuse a point from the previous 24 hours.");
        return new(r, Outcome.Completed, Health.Healthy, "Verified new restore point");
    }
    internal static bool? WindowsReStatus(Output result)
    {
        if (!result.Complete || result.Exit != 0) return null;
        var states = System.Text.RegularExpressions.Regex.Matches(result.Text, @"(?im)^[ \t]*Windows RE status:[ \t]*(.+?)\s*$");
        if (states.Count != 1) return null;
        string value = states[0].Groups[1].Value.Trim();
        if (value.Equals("Disabled", StringComparison.OrdinalIgnoreCase)) return false;
        return value.Equals("Enabled", StringComparison.OrdinalIgnoreCase) &&
            result.Text.Contains(@"\\?\GLOBALROOT\device\", StringComparison.OrdinalIgnoreCase) ? true : null;
    }

    public static void Collect(Inventory i, bool battery = true)
    {
        Try(i, "WinRE", () =>
        {
            var result = Native.Run(Tool.Reagentc, "/info");
            bool? enabled = WindowsReStatus(result) ?? ReAgentFile();
            i.Add("WinRE", "machine", enabled switch { true => Health.Healthy, false => Health.Warning, _ => Health.Unknown }, "REAgentC",
                enabled switch { true => "Enabled, location reported", false => "Reported disabled", _ => "Verify Windows RE status in Recovery settings." });
        });
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
            i.Add("Quick recovery", "machine", Health.Unsupported, "OS build", "Requires a supported Windows 11 release.");
        else Try(i, "Quick recovery", () =>
        {
            var response = Native.Run(Tool.Reagentc, "/getrecoverysettings");
            bool? enabled = response is { Exit: 0, Complete: true } ? CloudState(response.Text) : null;
            i.Add("Quick recovery", "machine", enabled switch { true => Health.Healthy, false => Health.Warning, _ => Health.Unknown }, "REAgentC",
                enabled switch { true => "Cloud remediation enabled", false => "Cloud remediation disabled", _ => "Unavailable or restricted" },
                "Check Settings → System → Recovery. Requires supported WinRE and network access to Windows Update.");
        });
        Try(i, "Restore points", () =>
        {
            int count = Points().Length;
            i.Add("Restore points", "machine", count > 0 ? Health.NotApplicable : Health.Warning, "SystemRestore", $"{count} restore points visible.",
                "Restore points cannot replace a backup. Check System Protection separately.");
        });
        Try(i, "System Protection", () =>
        {
            var data = Rows("SELECT RPSessionInterval,DiskPercent FROM SystemRestoreConfig", @"root\default");
            string drive = Environment.GetEnvironmentVariable("SystemDrive") ?? "C:";
            bool? on = ProtectionOn(drive, data.FirstOrDefault()?.GetValueOrDefault("RPSessionInterval"));
            string share = data.FirstOrDefault()?.GetValueOrDefault("DiskPercent") is { Length: > 0 } percent ? percent : "";
            i.Add("System Protection", "machine", on switch { true => Health.Healthy, false => Health.Warning, _ => Health.Unknown }, "SystemRestoreConfig",
                on switch
                {
                    true when share.Length > 0 => $"On for {drive}, using up to {share}% of the drive.",
                    true => $"On for {drive}.",
                    false => $"Off for {drive}. Windows cannot make restore points.",
                    _ => data.Count > 0 ? "Configuration available. Verify per-drive protection in System Protection." : "Protection status unavailable."
                },
                on is false ? TurnOn : null);
        });
        Try(i, "Encryption", () =>
        {
            var items = Rows("SELECT DriveLetter,ProtectionStatus FROM Win32_EncryptableVolume", @"root\CIMV2\Security\MicrosoftVolumeEncryption");
            if (items.Count == 0) i.Add("Encryption", "machine", Health.Unknown, "BitLocker", "BitLocker status is not available on this PC.");
            foreach (var d in items)
                i.Add("Encryption", d["DriveLetter"], d["ProtectionStatus"] switch { "1" => Health.Healthy, "0" => Health.NotApplicable, _ => Health.Unknown },
                    "BitLocker", d["ProtectionStatus"] switch
                    {
                        "1" => $"{d["DriveLetter"]} is encrypted. BitLocker protection is on.",
                        "0" => $"{d["DriveLetter"]} is not protected. BitLocker protection is off.",
                        _ => $"Could not read the BitLocker state of {d["DriveLetter"]}."
                    },
                    "Keep a recovery key backup somewhere safe outside this PC.");
        });
        Try(i, "VSS", () =>
        {
            var s = Rows("SELECT State,StartMode FROM Win32_Service WHERE Name='VSS'").Single();
            i.Add("VSS", "machine", s["StartMode"] == "Disabled" ? Health.Warning : Health.Unknown, "CIM",
                $"Service {s["State"]}, startup {s["StartMode"]}. Writer health unverified.");
        });
        if (battery) Try(i, "Battery", () =>
        {
            var devices = Rows("SELECT * FROM BatteryStaticData", @"root\wmi");
            var full = Rows("SELECT InstanceName,FullChargedCapacity FROM BatteryFullChargedCapacity", @"root\wmi");
            List<Dictionary<string, string>> cycles = [];
            Try(i, "Battery cycles", () => cycles = Rows("SELECT InstanceName,CycleCount FROM BatteryCycleCount", @"root\wmi"));
            if (devices.Count == 0) i.Add("Battery", "machine", Health.NotApplicable, "Battery provider", "No battery reported.");
            foreach (var d in devices)
            {
                var f = full.SingleOrDefault(x => x["InstanceName"] == d["InstanceName"]);
                double.TryParse(d["DesignedCapacity"], out double design);
                double.TryParse(f?["FullChargedCapacity"], out double capacity);
                var estimate = Retention(design, capacity);
                var count = cycles.FirstOrDefault(x => x["InstanceName"] == d["InstanceName"])?["CycleCount"];
                // Same line as the window: below 70% of the original charge the battery has worn.
                i.Add("Battery", Hash(d["InstanceName"]), estimate switch { null => Health.Unknown, < 70 => Health.Warning, _ => Health.Healthy }, "Battery WMI",
                    $"Design {d["DesignedCapacity"]}, full {f?["FullChargedCapacity"] ?? "unknown"}, cycles {count switch { null or "" => "unknown", "0" => "0 reported (may be unavailable)", _ => count }}. " +
                    (estimate == null ? "Retention unavailable." : $"Estimated retention {estimate}%."));
            }
        });
    }
}
