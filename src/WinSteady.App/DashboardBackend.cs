using WinSteady.Core;

namespace WinSteady.App;

internal record DashboardResponse(int Code, Row[] Rows, Settings? Settings = null, Summary? Snapshot = null);
internal record MonitoringReading(string State, DateTimeOffset? Next = null, DateTimeOffset? VerifiedAt = null, bool? Enabled = null);

internal interface IDashboardBackend
{
    bool Installed { get; }
    bool Administrator { get; }
    (bool Settings, bool Offline, bool Restart, bool Cleanup, bool Automation) Features { get; }
    Summary? Last();
    Settings? PublishedSettings() => null;
    bool ScheduleVerified(Settings settings) => true;
    Result? Journal => null;
    WinSteady.Windows.Running.Activity? Activity() => null;
    bool StopScan() => false;
    // The power readings again, after a power change.
    Summary RefreshPower(Summary summary) => summary;
    MonitoringReading ReadMonitoring() => new("Registration not verified");
    (Summary Snapshot, List<Result>? Plan) Collect(bool preview, CancellationToken cancel, IProgress<(int Percent, string Stage)>? progress = null);
    DashboardResponse Execute(string[] args, bool preview, Func<string, bool> confirm, IProgress<string> progress);
    int ReadTheme();
    void SaveTheme(int theme);
    bool ReadSetupDone() => true;
    void SaveSetupDone() { }
    ShellPrefs ReadShell() => new();
    void SaveShell(ShellPrefs value) { }
    string Version => Updater.CurrentVersion();
    Task<UpdateOffer?> CheckForUpdate(CancellationToken cancel) => Updater.CheckAsync(Updater.CurrentVersion(), cancel);
    Task<PreparedUpdate> PrepareUpdate(UpdateOffer offer, IProgress<string> progress, CancellationToken cancel) => Updater.PrepareAsync(offer, progress, cancel);
    void InstallUpdate(PreparedUpdate update) => Updater.Restart(update);
    string Export(Summary summary, string path);
}

// How the app behaves around the Windows shell: starting with Windows, starting in the tray, and the tray icon itself.
internal sealed record ShellPrefs(bool RunAtLogon = true, bool StartMinimized = true, bool TrayIcon = true, bool HintShown = false, bool AutoUpdate = true, string Language = "auto", bool CloseToTray = true, bool StartElevated = false);
