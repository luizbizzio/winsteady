using System.Diagnostics;

namespace WinSteady.Windows;

internal static class ServicingActivity
{
    // Repair and disk tools only run while they are working. One running holds every job: they would compete for the disk.
    static readonly string[] Tools = ["dism", "sfc", "chkdsk", "chkntfs", "defrag"];
    // Windows Update and feature-update setup. These hold only what touches servicing (see Policy.Decide).
    static readonly string[] Setup = ["setuphost"];
    // These stay open and idle for minutes after any servicing, including our own scan, so only real work counts.
    static readonly string[] Hosts = ["dismhost", "TiWorker", "TrustedInstaller", "MoUsoCoreWorker", "msiexec"];
    static readonly TimeSpan Sample = TimeSpan.FromSeconds(3);

    internal static bool Working(TimeSpan before, TimeSpan after) => after - before > TimeSpan.FromMilliseconds(150);

    internal static bool Busy() => ToolRunning() || Updating();
    static bool Any(string[] names)
    {
        foreach (string name in names)
        {
            var running = Process.GetProcessesByName(name);
            foreach (var p in running) p.Dispose();
            if (running.Length > 0) return true;
        }
        return false;
    }
    internal static bool ToolRunning() => Any(Tools);
    internal static bool Updating() => Any(Setup) || Working(Hosts);
    // A step cut off with WinSteady gone may have left its tool behind: the command-line tools, or DISM's host when the
    // repair ran through the DISM API. Windows Update's own workers do not count, or an update would hold this for hours.
    internal static bool LeftBehind() => ToolRunning() || Working(["dismhost"]);
    static bool Working(string[] names)
    {
        var hosts = names.SelectMany(Process.GetProcessesByName).ToArray();
        try
        {
            if (hosts.Length == 0) return false;
            var before = hosts.Select(p => p.TotalProcessorTime).ToArray();
            Thread.Sleep(Sample);
            return hosts.Select((p, n) => { p.Refresh(); return !p.HasExited && Working(before[n], p.TotalProcessorTime); }).ToArray().Any(x => x);
        }
        // A process that cannot be measured counts as busy.
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return true; }
        finally { foreach (var p in hosts) p.Dispose(); }
    }

    // Gives the previous step time to wind down instead of postponing everything that follows it.
    internal static void WaitUntilQuiet(TimeSpan limit)
    {
        var waited = Stopwatch.StartNew();
        while (waited.Elapsed < limit && Busy()) Thread.Sleep(TimeSpan.FromSeconds(20));
    }
}
