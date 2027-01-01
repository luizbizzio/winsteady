using System.Globalization;

namespace WinSteady.Core;

// Structured installation history only. Do not infer errors from an update title or translated text.
public sealed record UpdateAttempt(Guid Update, DateTimeOffset At, int ResultCode, int HResult);

public static class RestoreSchedule
{
    public const string Smart = "Smart", CorruptionOnly = "CorruptionOnly", ManualOnly = "ManualOnly",
        Weekly = "Weekly", Monthly = "Monthly";

    public static bool Valid(string? policy) => policy is Smart or CorruptionOnly or ManualOnly or Weekly or Monthly ||
        int.TryParse(policy, NumberStyles.None, CultureInfo.InvariantCulture, out int days) &&
        days is >= 1 and <= 90 && policy == days.ToString(CultureInfo.InvariantCulture);

    public static bool StoreError(int? code) => code is unchecked((int)0x80073712) or unchecked((int)0x800F0831);

    public static bool PeriodicDue(Settings cfg, Stamp repair, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (Calendar.AutomaticHold(repair, cfg, now)) return false;
        string policy = cfg.RestoreHealthPolicy;
        if (policy == Monthly)
        {
            if (repair.Success is not { } last || repair.Retry.HasValue) return true;
            var day = Calendar.Day(last, zone);
            return day.Year < 9999 && Calendar.Day(now, zone) >= Calendar.NextMonth(day, day.Day);
        }
        int days = policy == Weekly ? 7 : Valid(policy) && int.TryParse(policy, CultureInfo.InvariantCulture, out int n) ? n : 0;
        return Calendar.Due(repair, days, now, zone, cfg, dailyCalendar: days == 1);
    }

    public static string? Reason(Settings cfg, History history, Inventory inventory, Result? scan,
        DateTimeOffset now, TimeZoneInfo zone)
    {
        var repair = history.Get(new(Job.RestoreHealth));
        string policy = cfg.RestoreHealthPolicy;
        if (!Valid(policy) || policy == ManualOnly || Calendar.AutomaticHold(repair, cfg, now) ||
            history.ImageNonRepairable || scan?.Health == Health.Critical ||
            history.Get(new(Job.ScanHealth)).Last?.Health == Health.Critical) return null;
        // The SFC owed after a repair goes first. Once it has had its turn, whatever it found, it holds nothing that is due:
        // SFC cannot succeed on a damaged store, so each would wait for the other for good.
        if (history.SfcOwed is { } owed && !(history.Get(new(Job.Sfc)).Attempt >= owed)) return null;
        bool Fresh(DateTimeOffset at) => at <= now && now - at <= TimeSpan.FromDays(7) &&
            (repair.Success == null || at > repair.Success);
        if (scan is { Action.Job: Job.ScanHealth, Success: true, Health: Health.Warning, Ended: { } observed } && Fresh(observed))
            return "ScanHealth reported repairable corruption";
        if (PeriodicDue(cfg, repair, now, zone)) return "Scheduled RestoreHealth interval";
        if (policy != Smart) return null;
        // A repair that worked and still left files SFC cannot fix is not repeated for a week.
        if (history.SfcOwed != null && now - repair.Success < TimeSpan.FromDays(7)) return null;

        // A scan that cannot run three times in a row is a sign of damage by itself.
        var scanned = history.Get(new(Job.ScanHealth));
        if (scanned.Failures >= 3 && scanned.Last is { Status: Outcome.Failed, Ended: { } lastFailure } && (repair.Success == null || lastFailure > repair.Success))
            return "ScanHealth could not run three times in a row";

        if (scan is { Action.Job: Job.ScanHealth, Status: Outcome.Failed, Ended: { } failed } && Fresh(failed) && StoreError(scan.NativeCode))
            return "DISM reported component store corruption";
        var sfc = history.Get(new(Job.Sfc));
        if (sfc.Last is { Status: Outcome.Failed, Health: Health.Warning, UnrepairedFiles: true, Ended: { } ended } &&
            // Its latest verdict stands however old it is: with its tries used up it waits its interval, which can be longer than a week.
            ended <= now && (repair.Success == null || ended > repair.Success) && !Calendar.AutomaticHold(sfc, cfg, now))
            return "SFC confirmed files it could not repair";

        foreach (var group in inventory.UpdateAttempts.Where(x => x.Update != Guid.Empty && Fresh(x.At)).GroupBy(x => x.Update))
        {
            var resolved = group.Where(x => x.ResultCode == 2).Max(x => (DateTimeOffset?)x.At);
            if (group.Where(x => x.ResultCode == 4 && StoreError(x.HResult) && (resolved == null || x.At > resolved))
                .Select(x => x.At).Distinct().Take(2).Count() == 2)
                return "Repeated Windows Update component store failures";
        }
        return null;
    }
}
