using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
namespace WinSteady.Windows;

internal sealed class UnverifiedProcessException(string message) : IOException(message);

// Runs a Windows tool inside a pseudo console. Tools such as SFC hold back their output in 4 KB blocks when it goes
// to a pipe, so progress arrives as 0, 26, 53, 80 %. In a console they write every step, as they do in a terminal.
internal static partial class PseudoConsole
{
    internal static bool ProcessExited(int waitCode) => waitCode switch
    {
        0 => true, 258 => false,
        _ => throw new UnverifiedProcessException("Lost the native process wait handle. Verify the operation before retrying.")
    };

    [StructLayout(LayoutKind.Sequential)] struct Coord { public short X, Y; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct StartupInfo
    {
        public int cb; public nint Reserved, Desktop, Title; public int X, Y, XSize, YSize, XCount, YCount, Fill, Flags;
        public short ShowWindow, Reserved2; public nint Reserved3, Input, Output, Error;
    }
    [StructLayout(LayoutKind.Sequential)] struct StartupInfoEx { public StartupInfo Info; public nint Attributes; }
    [StructLayout(LayoutKind.Sequential)] struct ProcessInfo { public nint Process, Thread; public int ProcessId, ThreadId; }

    [DllImport("kernel32.dll", SetLastError = true)] static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, nint security, int size);
    [DllImport("kernel32.dll")] static extern int CreatePseudoConsole(Coord size, SafeFileHandle input, SafeFileHandle output, int flags, out nint console);
    [DllImport("kernel32.dll")] static extern void ClosePseudoConsole(nint console);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool InitializeProcThreadAttributeList(nint list, int count, int flags, ref nint size);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool UpdateProcThreadAttribute(nint list, int flags, nint attribute, nint value, nint size, nint previous, nint returned);
    [DllImport("kernel32.dll")] static extern void DeleteProcThreadAttributeList(nint list);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcessW(string? application, StringBuilder command, nint processSecurity, nint threadSecurity, bool inherit,
        int flags, string environment, string directory, ref StartupInfoEx startup, out ProcessInfo info);
    [DllImport("kernel32.dll")] static extern int WaitForSingleObject(nint handle, int milliseconds);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(nint process, out int code);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);

    const int ExtendedStartup = 0x00080000, UnicodeEnvironment = 0x00000400;
    static readonly nint ConsoleAttribute = 0x00020016;

    // Cursor moves become line breaks, every other control sequence goes, so the text reads like the piped output.
    [GeneratedRegex(@"\x1b\[[0-9;?]*[Hf]|\x1b\[[0-9;?]*[ABCDGJKmhlXt]|\x1b\][^\x07]*\x07|\x1b[=>]")]
    private static partial Regex Control();
    internal static string Plain(string text) => Control().Replace(text, m => m.Value.EndsWith('H') || m.Value.EndsWith('f') ? "\n" : "");

    // Null when a pseudo console cannot be made; the caller then uses an ordinary pipe.
    internal static Output? Run(string file, string arguments, Action<string> text, Action<TimeSpan> waiting)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return null;
        if (!CreatePipe(out var inRead, out var inWrite, 0, 0)) return null;
        if (!CreatePipe(out var outRead, out var outWrite, 0, 0)) { inRead.Dispose(); inWrite.Dispose(); return null; }
        nint console = 0, list = 0;
        var info = default(ProcessInfo);
        try
        {
            // Wide enough that no line of tool output wraps.
            if (CreatePseudoConsole(new Coord { X = 500, Y = 50 }, inRead, outWrite, 0, out console) != 0) return null;
            inRead.Dispose(); outWrite.Dispose();
            nint size = 0;
            InitializeProcThreadAttributeList(0, 1, 0, ref size);
            list = Marshal.AllocHGlobal(size);
            if (!InitializeProcThreadAttributeList(list, 1, 0, ref size)) return null;
            if (!UpdateProcThreadAttribute(list, 0, ConsoleAttribute, console, nint.Size, 0, 0)) return null;
            var startup = new StartupInfoEx { Attributes = list };
            startup.Info.cb = Marshal.SizeOf<StartupInfoEx>();
            string sys = Environment.SystemDirectory, win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            // The same small environment as Native.StartInfo.
            string environment = $"PATH={sys};{win}\0SystemRoot={win}\0TEMP={win}\\Temp\0TMP={win}\\Temp\0WINDIR={win}\0\0";
            var command = new StringBuilder($"\"{file}\" {arguments}");
            if (!CreateProcessW(file, command, 0, 0, false, ExtendedStartup | UnicodeEnvironment, environment, sys, ref startup, out info)) return null;
            var all = new StringBuilder();
            bool truncated = false;
            var reader = Task.Run(() =>
            {
                using var stream = new FileStream(outRead, FileAccess.Read, 1);
                var decoder = Encoding.UTF8.GetDecoder();
                var bytes = new byte[4096]; var chars = new char[4097];
                int n;
                try
                {
                    while ((n = stream.Read(bytes, 0, bytes.Length)) > 0)
                    {
                        string chunk = Plain(new string(chars, 0, decoder.GetChars(bytes, 0, n, chars, 0)));
                        // Progress display must never stop the tool output from being read.
                        try { text(chunk); } catch (Exception) { }
                        if (all.Length + chunk.Length > 65536) truncated = true;
                        if (!truncated) all.Append(chunk);
                    }
                }
                catch (IOException) { }
            });
            Native.ObserveUntilExit(ms => ProcessExited(WaitForSingleObject(info.Process, ms)), waiting);
            if (!GetExitCodeProcess(info.Process, out int code))
                throw new UnverifiedProcessException("Could not verify the native process exit code.");
            // Closing the console ends the output, so the reader stops.
            ClosePseudoConsole(console); console = 0;
            bool complete = reader.Wait(TimeSpan.FromSeconds(5)) && !truncated;
            return new(code, complete ? all.ToString() : "", complete);
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException) { return null; }
        finally
        {
            if (console != 0) ClosePseudoConsole(console);
            if (list != 0) { DeleteProcThreadAttributeList(list); Marshal.FreeHGlobal(list); }
            if (info.Process != 0) CloseHandle(info.Process);
            if (info.Thread != 0) CloseHandle(info.Thread);
            inRead.Dispose(); inWrite.Dispose(); outWrite.Dispose();
            if (info.Process == 0) outRead.Dispose(); // The reader takes ownership only after CreateProcess.
        }
    }
}
