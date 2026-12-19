using WinSteady.Core;

namespace WinSteady.Windows;

// The only supported machine-wide settings here have fixed tools and arguments.
internal static class SettingsChange
{
    internal static bool Available
    {
        get
        {
#if WINSTEADY_VALIDATED_SETTINGS
            return true;
#else
            return false;
#endif
        }
    }
    internal static string? Read(string key) => key switch
    {
        "HibernateType" => Protection.HibernateType(),
        "FastStartup" => Protection.FastStartup() switch { true => "enabled", false => "disabled", _ => null },
        "Trim" => Protection.Trim(new Inventory()) switch { true => "enabled", false => "disabled", _ => null },
        _ => throw new ArgumentException()
    };
    internal static SettingChange? Proposal(string key, string? value, string target) => (key, value) switch
    {
        ("HibernateType", "reduced") => new(key, target, "reduced", "full"),
        ("Trim", "disabled") => new(key, target, "disabled", "enabled"),
        ("FastStartup", "enabled") => new(key, target, "enabled", "disabled"),
        ("FastStartup", "disabled") => new(key, target, "disabled", "enabled"),
        _ => null
    };
    internal static bool Applicable(string key, Inventory inventory)
    {
        if (inventory.Find("machine") is not { Ntfs: true, Mapped: true } v) return false;
        if (key == "HibernateType") return true;
        if (key == "FastStartup") return Protection.HibernateType() != null;
        return key == "Trim" && v.CanTrim && inventory.Volumes.Where(x => !x.Protected && x.Fixed).All(x => x.Ntfs && x.CanTrim)
            && !inventory.Volumes.Any(x => x.FileSystem.Equals("ReFS", StringComparison.OrdinalIgnoreCase));
    }
    // Once a day: puts back what the user turned on in WinSteady when Windows, an update or another program changed it.
    // An ownership record exists only while the choice is active (undo deletes it), so nothing else is ever touched.
    internal static void Reapply(SecureStore store, History history, Settings cfg, Inventory inventory)
    {
        if (!Available || history.Offline.Count > 0 ||
            history.Jobs.Values.Any(j => j.Last?.Status is Outcome.Interrupted or Outcome.PendingRestart)) return;
        foreach (var key in new[] { "HibernateType", "FastStartup", "Trim", "HibernateAC", "HibernateDC" })
        {
            if (!File.Exists(Path.Combine(Install.Private, key + ".json"))) continue;
            try { Reapply(store, history, cfg, inventory, key); }
            catch (Exception ex) when (Queries.Expected(ex)) { }
        }
    }
    internal static Request Restoration(string key, string identity) =>
        new(key == "Trim" ? Job.TrimEnable : Job.Hibernate, key is "HibernateAC" or "HibernateDC" ? "machine" : identity, true, true);

