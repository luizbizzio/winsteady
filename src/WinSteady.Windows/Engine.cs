using WinSteady.Core;
namespace WinSteady.Windows;

public sealed class Engine(Settings cfg)
{
    public Inventory Read(History state, bool weekly = true, bool battery = true, CancellationToken cancel = default, Action<int, string>? report = null)
    {
        cfg.Validate();
        var i = new Probe(cfg).Capture(cancel: cancel, report: report);
        cancel.ThrowIfCancellationRequested();
        report?.Invoke(60, "Reading update and event history");
        Monitoring.Collect(i, state, cfg);
        cancel.ThrowIfCancellationRequested();
        report?.Invoke(76, "Reading power settings");
        Queries.Try(i, "Power plan", () => PowerPlan.Inspect(i));
        Queries.Try(i, "Boot", () =>
        {
            var boot = Sessions.Boot(i.Captured);
            if (boot.Elapsed != null) i.Add("Full boot", "machine", Health.NotApplicable, "Kernel-Boot and uptime",
                $"Last full boot {i.Captured - boot.Elapsed:u}");
        });
        cancel.ThrowIfCancellationRequested();
        report?.Invoke(86, "Checking recovery and security");
        if (weekly) Recovery.Collect(i, battery);
        // Readings kept from the weekly pass. An older build saved "BitLocker off" as a warning, which it no longer is.
        foreach (var old in state.RecoverySnapshot.Where(e => !i.Checks.Any(x => x.Module == e.Module)))
            i.Checks.Add(old is { Module: "Encryption", Health: Health.Warning } ? old with { Health = Health.NotApplicable } : old);
        report?.Invoke(96, "Preparing results");
        i.Compare(state);
        AddHistory(i, state, cfg);
        return i;
    }
    static void AddHistory(Inventory i, History state, Settings cfg)
    {
        i.Checks.RemoveAll(x => x.Source == "Maintenance record");
        foreach (var j in new[] { Job.ScanHealth, Job.RestoreHealth, Job.Sfc, Job.CheckDisk, Job.Retrim, Job.Defrag, Job.Cleanup, Job.ComponentCleanup, Job.RestorePoint, Job.BootCheck, Job.DefenderScan, Job.DefenderFullScan })
        {
            var stamps = state.Jobs.Values.Where(s => s.Last?.Action.Job == j).ToArray();
            if (stamps.Length == 0)
                i.Add(j.ToString(), "machine", Health.Unknown, "Maintenance record", "No verified result recorded");
            foreach (var stamp in stamps)
            {
                var last = stamp.Last!;
                int interval = j switch
                {
                    Job.ScanHealth => cfg.ScanHealthDays,
                    Job.Sfc => cfg.SfcDays,
                    Job.CheckDisk => cfg.CheckDiskDays,
                    Job.Retrim => cfg.RetrimDays,
                    Job.DefenderScan => cfg.DefenderScanDays,
                    Job.DefenderFullScan => cfg.DefenderFullScanDays,
                    Job.Defrag => cfg.DefragDays,
                    Job.ComponentCleanup => cfg.ComponentCleanupDays,
                    Job.Cleanup => cfg.CleanupDays ?? cfg.WeeklyDays,
                    Job.RestorePoint => cfg.WeeklyDays,
                    _ => 0
                };
                string next = last.Status is Outcome.Interrupted or Outcome.PendingRestart ? "Review required" :
                    Calendar.Exhausted(stamp, cfg, i.Captured) ? "Failed several times in a row. It is tried again after its usual interval." :
                    stamp.Retry is { } retry ? $"Retry after {retry:u}" :
                    j == Job.RestoreHealth ? $"RestoreHealth policy: {cfg.RestoreHealthPolicy}" :
                    interval == 0 ? "Periodic execution disabled" :
                    Calendar.Due(stamp, interval, i.Captured, TimeZoneInfo.Local, cfg) ?
                        "Due for evaluation" : "Waiting for the configured interval";
                string timing = $"Last attempted {stamp.Attempt?.ToString("u") ?? "unrecorded"} · Last success {stamp.Success?.ToString("u") ?? "unrecorded"}";
                // A scan that found damage is settled once a later RestoreHealth repaired it. Showing the old finding would be wrong.
                bool repaired = j == Job.ScanHealth && last.Health == Health.Warning && last.Ended is { } scanned &&
                    state.Jobs.Values.Any(s => s.Last is { Status: Outcome.Completed or Outcome.Repaired, Health: Health.Healthy, Action.Job: Job.RestoreHealth, Ended: { } fixedAt } && fixedAt > scanned);
                var health = repaired ? Health.Healthy : last.Health;
                string detail = repaired ? "Corruption was found, then repaired." : last.Detail;
                i.Checks.Add(new(j.ToString(), last.Action.Target, health, "Maintenance record",
                    $"{last.Status} · {detail} · {timing} · {next}", last.Ended ?? i.Captured));
            }
        }
    }
    public static Summary Summarize(Inventory i, History h, Settings cfg)
    {
        var now = TimeZoneInfo.ConvertTime(i.Captured, TimeZoneInfo.Local);
        var next = now.Date + cfg.Maintenance.ToTimeSpan();
        if (next <= now.DateTime) next = next.AddDays(1);
        while (TimeZoneInfo.Local.IsInvalidTime(next)) next = next.AddMinutes(1);
        return new(i.Captured, i.Checks, h.Recent.TakeLast(200).ToList(), Install.Installed ? new DateTimeOffset(next, TimeZoneInfo.Local.GetUtcOffset(next)) : null);
    }
    public List<Result> Preview(Inventory i, History h, Request? single = null, bool force = false)
    {
        var probe = new Probe(cfg);
        return new Cycle(cfg, h, TimeProvider.System, probe, new Executor(), new SecureStore(Install.Private)).Run(i, true, single, force);
    }
    // Forgets the list of past results and the trend readings. Schedules, due dates and settings stay.
    // Windows events already reported stay remembered, or an old one would be reported again as new.
    public static bool ClearHistory()
    {
        var store = Install.OpenStore();
        using (var guard = store.Acquire())
        {
            var h = store.Load();
            h.ClearVisibleHistory(DateTimeOffset.UtcNow);
            store.Put("history.json", h);
            foreach (var file in Directory.EnumerateFiles(Install.Private, "WinSteady-*.jsonl"))
            {
                try { File.Delete(file); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            if (Install.Last() is { } published) new SecureStore(Install.Public).Put("summary.json", published with { History = [] });
        }
        return true;
    }
    public static List<Result> Maintain(bool scheduled, Request? request = null, bool force = false, Guid? cleanupRequest = null)
    {
        if (!MaintenanceCommands.Features.Automation && (!scheduled || request != null || force || cleanupRequest.HasValue))
            throw new UnauthorizedAccessException("Preview only supports scheduled observations.");
        var store = Install.OpenStore(system: scheduled);
        using var guard = store.Acquire();
        using var awake = Awake.Start();
        File.Delete(Path.Combine(Install.Public, Cleanup.ReceiptFile));
        // A Run button should show at once. Reading the PC first takes a minute or more.
        using var shown = request != null && request.Job is not (Job.DefenderScan or Job.DefenderFullScan) ? Running.Start(request.Job) : null;
        var config = store.Read<Settings>("settings.json");
        config.Validate();
        // A step left unfinished by a power cut or shutdown no longer stops maintenance. Only while a Windows repair tool
        // is still running is it left alone.
        if (!ServicingActivity.LeftBehind())
            try { if (store.Abandon(config, DateTimeOffset.UtcNow) is { } abandoned) store.Log(abandoned); }
            catch (InvalidDataException) { }
        var h = store.Load();
        if (scheduled && !Install.Synchronized(store, config))
        {
            Install.StartApply();
            return [];
        }
        var now = DateTimeOffset.UtcNow;
        // Not while the clock itself is behind, as after a flat battery: it cannot be earlier than this program.
        if (now > File.GetLastWriteTimeUtc(Install.Cli)) h.CorrectClock(now, TimeZoneInfo.Local);
        // Pause, AC-only and the blocked period apply to the automatic run. A manual Run ignores them.
        if (scheduled && Gate.Reason(config, now, TimeZoneInfo.Local, PowerState.OnBattery()) != null) return [];
        if (scheduled && h.LastCycle is { } last)
        {
            bool same = Calendar.MaintenanceDay(now, TimeZoneInfo.Local, config.Maintenance) == Calendar.MaintenanceDay(last, TimeZoneInfo.Local, config.Maintenance);
            if (last > now) return [];
            if (same)
            {
#if WINSTEADY_VALIDATED_AUTOMATION
                // Up to three more runs a day while something waits, at the task's 2-hour repeats. Not tied to the retry limit:
                // a run that only waited (Windows busy, no power) did not fail. Only what the last run held counts: a job turned off
                // since, or deferred days ago, does not bring the PC to read everything again three times a day.
                if(h.Catchups>=3 || now-last<TimeSpan.FromMinutes(30) ||
                    !h.Jobs.Values.Any(j=>j.Last is {Status:Outcome.Deferred,Ended:{} held} && held>=last || j.Retry<=now))return [];
                h.Catchups++;
#else
                return [];
#endif
            }
            else h.Catchups = 0;
        }
        bool week = h.LastRecovery is not { } recovery || Calendar.DaysSince(recovery, now, TimeZoneInfo.Local, config) >= config.WeeklyDays;
        bool month = h.LastBattery == null || Calendar.Day(now, TimeZoneInfo.Local) >= Calendar.NextMonth(Calendar.Day(h.LastBattery.Value, TimeZoneInfo.Local), h.BatteryAnchor);
        var i = new Engine(config).Read(h, week || month, month);
        // Reading the logs moved their checkpoints past these events, and every job saves the history. Keep the events
        // with it, or a PC turned off during a long job would lose them for good.
        h.Trends.AddRange(i.Checks.Where(e => e.Module is "Disk" or "SMART" or "Drivers" or "Driver" or "BugCheck" or "Storage event" or "Boot" or "Unexpected shutdown" or "Volume verification"));
        Queries.Try(i, "Restart verification", () =>
        {
            var boot = Sessions.Boot(i.Captured);
            if (boot.Elapsed != null && i.Reboot == false && !i.OfflineFor(null)) h.ConfirmBoot(i.Captured - boot.Elapsed.Value, i.Captured);
            if (boot.Elapsed != null) Offline.VerifyBootCheck(i, h, config, i.Captured - boot.Elapsed.Value);
        });
        h.RecoverySnapshot = i.Checks.Where(e => e.Module is "WinRE" or "Restore points" or "System Protection" or "VSS" or "Quick recovery" or "Battery" or "Encryption").ToList();
        if (week && i.Checks.Any(e => e.Module == "WinRE" && e.Health != Health.Unknown)) h.LastRecovery = now;
        if (month && i.Checks.Any(e => e.Module == "Battery" && e.Source == "Battery WMI"))
        {
            if (h.LastBattery == null) h.BatteryAnchor = Calendar.Day(now, TimeZoneInfo.Local).Day;
            h.LastBattery = now;
        }
        if (scheduled) Queries.Try(i, "Saved choices", () => SettingsChange.Reapply(store, h, config, i));
        IPreflight flight = new Probe(config);
#if !WINSTEADY_VALIDATED_AUTOMATION
        if (request == null) flight = new Observation(i, config);
#endif
        var results = new Cycle(config, h, TimeProvider.System, flight, new Executor(), store).Run(i, false, request, force);
        AddHistory(i, h, config);
        foreach (var r in results) store.Log(r);
        if (scheduled)
        {
            h.LastCycle = now;
            Queries.Try(i, "Notification", () => Sessions.Notify(i, h, config, results));
        }
        var holds = h.CriticalHolds(DateTimeOffset.UtcNow).ToArray();
        if (holds.Length >= 4096) throw new InvalidDataException("Review critical holds");
        h.Trends = h.Trends.Where(e => e.Observed >= now.AddDays(-config.HistoryDays))
            .OrderBy(e => e.Observed).TakeLast(4096 - holds.Length).Union(holds).OrderBy(e => e.Observed).ToList();
        store.Put("history.json", h);
        var published = Summarize(i, h, config) with { Preferences = config, Plan = new Engine(config).Preview(i, h, force: true), PlannedAt = i.Captured };
        new SecureStore(Install.Public).Put("summary.json", published.Published());
#if WINSTEADY_VALIDATED_CLEANUP && WINSTEADY_VALIDATED_AUTOMATION
        if ((scheduled || cleanupRequest.HasValue) && results.LastOrDefault(x => x.Action.Job == Job.Cleanup) is { Success: true } clean)
        {
            // Recheck after the cycle. Other jobs can take hours or introduce a restart requirement.
            var fresh = new Probe(config).Capture();
            fresh.Compare(h);
            if (Cleanup.Authorize(clean, cleanupRequest, config, fresh, h, DateTimeOffset.UtcNow) is { } receipt)
                new SecureStore(Install.Public).Put(Cleanup.ReceiptFile, receipt);
        }
#endif
        return results;
    }
}
internal sealed class Observation(Inventory inventory, Settings config) : IPreflight
{
    public Safety Inspect(Request r) => inventory.For(r, config, DateTimeOffset.UtcNow);
}

internal sealed class Executor : IExecutor
{
    public Result Execute(Request r, Settings c)
    {
        // These are compile-time release gates. No command line or JSON setting may lift them.
#if !WINSTEADY_VALIDATED_AUTOMATION
        return new(r, Outcome.Deferred, Health.Unknown, "Preview build. Windows maintenance is disabled.");
#else
        if (r.Manual && !r.Approved) return new(r, Outcome.Deferred, Health.Unknown, "Explicit approval required");
        Install.Check();
        var i = new Probe(c).Capture(patient: true);
        var permit = Policy.Decide(r, i.For(r, c, DateTimeOffset.UtcNow), c);
        if (permit.Permit != Permit.Allow) return new(r, Outcome.Deferred, Health.Unknown, permit.Reason);
        var v = i.Find(r.Target);
        using var activity = Running.Start(r.Job);
        try
        {
            switch (r.Job)
            {
                case Job.ScanHealth:
                case Job.RestoreHealth: return Dism.Execute(r, c);
                case Job.Sfc:
                    var offset = IntegrityResults.CbsStart();
                    var s = Native.RunConsole(Tool.Sfc, "/scannow");
                    return IntegrityResults.SfcWithLog(r, s, offset);
                case Job.CheckDisk when v is { Ntfs: true }:
                    if (Native.CheckDiskVolumeArgument(v.Id) is not { } target)
                        return new(r, Outcome.Deferred, Health.Unknown, "The NTFS volume GUID could not be verified.");
                    var disk = Native.RunConsole(Tool.Chkdsk, $"{target} /scan");
                    return IntegrityResults.Check(r, disk.Exit);
                case Job.Retrim when v != null && Protection.Trim(i) == true: return Protection.Retrim(r with { Target = v.Id }, v) with { Action = r };
                case Job.Defrag when v is { CanDefrag: true }: return Protection.Defrag(r with { Target = v.Id }, v) with { Action = r };
                // A stuck shadow copy service can keep System Restore from ever answering. A point takes minutes, so after an
                // hour the scheduled task stops waiting and tries again later. A point still being made is not harmed.
                case Job.RestorePoint when c.RestorePoints || r.Approved:
                    try { return Queries.Within(TimeSpan.FromHours(1), () => Recovery.CreatePoint(r)); }
                    catch (TimeoutException) { return new(r, Outcome.Failed, Health.Unknown, "Windows did not answer in time."); }
                // Superseded versions of updated components only. Without /ResetBase, installed updates can still be removed.
                case Job.ComponentCleanup:
                    var stored = Native.RunConsole(Tool.Dism, "/Online /Cleanup-Image /StartComponentCleanup /NoRestart");
                    return stored.Exit switch
                    {
                        0 => new(r, Outcome.Completed, Health.NotApplicable, "Old versions of updated Windows components were removed.", stored.Exit),
                        3010 => new(r, Outcome.PendingRestart, Health.Unknown, "Component cleanup finishes after a restart.", stored.Exit, true),
                        _ => new(r, Outcome.Failed, Health.Unknown, "Component cleanup did not finish. Review the DISM log.", stored.Exit)
                    };
                // Real-time protection is the user's choice. A scan works with it off.
                case Job.DefenderScan:
                case Job.DefenderFullScan:
                    string kind = r.Job == Job.DefenderFullScan ? "Full" : "Quick";
                    var started = DateTime.UtcNow;
                    // Ending the waiting PowerShell does not stop Defender's own scan, so a scan that never reports back frees
                    // the scheduled task after 4 hours (quick) or 24 hours (full) instead of holding it until a restart.
                    var scan = Native.RunWithin(Tool.PowerShell, TimeSpan.FromHours(r.Job == Job.DefenderFullScan ? 24 : 4), "-NoProfile", "-NonInteractive", "-Command",
                        $"$ErrorActionPreference='Stop'; $start=Get-Date; Start-MpScan -ScanType {kind}Scan; if(@(Get-MpThreatDetection | Where-Object InitialDetectionTime -ge $start).Count){{exit 3}}");
                    return DefenderScan.Classify(r, scan.Exit, DefenderScan.Read(started, DateTime.UtcNow));
                case Job.Cleanup:
#if WINSTEADY_VALIDATED_CLEANUP
                    var clean=Cleanup.Part(Category.WindowsTemp,c);
                    var logs=Cleanup.Part(Category.Logs,c);
                    var reports=Cleanup.Part(Category.ErrorReports,c);
                    // Windows owns this cache, so its own command empties it.
                    // With Delivery Optimization turned off there is no cache to clear, and its command fails. That is no problem.
                    bool sharing=Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\DoSvc","Start",null) is int start && start!=4;
                    // Emptying the cache is harmless to stop, so a stuck Delivery Optimization service gets 15 minutes.
                    int cache=sharing?Native.RunWithin(Tool.PowerShell,TimeSpan.FromMinutes(15),"-NoProfile","-NonInteractive","-Command","$ErrorActionPreference='Stop'; Delete-DeliveryOptimizationCache -Force").Exit:0;
                    return Cleanup.Summarize(r, cache, clean, reports, logs);
#else
                    return new(r, Outcome.Deferred, Health.Unknown, "Deletion disabled pending filesystem race validation.");
#endif
                default: return new(r, Outcome.Skipped, Health.Unsupported, "Review manual guidance. No verified provider for this target.");
            }
        }
        catch (UnverifiedProcessException ex)
        { return new(r, Outcome.Interrupted, Health.Unknown, ex.Message); }
        catch (Exception ex) when (Queries.Expected(ex) || ex is DllNotFoundException or EntryPointNotFoundException)
        { return new(r, Outcome.Failed, Health.Unknown, "Operation failed. Inspect Windows diagnostics before retrying.", ex.HResult); }
#endif
    }
}
