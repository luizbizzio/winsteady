using System.Globalization;
namespace WinSteady.Core;

public static class SettingsEditor
{
    // Every preference the window edits.
    public static readonly string[] Keys =
    [
        "Maintenance", "WeeklyDays", "RestoreHealthPolicy", "ScanHealthDays", "SfcDays", "CheckDiskDays", "RetrimDays", "DefenderScanDays",
        "DefenderFullScanDays", "DefragDays", "ComponentCleanupDays", "CleanupDays", "TempDays", "ErrorDays", "LogDays", "HistoryDays",
        "WarningGiB", "CriticalGiB", "WarningPercent", "CriticalPercent", "RetryLimit", "RestartDays", "WindowStart", "WindowEnd",
        "IdleMinutes", "CountdownMinutes", "MaxCpuPercent", "HibernateMinutes", "HibernateBatteryMinutes", "PauseDays", "OnlyOnAc",
        "Automatic", "BlockWindow", "BlockedStart", "BlockedEnd", "RestorePoints", "NotifySuccess", "AllowWindowsUpdateSource"
    ];

    public static Settings Change(Settings c, string key, string text)
    {
        int Number() => int.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);
        TimeOnly Time() => TimeOnly.ParseExact(text, "HH:mm", CultureInfo.InvariantCulture);
        Settings next = key switch
        {
            "Maintenance" => c with { Maintenance = Time() },
            // Cleanup used to follow this value. Pin it first so changing the restore point frequency leaves cleanup alone.
            "WeeklyDays" => c with { WeeklyDays = Number(), CleanupDays = c.CleanupDays ?? c.WeeklyDays },
            "RestoreHealthPolicy" => c with { RestoreHealthPolicy = text },
            "ScanHealthDays" => c with { ScanHealthDays = Number() },
            "SfcDays" => c with { SfcDays = Number() },
            "CheckDiskDays" => c with { CheckDiskDays = Number() },
            "RetrimDays" => c with { RetrimDays = Number() },
            "DefenderScanDays" => c with { DefenderScanDays = Number() },
            "DefenderFullScanDays" => c with { DefenderFullScanDays = Number() },
            "DefragDays" => c with { DefragDays = Number() },
            "ComponentCleanupDays" => c with { ComponentCleanupDays = Number() },
            "CleanupDays" => c with { CleanupDays = Number() },
            "TempDays" => c with { TempDays = Number() },
            "ErrorDays" => c with { ErrorDays = Number() },
            "LogDays" => c with { LogDays = Number() },
            "HistoryDays" => c with { HistoryDays = Number() },
            "WarningGiB" => c with { WarningGiB = Number() },
            "CriticalGiB" => c with { CriticalGiB = Number() },
            "WarningPercent" => c with { WarningPercent = Number() },
            "CriticalPercent" => c with { CriticalPercent = Number() },
            "RetryLimit" => c with { RetryLimit = Number() },
            "RestartDays" => c with { RestartDays = Number() },
            "WindowStart" => c with { WindowStart = Time() },
            "WindowEnd" => c with { WindowEnd = Time() },
            "IdleMinutes" => c with { IdleMinutes = Number() },
            "CountdownMinutes" => c with { CountdownMinutes = Number() },
            "MaxCpuPercent" => c with { MaxCpuPercent = Number() },
            "HibernateMinutes" => c with { HibernateMinutes = Number() },
            "HibernateBatteryMinutes" => c with { HibernateBatteryMinutes = Number() },
            // A pause is given in days, or in hours with an "h" ("4h"): 1 to 72 hours, 1 to 90 days.
            "PauseDays" => c with { PausedUntil = text == "0" ? null : text.EndsWith('h')
                ? DateTimeOffset.UtcNow.AddHours(int.Parse(text[..^1], NumberStyles.None, CultureInfo.InvariantCulture) is var hours and >= 1 and <= 72 ? hours
                    : throw new ArgumentException("Value is outside the supported configuration.", nameof(text)))
                : DateTimeOffset.UtcNow.AddDays(Number() is var days and >= 1 and <= 90 ? days
                    : throw new ArgumentException("Value is outside the supported configuration.", nameof(text))) },
            "OnlyOnAc" => c with { OnlyOnAc = bool.Parse(text) },
            "Automatic" => c with { Automatic = bool.Parse(text) },
            "BlockWindow" => c with { BlockWindow = bool.Parse(text) },
            "BlockedStart" => c with { BlockedStart = Time() },
            "BlockedEnd" => c with { BlockedEnd = Time() },
            "RestorePoints" => c with { RestorePoints = bool.Parse(text) },
            "NotifySuccess" => c with { NotifySuccess = bool.Parse(text) },
            "AllowWindowsUpdateSource" => c with { AllowWindowsUpdateSource = bool.Parse(text) },
            _ => throw new ArgumentException()
        };
        try { next.Validate(); }
        catch (InvalidDataException ex)
        {
            throw new ArgumentException("Value is outside the supported configuration.", nameof(text), ex);
        }
        return next;
    }
}