    static void Reapply(SecureStore store, History history, Settings cfg, Inventory inventory, string key)
    {
        var change = store.Read<SettingChange>(key + ".json");
        bool plan = key is "HibernateAC" or "HibernateDC";
        if (change.Name != key || (plan ? !PowerPlan.ValidTimeout(change) : change != Proposal(key, change.Before, change.Identity))) return;
        string target = plan ? PowerPlan.ActivePlan() : inventory.Find("machine")?.Id ?? "";
        string? Current() => plan ? PowerPlan.Timeout(key == "HibernateAC") : Read(key);
        if (Current() is not { } current || !change.Drifted(current, target)) return;
        using var managed = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Power\PowerSettings");
        if (managed != null && (plan || key == "HibernateType")) return;
        using var startupPolicy = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\System");
        if (key == "FastStartup" && startupPolicy?.GetValue("HiberbootEnabled") != null) return;
        var action = Restoration(key, target);
        if (!plan && !Applicable(key, inventory)) return;
        if (Policy.Decide(action, inventory.For(action, cfg, DateTimeOffset.UtcNow)).Permit != Permit.Allow) return;
        // A restore that keeps failing waits like any job (30 min, 2 h, 6 h, then its week), instead of failing again on
        // every scheduled run and filling the History.
        if (Calendar.AutomaticHold(history.Get(action), cfg, DateTimeOffset.UtcNow)) return;
        var running = new Result(action, Outcome.Running, Health.Unknown, "Restoring a setting") { Started = DateTimeOffset.UtcNow };
        store.Begin(running);
        bool done = false;
        try
        {
            done = key switch
            {
                "Trim" => Native.Run(Tool.Fsutil, "behavior", "set", "DisableDeleteNotify", "0").Exit == 0,
                "FastStartup" => Protection.SetFastStartup(change.Applied == "enabled"),
                "HibernateType" => Native.Run(Tool.Powercfg, "/hibernate", "/type", change.Applied).Exit == 0,
                _ => PowerPlan.SetTimeout(change, current)
            } && Current() == change.Applied;
        }
        catch (Exception ex) when (Queries.Expected(ex)) { }
        var result = running with
        {
            Status = done ? Outcome.Completed : Outcome.Failed, Health = done ? Health.NotApplicable : Health.Unknown, Ended = DateTimeOffset.UtcNow,
            Detail = done ? $"{key} was changed outside WinSteady. Your choice ({change.Applied}) was restored." : $"{key} was changed outside WinSteady and could not be restored."
        };
        history.Record(result, TimeZoneInfo.Local, cfg);
        store.Commit(history); store.Log(result);
    }
    internal static Result Apply(Settings cfg, string key, string before, bool undo)
    {
        if (!Available) throw new UnauthorizedAccessException();
        var store = Install.OpenStore();
        using var guard = store.Acquire();
        var history = store.Load();
        cfg.Validate();
        if (store.Read<Settings>("settings.json") != cfg) throw new InvalidDataException();
        using var managed = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Power\PowerSettings");
        if (managed != null && key == "HibernateType") throw new UnauthorizedAccessException();
        using var startupPolicy = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\System");
        if (key == "FastStartup" && startupPolicy?.GetValue("HiberbootEnabled") != null) throw new UnauthorizedAccessException();
        var probe = new Probe(cfg);
        var data = probe.Capture();
        string target = data.Find("machine")?.Id ?? throw new InvalidOperationException();
        var action = new Request(undo ? Job.Rollback : key == "Trim" ? Job.TrimEnable : Job.Hibernate, target, true, true);
        string file = key + ".json";
        // Full hibernation and Full shutdown are plain on/off switches: turning one needs no record of who turned it before.
        // For Full shutdown the record is the latest choice, which WinSteady puts back if something else changes it, so each change replaces it.
        var change = undo ? (key == "HibernateType" ? Proposal(key, "reduced", target) : store.Read<SettingChange>(file)) : Proposal(key, before, target);
        Result Deferred(string why) => new(action, Outcome.Deferred, Health.Unknown, why);
        if (change == null || change != Proposal(key, change.Before, target) || (undo && !change.CanRestore(before, target)) ||
            (!undo && key != "FastStartup" && File.Exists(Path.Combine(Install.Private, file)))) return Deferred("No applicable change or stale ownership record.");
        bool Safe(Inventory i)
        {
            i.Compare(history);
            return history.Offline.Count == 0 && !history.Jobs.Values.Any(j => j.Last?.Status is Outcome.Interrupted or Outcome.PendingRestart) &&
                i.Find("machine")?.Id == target && Applicable(key, i) && Policy.Decide(action, i.For(action, cfg, DateTimeOffset.UtcNow)).Permit == Permit.Allow &&
                Read(key) == before;
        }
        if (!Safe(data)) return Deferred("Verify disk, hardware, ownership, servicing and power prerequisites.");
        if (!Safe(probe.Capture())) return Deferred("Prerequisites changed.");
        var running = new Result(action, Outcome.Running, Health.Unknown, "Machine setting change") { Started = DateTimeOffset.UtcNow };
        store.Begin(running);
        if (!undo) store.Put(file, change);
        if (Read(key) != before) throw new InvalidOperationException("Setting changed.");
        var desired = undo ? change.Before : change.Applied;
        var output = key switch
        {
            "Trim" => Native.Run(Tool.Fsutil, "behavior", "set", "DisableDeleteNotify", undo ? "1" : "0"),
            "FastStartup" => new Output(Protection.SetFastStartup(desired == "enabled") ? 0 : 1, ""),
            _ => Native.Run(Tool.Powercfg, "/hibernate", "/type", desired)
        };
        var after = Read(key);
        if (output.Exit != 0 || after != desired)
        {
            // Only a setting left in an unknown state needs a review. One Windows refused to change is a plain failure,
            // or every later maintenance run would wait for a review of nothing.
            if (after != before) throw new InvalidOperationException("Change unverified. Review journal.");
            if (!undo) File.Delete(Path.Combine(Install.Private, file));
            var failed = running with { Status = Outcome.Failed, Health = Health.Unknown, Ended = DateTimeOffset.UtcNow,
                Detail = "Operation failed. Inspect Windows diagnostics before retrying.", NativeCode = output.Exit };
            history.Record(failed, TimeZoneInfo.Local, cfg);
            store.Commit(history); store.Log(failed);
            return failed;
        }
        if (undo) File.Delete(Path.Combine(Install.Private, file));
        var done = running with { Status = Outcome.Completed, Health = Health.NotApplicable, Ended = DateTimeOffset.UtcNow, Detail = $"{key} verified as {desired}." };
        history.Record(done, TimeZoneInfo.Local, cfg);
        store.Commit(history); store.Log(done);
        return done;
    }
}
