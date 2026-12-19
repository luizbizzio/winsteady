using System.Runtime.InteropServices;
using WinSteady.Core;

namespace WinSteady.Windows;

public static partial class PowerPlan
{
    static readonly Guid Sleep = new("238c9fa8-0aad-41ed-83f4-97be242c8f20");
    static readonly Guid TimeoutSetting = new("9d7815a6-7ee4-497e-8888-515a05f02364");
    static readonly Guid SleepAfter = new("29f6c1db-86da-48c5-9fdb-f2b67b1f44da");
    [LibraryImport("powrprof.dll")] private static partial uint PowerGetActiveScheme(nint root, out nint id);
    [LibraryImport("kernel32.dll")] private static partial nint LocalFree(nint id);
    [LibraryImport("powrprof.dll")] private static partial uint PowerReadACValueIndex(nint root, in Guid id, in Guid group, in Guid setting, out uint value);
    [LibraryImport("powrprof.dll")] private static partial uint PowerWriteACValueIndex(nint root, in Guid id, in Guid group, in Guid setting, uint value);
    [LibraryImport("powrprof.dll")] private static partial uint PowerReadDCValueIndex(nint root, in Guid id, in Guid group, in Guid setting, out uint value);
    [LibraryImport("powrprof.dll")] private static partial uint PowerWriteDCValueIndex(nint root, in Guid id, in Guid group, in Guid setting, uint value);
    [LibraryImport("powrprof.dll")] private static partial uint PowerSetActiveScheme(nint root, in Guid id);
    static Guid Active()
    {
        if (PowerGetActiveScheme(0, out var ptr) != 0 || ptr == 0) throw new InvalidOperationException();
        try { return Marshal.PtrToStructure<Guid>(ptr); } finally { LocalFree(ptr); }
    }
    static uint Read(Guid id, bool ac, bool sleep = false)
    {
        var setting = sleep ? SleepAfter : TimeoutSetting;
        uint result = ac ? PowerReadACValueIndex(0, id, Sleep, setting, out uint value) : PowerReadDCValueIndex(0, id, Sleep, setting, out value);
        if (result != 0) throw new InvalidOperationException();
        return value;
    }
    static Dictionary<string, double> HibernationMetrics(Guid id)
    {
        var metrics = new Dictionary<string, double> { ["AcSeconds"] = Read(id, true), ["DcSeconds"] = Read(id, false) };
        if (Protection.HibernateType() is { } type) metrics["Full"] = type == "full" ? 1 : 0;
        return metrics;
    }
    public static void Inspect(Inventory i, bool? policyOff = null)
    {
        // Some plans (a managed PC, an OEM plan) do not expose every timer. Each reading stands on its own, so one
        // that cannot be read does not hide the others or the Fast Startup state.
        Queries.Try(i, "Power plan", () =>
        {
            var id = Active();
            Queries.Try(i, "Sleep", () => i.Add("Sleep", "machine", Health.NotApplicable, "Power plan",
                $"Sleep timeout · AC {Read(id, true, true)} s · battery {Read(id, false, true)} s. Preserved by WinSteady."));
            Queries.Try(i, "Hibernation", () => i.Add("Hibernation", "machine", Health.NotApplicable, "Power plan",
                $"Hibernate after sleep · AC {Read(id, true)} s · battery {Read(id, false)} s. Zero means no configured timeout.",
                "A timer is not a guarantee of Modern Standby behavior.",
                HibernationMetrics(id)));
        });
        // The policy rarely changes, so a quick refresh reuses what the last full check found.
        bool disabled = policyOff ?? (Native.Run(Tool.Powercfg, "/a") is { Exit: 0 } states &&
            System.Text.RegularExpressions.Regex.IsMatch(states.Text, @"(?im)^\s*Fast Startup\s*\r?\n\s*This action is disabled in the current system policy\."));
        bool? startup = Protection.FastStartup();
        i.Add("Fast Startup", "machine", disabled || startup != null ? Health.NotApplicable : Health.Unknown, "powercfg /a and registry",
            disabled ? "Fast Startup is off. Windows policy disables it." : startup switch { true => "Fast Startup is on.", false => "Fast Startup is off.", _ => "Could not read the Fast Startup setting." },
            "Fast Startup keeps part of the previous session on disk to boot faster. Turn it off if full shutdowns matter more than boot time.",
            startup is { } on ? new() { ["Enabled"] = on ? 1 : 0 } : null);
    }
    // Only the power readings, so a window can follow a change at once without checking the whole PC again.
    public static Summary Refresh(Summary summary)
    {
        var i = new Inventory();
        // The window calls this every time it shows the report: a reading Windows refuses keeps the one in the report.
        try { Inspect(i, summary.Checks.Any(e => e.Module == "Fast Startup" && e.Detail.Contains("policy", StringComparison.Ordinal))); }
        catch (Exception ex) when (Queries.Expected(ex)) { return summary; }
        return Merge(summary, i.Checks);
    }
    // Other readings share these module names (power capabilities under Sleep), so only these sources are replaced,
    // and only where a new reading came in: one Windows did not give keeps its value from the report.
    internal static Summary Merge(Summary summary, IEnumerable<Evidence> readings)
    {
        static bool Mine(Evidence e) => e.Source is "Power plan" or "powercfg /a and registry";
        var fresh = readings.Where(Mine).ToList();
        var modules = fresh.Select(e => e.Module).ToHashSet(StringComparer.Ordinal);
        return summary with { Checks = summary.Checks.Where(e => !(Mine(e) && modules.Contains(e.Module))).Concat(fresh).ToList() };
    }
    internal static string ActivePlan() => Active().ToString("D");
    internal static string Timeout(bool ac) => Read(Active(), ac).ToString();
    internal static bool ValidTimeout(SettingChange change) =>
        change.Name is "HibernateAC" or "HibernateDC" && Guid.TryParseExact(change.Identity, "D", out _)
        && uint.TryParse(change.Applied, out uint value) && value is >= 60 and <= 86400 && value % 60 == 0;

