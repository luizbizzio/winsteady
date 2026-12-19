namespace WinSteady.Core;

public static class Calendar
{
    public static bool AutomaticHold(Stamp s, Settings cfg, DateTimeOffset now) =>
        s.Failures > cfg.RetryLimit || s.Attempt > now || s.Success > now || s.Retry > now ||
        s.Last?.Status is Outcome.Interrupted or Outcome.PendingRestart;
    public static DateOnly Day(DateTimeOffset t, TimeZoneInfo z) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(t, z).DateTime);
    public static DateOnly NextMonth(DateOnly previous, int anchor)
    {
        var next = previous.AddMonths(1);
        return new DateOnly(next.Year, next.Month, Math.Min(anchor, DateTime.DaysInMonth(next.Year, next.Month)));
    }
    public static bool Due(Stamp s, bool weekly, DateTimeOffset now, TimeZoneInfo zone, Settings c)
        => Due(s, weekly ? c.WeeklyDays : 1, now, zone, c, dailyCalendar: !weekly);

    public static bool Due(Stamp s, int days, DateTimeOffset now, TimeZoneInfo zone, Settings c, bool dailyCalendar = false)
    {
        if (days == 0 || AutomaticHold(s, c, now)) return false;
        if (s.Last is { Status: Outcome.Inconclusive, Ended: { } observed })
            return observed <= now && (dailyCalendar ? Day(observed, zone) < Day(now, zone) : now - observed >= TimeSpan.FromDays(days));
        // A failed early repair remains due once its backoff expires, even when
        // an older successful repair is still inside the seven-day interval.
        if (s.Retry.HasValue || s.Success == null) return true;
        return dailyCalendar ? s.Day < Day(now, zone) : now - s.Success.Value >= TimeSpan.FromDays(days);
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
            : Calendar.Due(state.Get(new(j, id)), days, Now(), clock.LocalTimeZone, cfg, dailyCalendar: days == 1);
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
            if (state.Offline.Count > 0 || state.Jobs.Values.Any(x => x.Last?.Status == Outcome.PendingRestart))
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
        if (stop)
        {
            results.Add(new(new(Job.ScanHealth), Outcome.Deferred, Health.Unknown, "Verify file system, interrupted operations or pending restart first."));
            return results;
        }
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
        if (state.SfcOwed != null)
        {
            if (!sfcHeld) Do(new(Job.Sfc));
        }
        else if (reason != null) Follow(Do(new(Job.RestoreHealth), reason));
        else if (Due(Job.Sfc, cfg.SfcDays)) Do(new(Job.Sfc));
        if (results.Any(RestartBarrier)) return results;
        foreach (var v in inventory.Volumes.Where(v => v.Ntfs && v.CanTrim && Due(Job.Retrim, cfg.RetrimDays, v.Id)))
            if (RestartBarrier(Do(new(Job.Retrim, v.Id)))) return results;
        foreach (var v in inventory.Volumes.Where(v => v.Ntfs && v.CanDefrag && Due(Job.Defrag, cfg.DefragDays, v.Id)))
            if (RestartBarrier(Do(new(Job.Defrag, v.Id)))) return results;
        if (Due(Job.Cleanup, cfg.CleanupDays ?? cfg.WeeklyDays) && RestartBarrier(Do(new(Job.Cleanup)))) return results;
        if (Due(Job.ComponentCleanup, cfg.ComponentCleanupDays) && RestartBarrier(Do(new(Job.ComponentCleanup)))) return results;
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
