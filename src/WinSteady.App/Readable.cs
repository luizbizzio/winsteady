using System.Globalization;
using System.Text.RegularExpressions;
using WinSteady.Core;

namespace WinSteady.App;

// Windows readings arrive in the words of their providers ("AMRunningMode", "Kernel-Power 41", UTC stamps).
// This turns each one into a plain sentence and a fitting state before the dashboard shows it.
// The engine keeps the original readings: only what is displayed changes.
internal static class Readable
{
    internal static Summary Apply(Summary summary)
    {
        // A job keeps its last reason until it is evaluated again. Once the hardware readings are clear, an old hardware reason is out of date.
        bool hardware = summary.Checks.Any(e => e.Module == "Hardware" && e.Health is Health.Critical or Health.Unknown);
        // A scan keeps saying "repairable" until it runs again, even after a later repair fixed it.
        DateTimeOffset? Last(Job job) => summary.History.Where(r => r.Action.Job == job && r.Success).Max(r => r.Ended);
        bool repaired = Last(Job.RestoreHealth) is { } fixedAt && (Last(Job.ScanHealth) is not { } scanned || fixedAt > scanned);
        return Dismissals.Quiet(summary with { Checks = summary.Checks.Select(e => repaired && e is { Module: "ScanHealth", Health: Health.Warning }
            ? e with { Health = Health.Healthy, Detail = "The damage found by the scan has been repaired.", Recommendation = null }
            : Apply(e, hardware)).ToList() });
    }

    internal static Evidence Apply(Evidence e, bool hardware = true)
    {
        try
        {
            if (!hardware && e.Source == "Maintenance record" && e.Detail.StartsWith("Deferred · Recent severe or unverified hardware", StringComparison.Ordinal))
                return e with { Detail = "Waiting for its turn after the other repairs.", Recommendation = null, Health = Health.NotApplicable };
            return Rewrite(e);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException) { return e; }
    }

    static readonly Regex Stamp = new(@"(\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2})Z", RegexOptions.CultureInvariant);