    internal static bool SetTimeout(SettingChange change, string expected)
    {
        if (!ValidTimeout(change) || !Protection.FullHibernate()) return false;
        bool ac = change.Name == "HibernateAC";
        var id = Guid.Parse(change.Identity);
        var seconds = uint.Parse(change.Applied);
        if (Read(id, ac).ToString() != expected || Active() != id) return false;
        uint rc = ac ? PowerWriteACValueIndex(0, id, Sleep, TimeoutSetting, seconds) : PowerWriteDCValueIndex(0, id, Sleep, TimeoutSetting, seconds);
        return rc == 0 && Active() == id && PowerSetActiveScheme(0, id) == 0 && Active() == id && Read(id, ac) == seconds;
    }
    public static SettingChange Preview(Settings c, bool ac)
    {
        c.Validate();
        if (!Protection.FullHibernate()) throw new InvalidOperationException("Full hibernation not confirmed");
        var id = Active();
        return new(ac ? "HibernateAC" : "HibernateDC", id.ToString("D"), Read(id, ac).ToString(), ((ac ? c.HibernateMinutes : c.HibernateBatteryMinutes) * 60).ToString());
    }
    public static Result Apply(SettingChange change, bool rollback, Settings confirmed)
    {
        if (!SettingsChange.Available) throw new UnauthorizedAccessException("Power changes are disabled.");
        var store = Install.OpenStore();
        using var guard = store.Acquire();
        store.Load();
        var c = store.Read<Settings>("settings.json");
        if (c != confirmed) throw new InvalidDataException();
        bool ac = change.Name switch { "HibernateAC" => true, "HibernateDC" => false, _ => throw new InvalidDataException() };
        string name = change.Name + ".json";
        var id = Active();
        var previous = Read(id, ac);
        if (rollback)
        {
            if (store.Read<SettingChange>(name) != change || !change.CanRestore(previous.ToString(), id.ToString("D")))
                throw new InvalidOperationException("Power plan changed");
        }
        else if (Preview(c, ac) != change || previous.ToString() == change.Applied)
            throw new InvalidOperationException("Existing change or changed configuration");
        if (Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Power\PowerSettings") is { } group)
        { group.Dispose(); throw new UnauthorizedAccessException("Managed plan"); }
        // A timer in the power plan is a light, reversible setting the user just asked for, so it does not
        // wait for the power, load and disk conditions that maintenance jobs need.
        var r = new Request(rollback ? Job.Rollback : Job.Hibernate, Manual: true, Approved: true);
        var h = store.Load();
        if (h.Offline.Count > 0 || h.Jobs.Values.Any(x => x.Last?.Status is Outcome.PendingRestart or Outcome.Interrupted))
            return new(r, Outcome.Deferred, Health.Unknown, "Outstanding work requires review.");
        // No restore point here: making one freezes the disk for the whole PC for many seconds, and this timer is put back by Undo.
        var run = new Result(r, Outcome.Running, Health.Unknown, "Power plan interval") { Started = DateTimeOffset.UtcNow };
        store.Begin(run);
        // Applying a new time keeps the value from before the first change, so undo still returns to it.
        var kept = !rollback && File.Exists(Path.Combine(Install.Private, name)) && store.Read<SettingChange>(name) is { } first &&
            first.CanRestore(previous.ToString(), id.ToString("D")) ? change with { Before = first.Before } : change;
        if (!rollback) store.Put(name, kept);
        if (Active() != id || Read(id, ac) != previous) throw new InvalidOperationException("Setting no longer owned");
        var desired = uint.Parse(rollback ? change.Before : change.Applied);
        uint rc = ac ? PowerWriteACValueIndex(0, id, Sleep, TimeoutSetting, desired) : PowerWriteDCValueIndex(0, id, Sleep, TimeoutSetting, desired);
        if (rc != 0 || Active() != id || PowerSetActiveScheme(0, id) != 0 || Read(id, ac) != desired) throw new InvalidOperationException();
        if (rollback) File.Delete(Path.Combine(Install.Private, name));
        var done = run with { Status = Outcome.Completed, Health = Health.NotApplicable, Ended = DateTimeOffset.UtcNow, Detail = "Verified hibernation timeout. Sleep settings unchanged." };
        h.Record(done, TimeZoneInfo.Local, c);
        store.Commit(h);
        store.Log(done);
        return done;
    }
}
