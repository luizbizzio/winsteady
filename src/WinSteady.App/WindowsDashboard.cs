using System.IO;
using System.Text.Json;
using WinSteady.Core;
using WinSteady.Windows;

namespace WinSteady.App;

internal sealed class WindowsDashboard : IDashboardBackend
{
    readonly string themeFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinSteady", "theme.txt");
    public bool Installed => Install.Installed;
    public bool Administrator => Install.Admin;
    public bool ScheduleVerified(Settings settings) => !Installed || Install.SchedulePublished(settings);
    public Result? Journal
    {
        get
        {
            if (!Installed || !Administrator || !File.Exists(Path.Combine(Install.Private, "operation.json"))) return null;
            try { return new SecureStore(Install.Private).Pending(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
            { return null; }
        }
    }
    public (bool Settings, bool Offline, bool Restart, bool Cleanup, bool Automation) Features => MaintenanceCommands.Features;
    public Running.Activity? Activity() => Running.Read();
    public bool StopScan() => Administrator && Running.StopScan();
    public Settings? PublishedSettings() => Installed && !Administrator ? Shared.Read() : null;
    public Summary? Last()
    {
        var last = Install.Last();
        // A check run in this window is kept, so closing the app does not bring back the older report.
        if (last != null && ReadCheck() is { } own && own.Created > last.Created)
            last = own.WithPublished(last);
        // A damage finding that a later repair settled is not shown, whichever report it came from.
        if (last != null) last = last with { Checks = last.Checks.Select(x => Summary.Settled(x, last.Checks)).ToList() };
        // Power settings change between reports and are quick to read, so they are always the current ones.
        if (last != null) last = PowerPlan.Refresh(last);
        // Hardware errors an administrator reviewed after this report was made.
        if (last != null) last = last with { Checks = HardwareReview.Apply(last.Checks, StorageEvents.Reviewed()) };
        // The shared file is newer than the last published report right after a change.
        return last != null && !Administrator && Shared.Read() is { } saved ? last with { Preferences = saved } : last;
    }
    static string CheckFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinSteady", "last-check.json");

    static Summary? ReadCheck()
    {
        try
        {
            var file = new FileInfo(CheckFile);
            return file.Exists && file.Length < 4 * 1024 * 1024 ? JsonSerializer.Deserialize<Summary>(File.ReadAllBytes(file.FullName), Wire.Options) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { return null; }
    }

    static void SaveCheck(Summary snapshot)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CheckFile)!);
            File.WriteAllBytes(CheckFile, JsonSerializer.SerializeToUtf8Bytes(snapshot, Wire.Options));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { }
    }

    public Summary RefreshPower(Summary summary)
    {
        return PowerPlan.Refresh(summary);
    }

    public MonitoringReading ReadMonitoring()
    {
        if (!Installed || !Administrator) return new("Requires installed administrator access");
        var (registered, enabled, next) = Install.ReadMonitoringTask();
        return new(registered ? enabled ? "Registered and enabled" : "Registered but disabled" : "Not registered", next, DateTimeOffset.Now, registered && enabled);
    }
    public int ReadTheme() => File.Exists(themeFile) && int.TryParse(File.ReadAllText(themeFile), out int theme) ? Math.Clamp(theme, 0, 2) : 0;
    readonly string setupFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinSteady", "setup-done.txt");
    public bool ReadSetupDone() => File.Exists(setupFile);
    public void SaveSetupDone()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(setupFile)!);
        File.WriteAllText(setupFile, "1");
    }
    readonly string shellFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinSteady", "shell.txt");
    public ShellPrefs ReadShell()
    {
        try
        {
            if (File.Exists(shellFile) && File.ReadAllText(shellFile).Trim().Split(',') is [var a, var b, var c, ..var rest])
                return new(a == "1", b == "1", c == "1", rest is ["1", ..], rest is not [_, "0", ..], rest is [_, _, var language, ..] ? language : Languages.Automatic,
                    rest is not [_, _, _, "0", ..], rest is [_, _, _, _, "1", ..]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return new();
    }
    // The administrator window runs as the same account, so its preferences are saved the same way.
    public void SaveShell(ShellPrefs value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(shellFile)!);
        File.WriteAllText(shellFile, $"{(value.RunAtLogon ? 1 : 0)},{(value.StartMinimized ? 1 : 0)},{(value.TrayIcon ? 1 : 0)},{(value.HintShown ? 1 : 0)},{(value.AutoUpdate ? 1 : 0)},{value.Language},{(value.CloseToTray ? 1 : 0)},{(value.StartElevated ? 1 : 0)}");
        // The Run entry belongs to the installed copy only, so portable and development runs never register themselves.
        if (!Installed || Environment.ProcessPath is not { } exe) return;
        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if (value.RunAtLogon) key.SetValue("WinSteady", $"\"{exe}\" --background");
        else key.DeleteValue("WinSteady", false);
    }
    // The appearance is a plain preference of this account, so the administrator window saves it too.
    public void SaveTheme(int theme)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(themeFile)!);
        File.WriteAllText(themeFile, theme.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
    public string Export(Summary summary, string path)
    {
        summary.Export(path);
        return "Redacted report saved.";
    }

    public (Summary Snapshot, List<Result>? Plan) Collect(bool preview, CancellationToken cancel, IProgress<(int Percent, string Stage)>? progress = null)
    {
        var previous = Last();
        if (preview && Installed && !Administrator)
        {
            if (previous?.Plan == null) throw new InvalidOperationException("No published plan");
            return (previous, previous.Plan);
        }
        var store = Installed && Administrator ? Install.OpenStore() : null;
        var cfg = store?.Read<Settings>("settings.json") ?? previous?.Preferences ?? new Settings();
        var history = store?.Load() ?? new History();
        var engine = new Engine(cfg);
        var inventory = engine.Read(history, cancel: cancel, report: progress == null ? null : (percent, stage) => progress.Report((percent, stage)));
        cancel.ThrowIfCancellationRequested();
        var snapshot = Engine.Summarize(inventory, history, cfg) with { Preferences = cfg };
        var checkedNow = store == null ? snapshot.WithPublished(previous) : snapshot;
        if (!preview) SaveCheck(checkedNow);
        if (store != null && !preview) Install.Republish(snapshot);
        return (checkedNow, preview ? engine.Preview(inventory, history, force: true) : null);
    }

    public DashboardResponse Execute(string[] args, bool preview, Func<string, bool> confirm, IProgress<string> progress)
    {
        var result = MaintenanceCommands.Execute(args, preview, confirm, progress, translate: Loc.T);
        Summary? snapshot = null;
        if (Installed && Administrator && !preview)
        {
            try
            {
                var history = Install.OpenStore().Load();
                snapshot = new Summary(DateTimeOffset.UtcNow, [], history.Recent.TakeLast(200).ToList(), null);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
        }
        return new(result.Code, DashboardModel.Results(result), result.Code == 0 ? result.Data as Settings : null, snapshot);
    }
}
