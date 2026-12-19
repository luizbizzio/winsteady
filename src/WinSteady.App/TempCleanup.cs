using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using WinSteady.Windows;

namespace WinSteady.App;

// The user's own temporary folder is cleaned here, by the app as that user, on the cleanup routine's schedule.
// The administrator task cannot do it safely: it would delete inside a folder the user can redirect with links.
public partial class MainWindow
{
    internal sealed record TempCleaned(DateTimeOffset At, int Files, long Bytes);
    static string TempRecord => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinSteady", "temp-cleanup.json");
    bool cleaningTemp;

    internal static TempCleaned? LastTempCleanup()
    {
        try { return File.Exists(TempRecord) ? JsonSerializer.Deserialize<TempCleaned>(File.ReadAllText(TempRecord)) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    void StartTempCleanup()
    {
        if (DesignMode || !backend.Installed || backend.Administrator || !backend.Features.Cleanup || !backend.Features.Automation) return;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        timer.Tick += async (_, _) => await CleanTemp();
        Closed += (_, _) => timer.Stop();
        timer.Start();
    }

    async Task CleanTemp()
    {
        if (cleaningTemp || IsBusy) return;
        cleaningTemp = true;
        try
        {
            var swept = await Task.Run(() => Cleanup.UserTemp(null, LastTempCleanup()?.At));
            if (swept == null) return;
            Directory.CreateDirectory(Path.GetDirectoryName(TempRecord)!);
            File.WriteAllText(TempRecord, JsonSerializer.Serialize(new TempCleaned(DateTimeOffset.UtcNow, (int)swept.Removed, swept.Reclaimed ?? 0)));
            if (refreshEditors.TryGetValue("history-Cleanup", out var refresh)) refresh(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or System.ComponentModel.Win32Exception) { }
        finally { cleaningTemp = false; }
    }
}
