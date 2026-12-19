namespace WinSteady.Core;

// Decides whether the automatic run may start now. A manual Run never asks.
public static class Gate
{
    public static string? Reason(Settings cfg, DateTimeOffset now, TimeZoneInfo zone, bool onBattery)
    {
        if (!cfg.Automatic) return "Automatic maintenance is off";
        if (cfg.PausedUntil is { } until && until > now) return "Paused";
        if (cfg.OnlyOnAc && onBattery) return "Running on battery";
        if (cfg.BlockWindow && Inside(cfg.BlockedStart, cfg.BlockedEnd, TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime))) return "Inside the blocked period";
        return null;
    }

    // The daily task tries at the maintenance time and again every 2 hours until the next day's (see Tasks.cs).
    public static readonly int[] AttemptHours = [0, 2, 4, 6, 8, 10, 12, 14, 16, 18, 20, 22];
    // True when the blocked period covers every try of the day, so the automatic run would never happen.
    public static bool BlocksEveryAttempt(Settings cfg) =>
        cfg.BlockWindow && AttemptHours.All(h => Inside(cfg.BlockedStart, cfg.BlockedEnd, cfg.Maintenance.AddHours(h)));

    // The period may cross midnight.
    public static bool Inside(TimeOnly start, TimeOnly end, TimeOnly time) => start < end ? time >= start && time < end : time >= start || time < end;
}
