using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using WinSteady.Core;
namespace WinSteady.Windows;

internal enum Tool { Sfc, Chkdsk, Reagentc, Powercfg, Fsutil, Chkntfs, Dism, PowerShell }
internal record Output(int Exit, string Text, bool Complete = true);
internal static class Native
{
    internal static readonly AsyncLocal<IProgress<string>?> ProgressSink = new();
    internal static string? CheckDiskVolumeArgument(string id)
    {
        const string prefix = @"\\?\Volume";
        if (!id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var guid = id.AsSpan(prefix.Length);
        if (guid.Length == 39 && guid[^1] == '\\') guid = guid[..^1];
        return guid.Length == 38 && Guid.TryParseExact(guid, "B", out var volume) && volume != Guid.Empty
            ? prefix + volume.ToString("B") : null;
    }

    internal static ProcessStartInfo StartInfo(Tool tool, params string[] args)
    {
        string sys = Environment.SystemDirectory;
        string file = tool == Tool.PowerShell ? Path.Combine(sys, "WindowsPowerShell", "v1.0", "powershell.exe")
            : Path.Combine(sys, tool.ToString().ToLowerInvariant() + ".exe");
        var p = new ProcessStartInfo(file)
        {
            WorkingDirectory = sys,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true
        };
        p.Environment.Clear();
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        p.Environment["SystemRoot"] = win;
        p.Environment["WINDIR"] = win;
        p.Environment["PATH"] = sys + ";" + win;
        p.Environment["TEMP"] = p.Environment["TMP"] = Path.Combine(win, "Temp");
        foreach (var arg in args) p.ArgumentList.Add(arg);
        return p;
    }
    internal static async Task<string> Drain(StreamReader reader, Action<int>? observed = null, Action<string>? text = null)
    {
        var b = new StringBuilder(); char[] buffer = new char[4096];
        int n;
        while ((n = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            observed?.Invoke(n);
            text?.Invoke(new string(buffer, 0, n));
            if (b.Length < 65536) b.Append(buffer, 0, Math.Min(n, 65536 - b.Length));
        }
        return b.ToString().Replace("\0", "");
    }
    // Unknown commands are never forcibly ended. Only these read-only invocations
    // may be stopped after a timeout, using the handle returned by Process.Start.
    internal static bool BoundedQuery(Tool tool, string[] args) => tool switch
    {
        Tool.Reagentc => args is ["/info" or "/getrecoverysettings"],
        Tool.Powercfg => args is ["/a" or "/requests"],
        Tool.Fsutil => args is ["behavior", "query", "DisableDeleteNotify"],
        Tool.Chkntfs => args is [{ Length: 2 } drive] && char.IsAsciiLetter(drive[0]) && drive[1] == ':',
        _ => false
    };

    internal static void WaitForQuery(Func<int, bool> wait, Action stop)
    {
        if (wait(30000)) return;
        try { stop(); } catch (InvalidOperationException) { } // Already exited.
        if (!wait(5000)) throw new TimeoutException("Timed-out query did not exit.");
        throw new TimeoutException("Read-only Windows query timed out.");
    }

    internal static Output Run(Tool tool, params string[] args) => Run(tool, null, args);
    // For a change that is harmless to cut short (emptying a cache). Past the limit the process is ended and the
    // result is a failure, so a stuck Windows service cannot keep the scheduled task running for good.
    internal static Output RunWithin(Tool tool, TimeSpan limit, params string[] args) => Run(tool, limit, args);
    static Output Run(Tool tool, TimeSpan? limit, string[] args)
    {
        var psi = StartInfo(tool, args);
        SecureStore.CheckPath(psi.FileName);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException();
        p.StandardInput.Close();
        long observed = 0, outputSize = 0;
        void Count(int size) => Interlocked.Add(ref observed, size);
        void CountOutput(int size) { Count(size); Interlocked.Add(ref outputSize, size); }
        void Show(string chunk) { if (Running.Parse(chunk) is { } percent) Running.Percent(percent); }
        var stdout = Drain(p.StandardOutput, CountOutput, Show); var stderr = Drain(p.StandardError, Count);
        bool modifying = !BoundedQuery(tool, args);
        if (limit is { } most)
        {
            // Progress keeps being reported as with any long step, until the limit.
            var waited = Stopwatch.StartNew();
            while (!p.WaitForExit((int)Math.Clamp((most - waited.Elapsed).TotalMilliseconds, 1, 30_000)))
            {
                if (waited.Elapsed >= most)
                {
                    try { p.Kill(entireProcessTree: true); }
                    catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                    p.WaitForExit(5000);
                    return new(-1, "", false);
                }
                Progress($"{tool} is still running ({waited.Elapsed.TotalMinutes:F1} min elapsed, {Interlocked.Read(ref observed)} output characters observed).");
            }
        }
        else if (modifying)
            ObserveUntilExit(p.WaitForExit, elapsed =>
                Progress($"{tool} is still running ({elapsed.TotalMinutes:F1} min elapsed, {Interlocked.Read(ref observed)} output characters observed)."));
        else WaitForQuery(p.WaitForExit, p.Kill);
        if (!Task.WaitAll([stdout, stderr], TimeSpan.FromSeconds(5)))
        {
            if (!modifying) throw new TimeoutException("Read-only Windows output did not close.");
            return new(p.ExitCode, "", false);
        }
        if (outputSize > 65536) return new(p.ExitCode, "", false);
        return new(p.ExitCode, stdout.Result);
    }

    // Live progress for tools that hold back piped output. Falls back to a pipe.
    internal static Output RunConsole(Tool tool, string arguments)
    {
        string file = Path.Combine(Environment.SystemDirectory, tool.ToString().ToLowerInvariant() + ".exe");
        SecureStore.CheckPath(file);
        return PseudoConsole.Run(file, arguments, chunk => { if (Running.Parse(chunk) is { } percent) Running.Percent(percent); },
                elapsed => Progress($"{tool} is still running ({elapsed.TotalMinutes:F1} min elapsed)."))
            ?? Run(tool, arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    internal static void ObserveUntilExit(Func<int, bool> wait, Action<TimeSpan> report, int intervalMs = 30_000)
    {
        var elapsed = Stopwatch.StartNew();
        while (!wait(intervalMs)) report(elapsed.Elapsed);
    }

    internal static void Progress(string message)
    {
        try
        {
            if (ProgressSink.Value is { } sink) sink.Report(message);
            else Console.Error.WriteLine(message);
        }
        catch (IOException) { /* A closed output stream must not interrupt maintenance. */ }
    }
}
internal static partial class Dism
{
    [LibraryImport("DismApi.dll")] private static partial int DismInitialize(int level, nint log, nint scratch);
    [LibraryImport("DismApi.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int DismOpenSession(string image, nint windows, nint drive, out uint session);
    [LibraryImport("DismApi.dll")] private static partial int DismCheckImageHealth(uint session, int scan, nint cancel, nint callback, nint user, out int state);
    [LibraryImport("DismApi.dll")] private static partial int DismRestoreImageHealth(uint session, nint paths, uint count, int limit, nint cancel, nint callback, nint user);
    [LibraryImport("DismApi.dll")] private static partial int DismCloseSession(uint session);
    [LibraryImport("DismApi.dll")] private static partial int DismShutdown();
    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static void Advance(uint done, uint total, nint user)
    {
        // Nothing may escape into native code.
        try { if (total > 0) Running.Percent((int)Math.Min(100, done * 100UL / total)); }
        catch (Exception) { }
    }
    private static unsafe nint ProgressCallback => (nint)(delegate* unmanaged[Stdcall]<uint, uint, nint, void>)&Advance;
    // DISM works, but it found no copy of the files to put back: not in Windows Update, or its download was refused or blocked.
    internal static bool SourceMissing(int code) =>
        unchecked((uint)code) is 0x800F081F or 0x800F0906 or 0x800F0907 or 0x800F0915 or 0x800F0954;
    internal static Result Execute(Request r, Settings cfg)
    {
        const string log = @"Logs\DISM\dism.log";
        Result Failure(int code) => new(r, code is 3010 or unchecked((int)0x80070BC2) ? Outcome.PendingRestart : Outcome.Failed,
            Health.Unknown, SourceMissing(code) ? "Windows could not find the files it needs for this repair. Install all Windows updates, restart the PC and try again."
                : "DISM did not verify completion. Review the servicing log.", code, code is 3010 or unchecked((int)0x80070BC2), log);
        var elapsed = Stopwatch.StartNew();
        using var heartbeat = new Timer(_ => Native.Progress(
            $"DISM {r.Job} is still running ({elapsed.Elapsed.TotalMinutes:F1} min elapsed). Review the DISM log for progress."),
            null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
        int hr = DismInitialize(1, 0, 0);
        if (hr != 0) return Failure(hr);
        try
        {
            hr = DismOpenSession("DISM_{53BFAE52-B167-4E2F-A258-0A37B57FF845}", 0, 0, out uint session);
            if (hr != 0) return Failure(hr);
            try
            {
                // A quick check before the repair tells us whether Windows already knew the image was damaged.
                int before = -1;
                if (r.Job == Job.RestoreHealth && DismCheckImageHealth(session, 0, 0, 0, 0, out int known) == 0) before = known;
                if (r.Job == Job.RestoreHealth)
                {
                    hr = DismRestoreImageHealth(session, 0, 0, cfg.AllowWindowsUpdateSource ? 0 : 1, 0, ProgressCallback, 0);
                    if (hr != 0) return Failure(hr);
                }
                hr = DismCheckImageHealth(session, r.Job == Job.ScanHealth ? 1 : 0, 0, r.Job == Job.ScanHealth ? ProgressCallback : 0, 0, out int state);
                if (hr != 0) return Failure(hr);
                if (r.Job == Job.RestoreHealth && before == 1 && state == 0)
                    return new(r, Outcome.Repaired, Health.Healthy, "Corrupt Windows components were found and repaired.", hr, false, log);
                return new(r, state == 0 || state is 1 or 2 && r.Job == Job.ScanHealth ? Outcome.Completed : Outcome.Failed,
                    state switch { 0 => Health.Healthy, 1 => Health.Warning, 2 => Health.Critical, _ => Health.Unknown },
                    state switch { 0 => "No corruption reported", 1 => "Repairable corruption", 2 => "Non-repairable image. Review recovery options.", _ => "Unknown image state" }, hr, false, log);
            }
            finally { DismCloseSession(session); }
        }
        finally { DismShutdown(); }
    }
}
public static class IntegrityResults
{
    internal static long CbsStart()
    {
        try { return new FileInfo(CbsPath).Length; }
        catch (Exception e) when (Queries.Expected(e)) { return -1; }
    }
    static string CbsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Logs", "CBS", "CBS.log");
    internal static Result SfcWithLog(Request r, Output output, long offset)
    {
        var result = Sfc(r, output.Exit, output.Complete ? output.Text : "");
        if (offset < 0 || !output.Complete) return result;
        try
        {
            using var file = new FileStream(CbsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length <= offset || file.Length - offset > 8 * 1024 * 1024) return result;
            file.Position = offset;
            using var reader = new StreamReader(file);
            List<string> lines = [];
            while (reader.ReadLine() is { } line)
                if (line.Contains("[SR]", StringComparison.Ordinal)) lines.Add(line);
            return FromCbs(result, output.Exit, output.Text, lines);
        }
        catch (Exception e) when (Queries.Expected(e)) { return result; }
    }
    // SFC prints its verdict in the language of Windows, but CBS.log is always English.
    // On a Windows in another language, a clean CBS record stands in for the clean line SFC printed.
    internal static Result FromCbs(Result result, int exit, string text, IReadOnlyList<string> lines)
    {
        int repaired = 0, unresolved = 0, verified = 0, finished = 0, pending = 0;
        foreach (var line in lines)
        {
            if (line.Contains("Cannot repair", StringComparison.OrdinalIgnoreCase)) unresolved++;
            if (line.Contains("Repairing corrupted", StringComparison.OrdinalIgnoreCase)) repaired++;
            if (line.TrimEnd().EndsWith("[SR] Verify complete", StringComparison.Ordinal)) verified++;
            if (line.TrimEnd().EndsWith("[SR] Repair complete", StringComparison.Ordinal)) finished++;
            if (System.Text.RegularExpressions.Regex.Match(line, @"\[SR\] Repairing (\d+) components") is { Success: true } m && m.Groups[1].Value != "0") pending++;
        }
        bool english = text.Contains("Windows Resource Protection", StringComparison.OrdinalIgnoreCase);
        if (unresolved + repaired == 0 && pending == 0 && !english && exit == 0 && result.Status == Outcome.Inconclusive &&
            verified > 0 && verified == finished)
            return result with { Status = Outcome.Completed, Health = Health.Healthy, Detail = "Windows Resource Protection reported no integrity violations." };
        if (unresolved + repaired == 0) return result;
        // The same for a repair: with every corrupt file fixed and nothing left, it counts as repaired, as in English.
        if (unresolved == 0 && !english && exit is 0 or 1 && result.Status == Outcome.Inconclusive && verified > 0 && verified == finished)
            result = result with { Status = Outcome.Repaired, Health = Health.Healthy };
        if (result.Status == Outcome.Repaired && unresolved == 0)
            return result with { Detail = repaired > 0
                ? $"Corrupt system files were found and {repaired} {(repaired == 1 ? "was" : "were")} repaired. The next automatic check confirms they stay clean."
                : result.Detail };
        return result with
        {
            Status = unresolved > 0 || result.Status == Outcome.Failed ? Outcome.Failed : Outcome.Inconclusive,
            Health = unresolved > 0 || result.UnrepairedFiles ? Health.Warning : Health.Unknown,
            Detail = $"CBS records during SFC: {repaired} repair attempts, {unresolved} unresolved indications. Verify final result before another repair."
        };
    }
    public static Result Check(Request r, int code) => code switch
    {
        0 => new(r, Outcome.Completed, Health.Healthy, "No NTFS errors reported", code),
        1 => new(r, Outcome.Repaired, Health.Warning, "NTFS reported corrections. Review the scan event.", code),
        // 2 is housekeeping (unused index entries or security descriptors), done or left for a full check. No errors.
        // Calling it a failure would stop the rest of maintenance and spend the retry budget on a healthy disk.
        2 => new(r, Outcome.Completed, Health.Healthy, "No NTFS errors reported. Minor housekeeping is left for a later full check.", code),
        _ => new(r, Outcome.Failed, Health.Unknown, "Inconclusive NTFS result. Check Chkdsk and Wininit records before any offline repair.", code)
    };
    public static Result Sfc(Request r, int code, string text)
    {
        const string log = @"Logs\CBS\CBS.log";
        var lines = text.Split(['\r', '\n'], StringSplitOptions.TrimEntries);
        if (lines.Any(line => line.Equals(
            "Windows Resource Protection found corrupt files but was unable to fix some of them.", StringComparison.OrdinalIgnoreCase)))
            return new Result(r, Outcome.Failed, Health.Warning, "SFC reported unrepaired protected files.", code, false, log)
                { UnrepairedFiles = true };
        if (text.Contains("unable to fix", StringComparison.OrdinalIgnoreCase))
            return new(r, Outcome.Failed, Health.Warning, "Unresolved protected files. Inspect current CBS entries.", code, false, log);
        // Corrupt files were found and fixed: this is the result that shows the check was worth running.
        bool repaired = lines.Any(l => l.TrimEnd('.').Equals("Windows Resource Protection found corrupt files and successfully repaired them", StringComparison.OrdinalIgnoreCase));
        bool clean = lines.Any(l => l.Equals("Windows Resource Protection did not find any integrity violations.", StringComparison.OrdinalIgnoreCase));
        if (code is 0 or 1 && repaired && !clean)
            return new(r, Outcome.Repaired, Health.Healthy, "Corrupt system files were found and repaired. The next automatic check confirms they stay clean.", code, false, log);
        if (code == 0 && clean && !repaired)
            return new(r, Outcome.Completed, Health.Healthy, "Windows Resource Protection reported no integrity violations.", code, false, log);
        return new(r, code == 0 ? Outcome.Inconclusive : Outcome.Failed, Health.Unknown,
            "Check operation-scoped CBS evidence. The exit code alone cannot establish file integrity.", code, false, log);
    }
}
