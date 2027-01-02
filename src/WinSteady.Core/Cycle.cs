namespace WinSteady.Core;

public static class Calendar
{
    public static bool AutomaticHold(Stamp s, Settings cfg, DateTimeOffset now) =>
        Exhausted(s, cfg, now) || s.Attempt > now || s.Success > now || s.Retry > now ||
        s.Last?.Status is Outcome.Interrupted or Outcome.PendingRestart;
    // After the quick retries run out, a job waits its usual interval and then gets one more try.
    // A passing problem (a busy disk, no internet) must not stop maintenance for good.
    // Disk risk, boot work and interrupted operations still hold it, through their own checks.
    // The last quick retry falls hours after the daily time. Half a day of slack keeps that from costing one more day.
    public static bool Exhausted(Stamp s, Settings cfg, DateTimeOffset now) =>
        s.Failures > cfg.RetryLimit && !(s.Attempt is { } tried && s.Last is { } last && tried <= now &&
            now - tried >= TimeSpan.FromDays(Interval(last.Action.Job, cfg) - 0.5));
    // A job with its schedule turned off still runs as a follow-up or after new evidence: those wait a week.
    static int Interval(Job j, Settings c) => Days(j, c) is > 0 and var days ? days : 7;
    static int Days(Job j, Settings c) => j switch
    {
        Job.ScanHealth => c.ScanHealthDays,
        Job.Sfc => c.SfcDays,
        Job.CheckDisk => c.CheckDiskDays,
        Job.Retrim => c.RetrimDays,
        Job.Defrag => c.DefragDays,
        Job.DefenderScan => c.DefenderScanDays,
        Job.DefenderFullScan => c.DefenderFullScanDays,
        Job.ComponentCleanup => c.ComponentCleanupDays,
        Job.Cleanup => c.CleanupDays ?? c.WeeklyDays,
        Job.RestorePoint => c.WeeklyDays,
        // RestoreHealth runs when needed, not on a fixed interval.
        _ => 7
    };
    public static DateOnly Day(DateTimeOffset t, TimeZoneInfo z) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(t, z).DateTime);
    // A maintenance day starts at the chosen maintenance time, not at midnight. The task repeats all day, and a try
    // at 01:00 belongs to the day that began at yesterday's 03:00, so it does not start a second full run.
    public static DateOnly MaintenanceDay(DateTimeOffset t, TimeZoneInfo z, TimeOnly start) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(t, z).DateTime - start.ToTimeSpan());
    // Intervals count maintenance days, not hours. A job ends minutes after the daily time, so counting hours from its end
    // would leave it a few minutes short at the same time of the day it is due, and it would wait for the next one.
    public static int DaysSince(DateTimeOffset since, DateTimeOffset now, TimeZoneInfo z, Settings c) =>
        MaintenanceDay(now, z, c.Maintenance).DayNumber - MaintenanceDay(since, z, c.Maintenance).DayNumber;
    public static DateOnly NextMonth(DateOnly previous, int anchor)
    {
        var next = previous.AddMonths(1);
        return new DateOnly(next.Year, next.Month, Math.Min(anchor, DateTime.DaysInMonth(next.Year, next.Month)));
    }
    public static bool Due(Stamp s, bool weekly, DateTimeOffset now, TimeZoneInfo zone, Settings c)
        => Due(s, weekly ? c.WeeklyDays : 1, now, zone, c);

    public static bool Due(Stamp s, int days, DateTimeOffset now, TimeZoneInfo zone, Settings c)
    {
        if (days == 0 || AutomaticHold(s, c, now)) return false;
        if (s.Last is { Status: Outcome.Inconclusive, Ended: { } observed })
            return observed <= now && DaysSince(observed, now, zone, c) >= days;
        // A failed early repair remains due once its backoff expires, even when
        // an older successful repair is still inside the seven-day interval.
        if (s.Retry.HasValue || s.Success == null) return true;
        return DaysSince(s.Success.Value, now, zone, c) >= days;
    }
}
public sealed class Cycle(Settings cfg, History state, TimeProvider clock, IPreflight probe, IExecutor executor, IJournal journal)
{
    // force: a manual "Run" of everything that is turned on, ignoring the schedule. Holds, failures and safety checks still apply.
    public List<Result> Run(Inventory inventory, bool preview = false, Request? single = null, bool force = false)
    {
        cfg.Validate();
        var results = new List<Result>();
        DateTimeOffset Now() => clock.GetUtcNow();
        bool Due(Job j, int days, string id = "machine") => force
            ? days != 0 && !Calendar.AutomaticHold(state.Get(new(j, id)), cfg, Now())
            : Calendar.Due(state.Get(new(j, id)), days, Now(), clock.LocalTimeZone, cfg);
        Result Do(Request r, string? reason = null)
        {
            var start = Now();
            var baseline = inventory.For(r, cfg, start);
            var decision = Policy.Decide(r, preview || baseline.CriticalDisk || baseline.HardwareRisk || baseline.OfflineRepair ? baseline : probe.Inspect(r), cfg);
            var running = new Result(r, Outcome.Running, Health.Unknown, "Verification pending") { Started = start };
            Result result;
            if (decision.Permit != Permit.Allow || preview)
                result = running with { Status = preview && decision.Permit == Permit.Allow ? Outcome.Skipped : Outcome.Deferred, Detail = (preview ? "Preview: " : "") + decision.Reason };
            else
            {
                journal.Begin(running);
                result = executor.Execute(r, cfg) with { Id = running.Id, Started = start };
                if (r.Job == Job.RestoreHealth && result.Status is not (Outcome.Deferred or Outcome.Skipped))
                    state.SfcOwed = start;
            }
            result = result with { Ended = Now() };
            if (reason != null) result = result with { Detail = $"{reason}. {result.Detail}" };
            results.Add(result);
            if (!preview)
            {
                state.Record(result, clock.LocalTimeZone, cfg);
                if (result.Status == Outcome.PendingRestart && r.Job == Job.CheckDisk)
                    state.Offline[r.Target] = "Offline evidence. Verify existing request or arrange manual repair.";
                journal.Commit(state);
            }
            return result;
        }
        bool RestartBarrier(Result x) => x.Reboot || x.Status is Outcome.PendingRestart or Outcome.Interrupted;
        void Follow(Result restore)
        {
            if (restore.Status == Outcome.Deferred || restore.Status == Outcome.Skipped && !preview) return;
            if (RestartBarrier(restore))
            {
                results.Add(new(new(Job.Sfc), Outcome.Deferred, Health.Unknown, "Follow-up SFC awaiting restart or reconciliation."));
                return;
            }
            if (single == null && Calendar.AutomaticHold(state.Get(new(Job.Sfc)), cfg, Now()))
            {
                results.Add(new(new(Job.Sfc), Outcome.Deferred, Health.Unknown, "Follow-up SFC requires retry review or is in backoff."));
                return;
            }
            Do(new(Job.Sfc, Manual: single != null, Approved: single?.Approved == true));
        }
        if (single != null)
        {
            // TRIM, defragmentation, cleanup, Defender scans and restore points do not depend on a restart or an offline
            // check, as in the scheduled run. The Windows and disk repairs still wait for them.
            bool independent = single.Job is Job.Retrim or Job.Defrag or Job.Cleanup or Job.DefenderScan or Job.DefenderFullScan or Job.RestorePoint;
            if (!independent && (state.Offline.Count > 0 || state.Jobs.Values.Any(x => x.Last?.Status == Outcome.PendingRestart)))
                return [new(single, Outcome.Deferred, Health.Unknown, "Offline verification or confirmed full boot required.")];
            var result = Do(single);
            if (single.Job == Job.RestoreHealth) Follow(result);
            return results;
        }
        bool stop = state.Offline.Count > 0 || state.Jobs.Values.Any(s => s.Last?.Status is Outcome.Interrupted or Outcome.PendingRestart);
        foreach (var v in inventory.Volumes.Where(x => x.Ntfs).OrderByDescending(x => x.System))
        {
            var disk = state.Get(new(Job.CheckDisk, v.Id));
            var now = Now();
            bool newError = inventory.Checks.Any(e => e.Module == "NTFS review" && e.Target == v.Id &&
                e.Observed <= now && !e.Stale(now, TimeSpan.FromDays(7)) && (disk.Attempt == null || e.Observed > disk.Attempt));
            if (stop || Calendar.AutomaticHold(disk, cfg, now) || !(newError || Due(Job.CheckDisk, cfg.CheckDiskDays, v.Id))) continue;
            var scan = Do(new(Job.CheckDisk, v.Id));
            stop = RestartBarrier(scan) || scan.Status == Outcome.Failed || !preview && scan.Health == Health.Unknown && scan.Status != Outcome.Deferred;
        }
        // A restart, offline check or interrupted step still owed holds the Windows and disk repairs. TRIM, defragmentation,
        // cleanup, Defender scans and restore points do not depend on them, so they still run.
        if (stop)
            results.Add(new(new(Job.ScanHealth), Outcome.Deferred, Health.Unknown, "Verify file system, interrupted operations or pending restart first."));
        else
        {
            var lastScan = state.Get(new(Job.ScanHealth)).Last;
            string? RepairReason() => RestoreSchedule.Reason(cfg, state, inventory, lastScan, Now(), clock.LocalTimeZone);
            string? reason = RepairReason();
            if (reason == null && Due(Job.ScanHealth, cfg.ScanHealthDays))
            {
                lastScan = Do(new(Job.ScanHealth));
                if (RestartBarrier(lastScan)) return results;
                reason = RepairReason();
            }
            bool sfcHeld = Calendar.AutomaticHold(state.Get(new(Job.Sfc)), cfg, Now());
            if (reason != null) Follow(Do(new(Job.RestoreHealth), reason));
            else if (state.SfcOwed != null)
            {
                if (!sfcHeld) Do(new(Job.Sfc));
            }
            else if (Due(Job.Sfc, cfg.SfcDays)) Do(new(Job.Sfc));
            if (results.Any(RestartBarrier)) return results;
        }
        foreach (var v in inventory.Volumes.Where(v => v.Ntfs && v.CanTrim && Due(Job.Retrim, cfg.RetrimDays, v.Id)))
            if (RestartBarrier(Do(new(Job.Retrim, v.Id)))) return results;
        foreach (var v in inventory.Volumes.Where(v => v.Ntfs && v.CanDefrag && Due(Job.Defrag, cfg.DefragDays, v.Id)))
            if (RestartBarrier(Do(new(Job.Defrag, v.Id)))) return results;
        if (Due(Job.Cleanup, cfg.CleanupDays ?? cfg.WeeklyDays) && RestartBarrier(Do(new(Job.Cleanup)))) return results;
        if (!stop && Due(Job.ComponentCleanup, cfg.ComponentCleanupDays) && RestartBarrier(Do(new(Job.ComponentCleanup)))) return results;
        // Only where Microsoft Defender is the antivirus in charge.
        bool defender = inventory.Checks.Any(e => e.Module == "Defender" && e.Health is Health.Healthy or Health.Warning);
        // A full scan covers what a quick one would, so only one of them runs.
        bool full = defender && Due(Job.DefenderFullScan, cfg.DefenderFullScanDays);
        if (defender && !full && Due(Job.DefenderScan, cfg.DefenderScanDays)) Do(new(Job.DefenderScan));
        if (results.Any(RestartBarrier)) return results;
        if (cfg.RestorePoints && Due(Job.RestorePoint, cfg.WeeklyDays) && RestartBarrier(Do(new(Job.RestorePoint)))) return results;
        // It can take hours, so it goes after everything else.
        if (full) Do(new(Job.DefenderFullScan));
        return results;
    }
}
