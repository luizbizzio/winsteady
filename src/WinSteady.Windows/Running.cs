using System.Text.RegularExpressions;
using WinSteady.Core;
namespace WinSteady.Windows;

// What maintenance is doing right now, so a window can show it while a background task works.
// Written by whoever runs the action (administrator or SYSTEM), readable by everyone. Never affects the action.
public static partial class Running
{
    static readonly object Gate = new();
    static Activity? current;

    static string FilePath => Path.Combine(Install.Data, "running.json");

    internal static IDisposable Start(Job job)
    {
        // The same job started again inside a run keeps its start time, so the elapsed time does not jump back.
        lock (ChkStages) ChkStages.Clear();
        Change(a => new(job, null, DateTimeOffset.UtcNow, current?.Job == job && a.Started is { } since ? since : DateTimeOffset.UtcNow));
        // Some tools report nothing for minutes: the heartbeat shows the action is still alive.
        return new Scope(new Timer(_ => Beat(), null, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(20)));
    }

    // A finished step clears the activity; a heartbeat must not bring it back.
    static void Beat() { lock (Gate) if (current != null) Change(a => a); }

    internal static void Percent(int value)
    {
        if (value is < 0 or > 100) return;
        lock (Gate)
        {
            if (current == null || current.Percent == value) return;
            Change(a => a with { Percent = value, LastProgress = DateTimeOffset.UtcNow });
        }
    }

    // The latest "45%" or "45.0%" in a piece of tool output.
    // Chkdsk prints "N of M done; Stage: 22%; Total: 4%". Its Total is weighted badly (stage 2 sits near 9% for minutes),
    // so progress is the stage number plus the stage percent, three stages of equal weight. M changes per stage, in any language.
    static readonly List<string> ChkStages = [];
    static readonly Regex ChkLine = new(@"\d+\s+\S+\s+(\d+)\s+\S+;\s*[^:;]+:\s*(\d{1,3})%;\s*[^:;]+:\s*\d{1,3}%", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    internal static int? Parse(string output)
    {
        output = output.Replace("\0", "");
        if (ChkLine.Matches(output) is { Count: > 0 } lines)
        {
            var last = lines[^1];
            lock (ChkStages)
            {
                if (!ChkStages.Contains(last.Groups[1].Value)) ChkStages.Add(last.Groups[1].Value);
                int stage = Math.Min(ChkStages.Count, 3);
                return int.TryParse(last.Groups[2].Value, out int inStage) && inStage <= 100 ? ((stage - 1) * 100 + inStage) / 3 : null;
            }
        }
        var matches = Regex.Matches(output, @"(\d{1,3})(?:[.,]\d+)?\s?%", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        return matches.Count > 0 && int.TryParse(matches[^1].Groups[1].Value, out int n) && n <= 100 ? n : null;
    }

    static void Change(Func<Activity, Activity?> next)
    {
        lock (Gate)
        {
            var value = next(current ?? new(default, null, default));
            if (value == null) return;
            current = value with { Updated = DateTimeOffset.UtcNow };
            try { new SecureStore(Install.Data).Put("running.json", current); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    sealed class Scope(Timer heartbeat) : IDisposable
    {
        public void Dispose()
        {
            using (var stopped = new ManualResetEvent(false))
                if (heartbeat.Dispose(stopped)) stopped.WaitOne(TimeSpan.FromSeconds(5));
            lock (Gate)
            {
                current = null;
                try { File.Delete(FilePath); File.Delete(FilePath + ".last"); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    // Administrator only. Cancels the Defender scan WinSteady started, and only when the Defender log
    // shows it is the one scan running. Returns false (and changes nothing) when that is not certain.
    public static bool StopScan()
    {
        if (!Install.Installed || !Install.Admin) return false;
        if (Read() is not { Job: Job.DefenderScan or Job.DefenderFullScan } activity || activity.Started is not { } started) return false;
        int kind = activity.Job == Job.DefenderFullScan ? 2 : 1;
        Guid? Ours() => DefenderScan.Log(DateTime.UtcNow.AddDays(-1)) is { } log
            ? DefenderScan.Owned(started.UtcDateTime.AddSeconds(-2), kind, log) : null;
        if (Ours() is not { } id) return false;
        string tool = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender", "MpCmdRun.exe");
        SecureStore.CheckPath(tool);
        // Check again right before cancelling: MpCmdRun cancels whatever scan is running.
        if (Ours() != id || Read()?.Job != activity.Job) return false;
        // MpCmdRun needs the normal environment: with a cleared one it returned without cancelling.
        var cancel = new System.Diagnostics.ProcessStartInfo(tool) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, WorkingDirectory = Environment.SystemDirectory };
        cancel.ArgumentList.Add("-Scan");
        cancel.ArgumentList.Add("-Cancel");
        using var run = System.Diagnostics.Process.Start(cancel) ?? throw new InvalidOperationException();
        _ = run.StandardOutput.ReadToEndAsync();
        if (!run.WaitForExit(20000)) { try { run.Kill(true); } catch (InvalidOperationException) { } return false; }
        // The running job sees Defender's own "scan stopped" event and records the scan as cancelled.
        return run.ExitCode == 0;
    }

    public static Activity? Read()
    {
        if (!Install.Installed) return null;
        try
        {
            if (!File.Exists(FilePath)) return null;
            var value = new SecureStore(Install.Data).Read<Activity>("running.json");
            return DateTimeOffset.UtcNow - value.Updated < TimeSpan.FromSeconds(90) ? value : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { return null; }
    }
}