    static string When(string text)
    {
        var match = Stamp.Match(text);
        return match.Success && DateTimeOffset.TryParse(match.Groups[1].Value + "Z", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
            ? Presentation.Time(at) : "";
    }

    static string Field(string text, string name) => Regex.Match(text, Regex.Escape(name) + @"\s+([^,·]+)").Groups[1].Value.Trim();

    // One whole text per combination, so each language can word its own plurals.
    static string Ago(DateTimeOffset at)
    {
        var span = DateTimeOffset.Now - at;
        if (span < TimeSpan.Zero) return Presentation.Time(at);
        if (span.TotalHours < 1) return Loc.T("less than an hour ago");
        int days = (int)span.TotalDays, hours = span.Hours;
        return (days, hours) switch
        {
            (0, 1) => Loc.T("1 hour ago"),
            (0, _) => Loc.T("{0} hours ago", hours),
            (1, 0) => Loc.T("1 day ago"),
            (_, 0) => Loc.T("{0} days ago", days),
            (1, 1) => Loc.T("1 day, 1 hour ago"),
            (1, _) => Loc.T("1 day, {0} hours ago", hours),
            (_, 1) => Loc.T("{0} days, 1 hour ago", days),
            _ => Loc.T("{0} days, {1} hours ago", days, hours)
        };
    }

    static bool Redacted(Evidence e) => e.Detail == "Device or update details omitted";

    // Result lines the Windows layer builds with a value in them, in the chosen language.
    internal static string Detail(string text)
    {
        var repaired = Regex.Match(text, @"^Corrupt system files were found and (\d+) (?:was|were) repaired\. The next automatic check confirms they stay clean\.$");
        if (repaired.Success)
            return Loc.T("System files repaired: {0}. The next automatic check confirms they stay clean.", repaired.Groups[1].Value);
        var cleanup = Regex.Match(text, @"^(No files were removed\.|Removed (\d+) old files?( \([\d.,]+ [GM]B\))?\.)( Some eligible files could not be removed\.)?( Some folders could not be checked, so nothing in them was removed\.)?( The update sharing cache could not be cleared\.)?$");
        if (cleanup.Success)
        {
            string count = cleanup.Groups[2].Value;
            string line = count switch
            {
                "" => Loc.T("No files were removed."),
                "1" => Loc.T("Removed 1 old file."),
                _ => Loc.T("Removed {0} old files.", count)
            };
            if (cleanup.Groups[3].Success) line += cleanup.Groups[3].Value;
            if (cleanup.Groups[4].Success) line += " " + Loc.T("Some eligible files could not be removed.");
            if (cleanup.Groups[5].Success) line += " " + Loc.T("Some folders could not be checked, so nothing in them was removed.");
            if (cleanup.Groups[6].Success) line += " " + Loc.T("The update sharing cache could not be cleared.");
            return line;
        }
        var scan = Regex.Match(text, @"^(Microsoft Defender (quick|full) scan found no threats|You stopped the (quick|full) scan)\.$");
        if (!scan.Success) return Loc.T(text);
        bool full = (scan.Groups[2].Value + scan.Groups[3].Value) == "full";
        return scan.Groups[2].Success
            ? Loc.T(full ? "Microsoft Defender full scan found no threats." : "Microsoft Defender quick scan found no threats.")
            : Loc.T(full ? "You stopped the full scan." : "You stopped the quick scan.");
    }

    static Evidence Rewrite(Evidence e)
    {
        string d = e.Detail;
        // Plain texts are translated here; texts with values come already translated from Loc.T(text, values).
        Evidence Say(string detail, string? advice = null, Health? health = null) =>
            e with { Detail = Loc.T(detail), Recommendation = advice == null ? null : Loc.T(advice), Health = health ?? e.Health };
        switch (e.Module)
        {
            case "Hardware" when d.StartsWith("Event ", StringComparison.Ordinal):
            {
                string logged = When(d);
                // An administrator reviewed it: it stays listed but no longer counts as a problem.
                if (e.Health == Health.NotApplicable && e.Recommendation == HardwareReview.Note)
                    return Say(Loc.T("Windows logged a serious hardware error on {0}.", logged), HardwareReview.Note, Health.NotApplicable);
                // Older builds saved fatal records as not applicable. A fatal record kept as a warning had no crash near it.
                if (e.Health == Health.Critical || e.Health == Health.NotApplicable && d.Contains(" · fatal · ", StringComparison.Ordinal))
                    return Say(Loc.T("Windows logged a serious hardware error on {0}.", logged), "Back up your files and review the hardware event before maintenance.", Health.Critical);
                if (d.Contains(" · fatal · ", StringComparison.Ordinal))
                    return Say(Loc.T("Windows logged a serious hardware error on {0}.", logged), null, Health.Warning);
                return d.Contains(" · corrected · ", StringComparison.Ordinal)
                    ? Say(Loc.T("Windows logged a hardware error it corrected on {0}.", logged), e.Recommendation) : e;
            }
            case "Defender" when d.StartsWith("Mode ", StringComparison.Ordinal):
            {
                bool passive = Field(d, "Mode").Contains("Passive", StringComparison.OrdinalIgnoreCase);
                bool realtime = Field(d, "real-time") == "True";
                string age = Field(d, "signature age");
                // "signature age 2 days" from the provider: only the number is kept, so the words can be translated.
                string days = Regex.Match(age, @"^\d+").Value;
                string definitions = age.Length == 0 ? "" : " " + (age.StartsWith("0 ", StringComparison.Ordinal) ? Loc.T("Definitions are up to date.")
                    : days == "1" ? Loc.T("Definitions are 1 day old.") : days.Length != 0 ? Loc.T("Definitions are {0} days old.", days) : Loc.T("Definitions are {0} old.", age));
                if (passive) return Say("Another antivirus is in charge. Microsoft Defender runs in passive mode.");
                return realtime ? Say(Loc.T("Real-time protection is on.") + definitions)
                    : Say(Loc.T("Real-time protection is off, so threats are only caught by scans.") + definitions,
                        "Turn it on in Windows Security → Virus & threat protection. If you turned it off on purpose, dismiss this.");
            }
            case "Encryption" when Regex.Match(d, @"^([A-Za-z]:) is (encrypted|not protected)\.") is { Success: true } locked:
                return Say(locked.Groups[2].Value == "encrypted" ? Loc.T("{0} is encrypted. BitLocker protection is on.", locked.Groups[1].Value)
                    : Loc.T("{0} is not protected. BitLocker protection is off.", locked.Groups[1].Value), e.Recommendation);
            case "Encryption" when Regex.Match(d, @"^Could not read the BitLocker state of ([A-Za-z]:)") is { Success: true } unread:
                return Say(Loc.T("Could not read the BitLocker state of {0}.", unread.Groups[1].Value), e.Recommendation);
            case "Antivirus" when e.Source == "IWSCProductList":
                return Say("Registered antivirus products are listed in Windows Security.");
            case "Battery" when Regex.Match(d, @"retention (\d+)%") is { Success: true } kept:
            {
                int percent = int.Parse(kept.Groups[1].Value, CultureInfo.InvariantCulture);
                return Say(Loc.T("The battery holds {0}% of its original charge.", percent),
                    percent < 70 ? "The battery has worn. It may be time to replace it." : null, percent < 70 ? Health.Warning : Health.Healthy);
            }
            case "Boot": return Say("Windows started.");
            case "Driver" when d.StartsWith("Driver ·", StringComparison.Ordinal): return Say("A driver did not load during startup.");
            case "Unexpected shutdown":
                return Say(Loc.T("Windows did not shut down cleanly {0}, for example after a power cut or a forced power-off.", Ago(e.Observed)),
                    "Nothing to do if you know why. If it keeps happening, check the power supply and drivers.");
            case "Timeline" when d.StartsWith("Unexpected shutdown on", StringComparison.Ordinal):
            {
                var stamps = Stamp.Matches(d);
                string shutdown = stamps.Count > 0 ? When(stamps[0].Value) : "";
                return Say(Loc.T("The PC shut down unexpectedly on {0}, shortly after an update was installed. They may be unrelated.", shutdown));
            }
            case "Free space" when Regex.Match(d, @"([\d.]+) GiB available of ([\d.]+) GiB") is { Success: true } space:
            {
                string fs = Regex.Match(d, @"^(?:[A-Za-z]:\s*(?:·\s*)?)?(\w+)").Groups[1].Value;
                string letter = Regex.Match(d, @"^[A-Za-z]:").Value;
                return Say($"{letter} {fs} · {Loc.T("{0} GB free of {1} GB", space.Groups[1].Value, space.Groups[2].Value)}".Trim());
            }
            case "Full boot" when Stamp.Match(d) is { Success: true } boot:
                return DateTimeOffset.TryParse(boot.Groups[1].Value + "Z", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var booted) ? Say(Ago(booted)) : e;
            case "Hibernation" when Regex.Match(d, @"AC (\d+) s · battery (\d+) s") is { Success: true } h:
            {
                int ac = int.Parse(h.Groups[1].Value, CultureInfo.InvariantCulture) / 60, dc = int.Parse(h.Groups[2].Value, CultureInfo.InvariantCulture) / 60;
                if (!WinSteady.Windows.PowerState.HasBattery())
                    return Say(ac == 0 ? "The PC does not hibernate on its own." : Loc.T("Hibernates after {0} min of sleep.", ac));
                return Say((ac, dc) switch
                {
                    (0, 0) => "The PC does not hibernate on its own.",
                    (0, _) => Loc.T("Hibernates after {0} min of sleep on battery, never when plugged in.", dc),
                    (_, 0) => Loc.T("Hibernates after {0} min of sleep plugged in, never on battery.", ac),
                    _ => Loc.T("Hibernates after {0} min of sleep plugged in, {1} min on battery.", ac, dc)
                });
            }
            case "Offline repair" when d.StartsWith("Generic check status Clear", StringComparison.Ordinal):
                return Say("No boot-time repair is waiting.", null, Health.NotApplicable);
            case "Pagefile" when Regex.Match(d, @"(\d+) of (\d+) MiB") is { Success: true } page:
                return Say(Loc.T("Page file: {0} MB of {1:0.#} GB in use.", page.Groups[1].Value, int.Parse(page.Groups[2].Value, CultureInfo.InvariantCulture) / 1024.0));
            case "Power" when d == "AC connected": return Say("Plugged in.");
            case "Power" when d.StartsWith("Battery", StringComparison.Ordinal) || d == "On battery": return Say("On battery.");
            case "Quick recovery" when d == "Unavailable or restricted":
                return Say("Quick machine recovery is not available on this PC.", null, Health.NotApplicable);
            case "Restart" when d == "No WUA reboot request": return Say("Updates do not need a restart.");
            case "Restore points" when Regex.Match(d, @"^(\d+) restore points? visible") is { Success: true } points:
            {
                int n = int.Parse(points.Groups[1].Value, CultureInfo.InvariantCulture);
                return Say(n == 0 ? "No restore points yet." : n == 1 ? "1 restore point available." : Loc.T("{0} restore points available.", n));
            }
            case "Servicing" when d.StartsWith("No current WUA", StringComparison.Ordinal):
                return Say("Windows is not installing updates right now.", null, Health.Healthy);
            case "Sleep" when d.StartsWith("Modern Standby", StringComparison.Ordinal):
                return Say((Field(d, "Modern Standby S0") == "True", Field(d, "S4") == "True") switch
                {
                    (true, true) => "Modern Standby · hibernation available.",
                    (true, false) => "Modern Standby · no hibernation.",
                    (false, true) => "Classic sleep · hibernation available.",
                    _ => "Classic sleep · no hibernation."
                });
            case "SMART" when d.StartsWith("CriticalWarning", StringComparison.Ordinal):
            {
                string temperature = Field(d, "Temperature");
                if (e.Health != Health.Healthy || Field(d, "CriticalWarning") != "0") return e;
                string state = Loc.T("No warnings.");
                return Say(temperature.Length == 0 ? $"NVMe SSD · {state}" : $"NVMe SSD · {temperature} °C · {state}", e.Recommendation);
            }
            case "TRIM" when d == "Delete notifications enabled": return Say("TRIM is on.");
            case "TRIM" when d == "Delete notifications disabled": return Say("TRIM is off.", e.Recommendation);
            case "Uptime" when Regex.Match(d, @"^([\d.]+) days") is { Success: true } up:
                return Say(Loc.T("Running for {0} days, including sleep.", up.Groups[1].Value), null, Health.NotApplicable);
            case "Volume flags" when d.StartsWith("Dirty flag clear", StringComparison.Ordinal): return Say("The drive is not marked for repair.");
            case "Windows" when d.StartsWith("Microsoft Windows", StringComparison.Ordinal):
            {
                var parts = d.Split(" · ");
                string name = parts[0].Replace("Microsoft ", "", StringComparison.Ordinal);
                string build = parts.FirstOrDefault(p => p.StartsWith("build ", StringComparison.Ordinal)) ?? "";
                string arch = parts.FirstOrDefault(p => p is "X64" or "Arm64" or "X86")?.ToLowerInvariant() ?? "";
                return Say(string.Join(" · ", new[] { name, build, arch }.Where(x => x.Length != 0)));
            }
            case "WinRE" when d.StartsWith("Enabled", StringComparison.Ordinal): return Say("Windows recovery tools are enabled.");
            case "Write cache" when d == "Enabled": return Say("Write caching is on.");
            case "Buffer flushing": return Say("Windows cannot confirm the drive keeps cached data safe during a power cut.", e.Recommendation);
            case "Cache capabilities": return Say(d.Contains("Flush command support True", StringComparison.Ordinal) ? "The drive supports cache flushing." : "The drive does not report cache flushing.");
            case "Fast Startup" when d.Contains("policy disables", StringComparison.Ordinal): return Say("Fast Startup is off.");
            case "Updates" when Redacted(e):
                return Say(e.Health switch
                {
                    Health.Warning or Health.Critical => "An update failed to install recently.",
                    _ => "Updates are installing normally."
                }, e.Health is Health.Warning or Health.Critical ? "Windows usually retries on its own. Open Windows Update if it keeps failing." : null);
            case "Updates" when e.Source == "WUA" && e.Detail.Contains(" · operation ", StringComparison.Ordinal):
            {
                // Without the version number and release channel Windows adds to many titles.
                string name = Regex.Replace(e.Detail.Split(" · operation ")[0], @" \(Version [^)]*\)| - Current Channel \([^)]*\)", "");
                return e.Health is Health.Warning or Health.Critical
                    ? Say(Loc.T("\u201C{0}\u201D failed to install.", name), "Windows usually retries on its own. Open Windows Update if it keeps failing.")
                    : Say(Loc.T("Last installed {0}: {1}.", Ago(e.Observed), name));
            }
            case "Devices" when Redacted(e):
                return e.Health switch
                {
                    Health.Warning or Health.Critical => Say("A device reports a problem.", "Open Device Manager to see which one."),
                    Health.Healthy => Say("No device errors reported."),
                    _ => e
                };
            case "Drivers" when Redacted(e) && e.Source == "Signed driver inventory":
                return e.Health == Health.Warning ? Say("Storage driver version changed since the previous observation.", e.Recommendation) : e;
        }
        // Maintenance records: say what happened, not how it was recorded.
        if (e.Source == "Maintenance record")
        {
            if (d == "No verified result recorded") return Say("Not run yet.", null, Health.NotApplicable);
            if (d.StartsWith("Deferred · ", StringComparison.Ordinal))
            {
                // The reason is a whole sentence of its own, so it can be translated as one.
                string reason = d["Deferred · ".Length..].Split(" · ")[0].Trim();
                return Say(Loc.T("Waiting: {0}", Loc.T(reason.EndsWith('.') ? reason : reason + ".")), null, Health.NotApplicable);
            }
            var parts = d.Split(" · ");
            if (parts.Length > 1 && parts[0] is "Completed" or "Failed")
            {
                // "Completed · No NTFS errors reported · Last attempted …Z · Last success …Z · Waiting …"
                string outcome = parts[1].Trim().TrimEnd('.') switch
                {
                    // What the tools print, in plain words.
                    "Windows Resource Protection reported no integrity violations" or "Windows Resource Protection did not find any integrity violations" => "No damaged system files found.",
                    "No NTFS errors reported" => "No file system errors found.",
                    "No corruption reported" => "No damage found.",
                    var other => other + "."
                };
                string last = parts.FirstOrDefault(p => p.StartsWith("Last attempted ", StringComparison.Ordinal)) is { } tried ? When(tried) : "";
                string checkedAt = last.Length == 0 ? "" : " " + Loc.T("Last run {0}.", last);
                if (outcome == "Repairable corruption.")
                    return Say(Loc.T("Some Windows files are damaged and can be repaired.") + checkedAt, "The repair runs in a coming maintenance, or press Authorize to run it now.");
                return Say(Loc.T(outcome) + checkedAt);
            }
        }
        return e;
    }
}
