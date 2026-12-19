using System.Diagnostics;

namespace WinSteady.Windows;

internal static class ServicingActivity
{
    // Maintenance tools only run while they are working.
    static readonly string[] Tools = ["dism", "sfc", "chkdsk", "chkntfs", "defrag", "setuphost"];
    // These stay open and idle for minutes after any servicing, including our own scan, so only real work counts.
    static readonly string[] Hosts = ["dismhost", "TiWorker", "TrustedInstaller", "MoUsoCoreWorker", "msiexec"];
    static readonly TimeSpan Sample = TimeSpan.FromSeconds(3);

    internal static bool Working(TimeSpan before, TimeSpan after) => after - before > TimeSpan.FromMilliseconds(150);

    internal static bool Busy()
    {
        foreach (string name in Tools)
        {
            var running = Process.GetProcessesByName(name);
            foreach (var p in running) p.Dispose();
            if (running.Length > 0) return true;
        }
        var hosts = Hosts.SelectMany(Process.GetProcessesByName).ToArray();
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
