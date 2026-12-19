using System.Text.RegularExpressions;
using System.Diagnostics.Eventing.Reader;
using System.Xml.Linq;
using System.Runtime.InteropServices;
using WinSteady.Core;

namespace WinSteady.Windows;

internal enum BootStatus { Unknown, Clear, Dirty, Scheduled }
internal static partial class Offline
{
    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumeNameForVolumeMountPointW", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial int GetVolumeName(string root, char* volume, uint capacity);

    static unsafe bool CurrentMountMatches(Volume target)
    {
        if (!Regex.IsMatch(target.Letter, @"\A[A-Za-z]:\z")) return false;
        Span<char> name = stackalloc char[64];
        fixed (char* output = name)
        {
            if (GetVolumeName(target.Letter + @"\", output, (uint)name.Length) == 0) return false;
        }
        int end = name.IndexOf('\0');
        return end > 0 && name[..end].Equals(target.Id, StringComparison.OrdinalIgnoreCase);
    }
    internal static bool Available
    {
        get
        {
#if WINSTEADY_VALIDATED_OFFLINE
            return true;
#else
            return false;
#endif
        }
    }
    // A read-only /c prerequisite. No guesses from exit status or partial localized text.
    internal static BootStatus Parse(Output result, string letter)
    {
        if (!result.Complete || result.Exit != 0 || !Regex.IsMatch(letter, @"\A[A-Za-z]:\z")) return BootStatus.Unknown;
        string[] lines = result.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length > 0 && lines[0].Equals("The type of the file system is NTFS.", StringComparison.OrdinalIgnoreCase)) lines = lines[1..];
        var line = string.Join(" ", lines).TrimEnd('.');
        if (line.Equals(letter + " is not dirty", StringComparison.OrdinalIgnoreCase)) return BootStatus.Clear;
        if (line.Equals(letter + " is dirty", StringComparison.OrdinalIgnoreCase)) return BootStatus.Dirty;
        if (line.StartsWith(letter + " ", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(line[3..],
            @"\A(?:has been scheduled to be checked manually|has been manually scheduled to be checked|is scheduled to be checked)(?: the next time the system restarts)?\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return BootStatus.Scheduled;
        return BootStatus.Unknown;
    }
    internal static BootStatus Status(Volume v)
    {
        if (!v.Ntfs || v.Letter.Length != 2 || !char.IsAsciiLetter(v.Letter[0]) || v.Letter[1] != ':') return BootStatus.Unknown;
        var output = Native.Run(Tool.Chkntfs, v.Letter);
        var status = Parse(output, v.Letter);
        if (status != BootStatus.Unknown || !output.Complete || output.Exit != 0) return status;
        // chkntfs answers in the language of Windows. Elsewhere the same facts come from the volume's dirty flag and
        // the boot-time check list, so an offline repair is not refused on every Windows that is not in English.
        return FromFacts(Protection.Dirty(v), BootList());
    }
    static string[]? BootList()
    {
        try
        {
            return Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager", "BootExecute", null) as string[];
        }
        catch (Exception e) when (Queries.Expected(e)) { return null; }
    }
    // Only Windows' own default entry means nothing is scheduled. Anything else counts as a scheduled check.
    internal static BootStatus FromFacts(bool? dirty, string[]? boot) =>
        dirty == null || boot == null ? BootStatus.Unknown
        : dirty == true ? BootStatus.Dirty
        : boot.Select(e => e.Trim()).Where(e => e.Length > 0).All(e => Regex.IsMatch(e, @"\Aautocheck autochk(?: /[A-Za-z]+)* \*\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) ? BootStatus.Clear
        : BootStatus.Scheduled;

    internal static Decision Assess(Inventory data, History history, Settings cfg, Volume v, BootStatus status, bool? dirty, DateTimeOffset now)
    {
        if (!v.System || !v.Ntfs || !v.Mapped || data.Find("machine") != v) return new(Permit.Block, "Unconfirmed system volume.");
        if (status != BootStatus.Clear || dirty != false || history.Offline.Count > 0 ||
            history.Jobs.Values.Any(j => j.Last?.Status is Outcome.Interrupted or Outcome.PendingRestart))
            return new(Permit.Defer, "Existing, dirty or uncertain check state. Do not duplicate boot work.");
        var previous = history.Get(new(Job.BootCheck, v.Id)).Attempt;
        if (!data.Checks.Any(e => e.Module == "NTFS review" && e.Target == v.Id && e.Observed <= now &&
            !e.Stale(now, TimeSpan.FromDays(7)) && (previous == null || e.Observed > previous)))
            return new(Permit.Defer, "No new volume-matched NTFS error justifying a boot check.");
        var action = new Request(Job.BootCheck, v.Id, true, true);
        return Policy.Decide(action, data.For(action, cfg, now));
    }
    internal static Result Schedule(Settings cfg, Volume reviewed)
    {
        if (!Available) throw new UnauthorizedAccessException();
        var store = Install.OpenStore();
        using var guard = store.Acquire();
        var history = store.Load();
        cfg.Validate();
        if (store.Read<Settings>("settings.json") != cfg) throw new InvalidDataException();
        var data = new Probe(cfg).Capture();
        data.Compare(history);
        var action = new Request(Job.BootCheck, reviewed.Id, true, true);
        var v = data.Find("machine");
        if (v == null || v.Id != reviewed.Id || v.Letter != reviewed.Letter || !CurrentMountMatches(v))
            return new(action, Outcome.Deferred, Health.Unknown, "Target changed");
        var decision = Assess(data, history, cfg, v, Status(v), Protection.Dirty(v), DateTimeOffset.UtcNow);
        if (decision.Permit != Permit.Allow) return new(action, Outcome.Deferred, Health.Unknown, decision.Reason);
        var running = new Result(action, Outcome.Running, Health.Unknown, "Conditional Autochk request")
        { Started = DateTimeOffset.UtcNow, BootCheckLetter = v.Letter };
        store.Begin(running);
        // chkntfs accepts the canonical volume name. Never pass an arbitrary path or drive letter for writes.
        var rc = Native.Run(Tool.Chkntfs, "/c", v.Id).Exit;
        var current = new Probe(cfg).Capture(true).Find("machine");
        bool verified = rc == 0 && current?.Id == v.Id && current.Letter == v.Letter && CurrentMountMatches(current) && Status(current) == BootStatus.Scheduled;
        var result = running with
        {
            Ended = DateTimeOffset.UtcNow,
            Status = verified ? Outcome.PendingRestart : Outcome.Interrupted,
            Reboot = verified,
            NativeCode = rc,
            Detail = verified ? "Generic conditional boot check confirmed. No targeted SpotFix or repair success inferred." :
            "Request unverified. Review boot checks before any retry."
        };
        history.Record(result, TimeZoneInfo.Local, cfg);
        store.Commit(history); store.Log(result);
        return result;
    }

    // A conditional check may legitimately leave no Wininit report. Only an administrator
    // may release that hold, after a later full boot and independent volume checks.
    internal static bool CanReview(Result pending, Inventory data, DateTimeOffset? boot,
        bool mountMatches, BootStatus status, bool? dirty)
    {
        if (pending.Status is not (Outcome.Interrupted or Outcome.PendingRestart) ||
            pending.Ended is not { } end || end > data.Captured || data.ExternalWork || data.Servicing != false) return false;
        bool disk = pending.Action.Job is Job.BootCheck or Job.CheckDisk;
        if ((pending.Status == Outcome.PendingRestart || pending.Action.Job == Job.BootCheck) &&
            (boot == null || boot <= end || boot > data.Captured || data.Reboot != false || data.OfflineFor(data.Find(pending.Action.Target)))) return false;
        if (!disk) return true;
        var target = data.Find(pending.Action.Target);
        return target is { Ntfs: true, Mapped: true } && mountMatches && status == BootStatus.Clear && dirty == false &&
            (pending.Action.Job != Job.BootCheck || target.System && target.Id == pending.Action.Target &&
                target.Letter == pending.BootCheckLetter);
    }

    internal static bool CanReview(Result pending, Inventory data)
    {
        var disk = pending.Action.Job is Job.BootCheck or Job.CheckDisk ? data.Find(pending.Action.Target) : null;
        var elapsed = pending.Status == Outcome.PendingRestart || pending.Action.Job == Job.BootCheck
            ? Sessions.Boot(data.Captured).Elapsed : null;
        return CanReview(pending, data, data.Captured - elapsed, disk != null && CurrentMountMatches(disk),
            disk == null ? BootStatus.Unknown : Status(disk), disk == null ? null : Protection.Dirty(disk));
    }

    internal static void VerifyBootCheck(Inventory data, History history, Settings cfg, DateTimeOffset boot)
    {
        var target = data.Find("machine");
        if (target is not { Ntfs: true, Mapped: true } ||
            history.Get(new(Job.BootCheck, target.Id)).Last is not { Status: Outcome.PendingRestart } pending ||
            pending.Ended is not { } scheduled || scheduled >= boot || boot > data.Captured ||
            Status(target) != BootStatus.Clear || Protection.Dirty(target) != false) return;

        string? verifiedLetter = pending.BootCheckLetter == target.Letter && CurrentMountMatches(target) ? pending.BootCheckLetter : null;
        using var reader = new EventLogReader(new EventLogQuery("Application", PathType.LogName,
            "*[System[Provider[@Name='Microsoft-Windows-Wininit'] and EventID=1001]]") { ReverseDirection = true });
        long? record = null;
        int i = 0;
        for (; i < 64; i++)
        {
            using var item = reader.ReadEvent();
            if (item == null || item.TimeCreated is { } time && time.ToUniversalTime() < boot) break;
            if (item.RecordId is not { } id || item.TimeCreated is not { } created || created.ToUniversalTime() > data.Captured) continue;
            var fields = XDocument.Parse(item.ToXml()).Descendants().Where(x => x.Name.LocalName == "Data").Select(x => x.Value);
            if (!HasMatchingBootReport(target, fields, verifiedLetter)) continue;
            if (record.HasValue) return;
            record = id;
        }
        if (i == 64 || !record.HasValue) return;
        history.Record(new(pending.Action, Outcome.Skipped, Health.Unknown,
            $"Boot check report matched volume. Review Wininit record {record.Value} for the Windows result.")
        { Started = boot, Ended = data.Captured }, TimeZoneInfo.Local, cfg);
    }

    internal static bool HasMatchingBootReport(Volume target, IEnumerable<string> fields, string? verifiedLetter = null)
    {
        // A letter is accepted only with the scheduled letter and the verified current mount-manager mapping.
        if (!target.Ntfs) return false;
        string title = "Checking file system on " + target.Id.TrimEnd('\\');
        foreach (var field in fields)
        {
            var lines = field.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var targets = lines.Where(x => x.StartsWith("Checking file system on ", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (targets.Length == 1 && (targets[0].TrimEnd('\\').Equals(title, StringComparison.OrdinalIgnoreCase) ||
                verifiedLetter == target.Letter && Regex.IsMatch(verifiedLetter, @"\A[A-Za-z]:\z") &&
                    targets[0].Equals("Checking file system on " + verifiedLetter, StringComparison.OrdinalIgnoreCase)) &&
                lines.Any(x => x is "Windows has scanned the file system and found no problems." or
                    "Windows has made corrections to the file system.")) return true;
            // The report is written in the language of Windows. Without the English heading, a report that names this
            // volume (its letter, verified as above, or its volume name) stands in. The result is still only "review the
            // record", never a success, and the volume must also be clean and no longer scheduled.
            if (targets.Length == 0 && lines.Length > 0 &&
                (Regex.Match(target.Id, @"Volume\{[0-9A-Fa-f-]{36}\}") is { Success: true } guid && field.Contains(guid.Value, StringComparison.OrdinalIgnoreCase) ||
                 verifiedLetter == target.Letter && Regex.IsMatch(verifiedLetter, @"\A[A-Za-z]:\z") &&
                    Regex.IsMatch(field, @"(?<![A-Za-z])" + Regex.Escape(verifiedLetter) + @"(?![\\/A-Za-z0-9])")))
                return true;
        }
        return false;
    }
}
