using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

public static class LabConsole
{
    const uint ExtendedStartupInfoPresent = 0x00080000;
    const int UseStandardHandles = 0x100;
    const int PseudoConsoleAttribute = 0x00020016;
    const uint WaitTimeout = 258;
    const uint WaitForever = uint.MaxValue;
    [StructLayout(LayoutKind.Sequential)] struct Coord { public short X, Y; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct StartupInfo
    {
        public int Size;
        public string Reserved, Desktop, Title;
        public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public short Show, ReservedSize;
        public IntPtr ReservedBytes, Input, Output, Error;
    }
    [StructLayout(LayoutKind.Sequential)] struct StartupEx { public StartupInfo Info; public IntPtr Attributes; }
    [StructLayout(LayoutKind.Sequential)] struct ProcessInfo { public IntPtr Process, Thread; public uint Id, ThreadId; }

    [DllImport("kernel32", SetLastError = true)]
    static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, IntPtr security, uint size);
    [DllImport("kernel32")]
    static extern int CreatePseudoConsole(Coord size, SafeFileHandle input, SafeFileHandle output, int flags, out IntPtr console);
    [DllImport("kernel32")] static extern void ClosePseudoConsole(IntPtr console);
    [DllImport("kernel32", SetLastError = true)]
    static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
    [DllImport("kernel32", SetLastError = true)]
    static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr key, IntPtr value, IntPtr size, IntPtr previous, IntPtr returned);
    [DllImport("kernel32")] static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcess(string app, StringBuilder command, IntPtr processSecurity, IntPtr threadSecurity,
        bool inherit, uint flags, IntPtr env, string directory, ref StartupEx startup, out ProcessInfo process);
    [DllImport("kernel32", SetLastError = true)] static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32", SetLastError = true)] static extern bool GetExitCodeProcess(IntPtr process, out int exit);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr handle);

    public sealed class Result
    {
        public int ExitCode { get; set; }
        public bool Approved { get; set; }
        public string Output { get; set; }
    }

    // Arguments are fixed by the guest scenario. Keep both streams attached to the console.
    public static Result Run(string executable, string arguments, string expectedPrompt)
    {
        SafeFileHandle inputRead = null, inputWrite = null, outputRead = null, outputWrite = null;
        IntPtr console = IntPtr.Zero, size = IntPtr.Zero, attributes = IntPtr.Zero;
        bool initialized = false;
        ProcessInfo process = new ProcessInfo();
        Task reader = null;
        var transcript = new StringBuilder();
        var promptSeen = new ManualResetEventSlim();
        try
        {
            Check(CreatePipe(out inputRead, out inputWrite, IntPtr.Zero, 0));
            Check(CreatePipe(out outputRead, out outputWrite, IntPtr.Zero, 0));
            Marshal.ThrowExceptionForHR(CreatePseudoConsole(new Coord { X = 240, Y = 40 }, inputRead, outputWrite, 0, out console));
            inputRead.Dispose();
            outputWrite.Dispose();
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
            attributes = Marshal.AllocHGlobal(size);
            Check(InitializeProcThreadAttributeList(attributes, 1, 0, ref size));
            initialized = true;
            Check(UpdateProcThreadAttribute(attributes, 0, new IntPtr(PseudoConsoleAttribute), console, new IntPtr(IntPtr.Size), IntPtr.Zero, IntPtr.Zero));
            var startup = new StartupEx { Attributes = attributes };
            startup.Info.Size = Marshal.SizeOf(typeof(StartupEx));
            // Null standard handles prevent the controller's redirected handles from leaking into the child.
            startup.Info.Flags = UseStandardHandles;
            reader = Task.Factory.StartNew(() =>
            {
                using (var stream = new FileStream(outputRead, FileAccess.Read))
                using (var text = new StreamReader(stream, Encoding.UTF8))
                {
                    var buffer = new char[2048];
                    for (int count; (count = text.Read(buffer, 0, buffer.Length)) != 0;)
                    {
                        lock (transcript)
                        {
                            transcript.Append(buffer, 0, count);
                            if (transcript.Length > 32768) transcript.Remove(0, transcript.Length - 32768);
                            if (transcript.ToString().Contains(expectedPrompt)) promptSeen.Set();
                        }
                    }
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            var command = new StringBuilder("\"" + executable + "\" " + arguments);
            Check(CreateProcess(executable, command, IntPtr.Zero, IntPtr.Zero, false, ExtendedStartupInfoPresent, IntPtr.Zero,
                Path.GetDirectoryName(executable), ref startup, out process));
            bool approved = false;
            var deadline = DateTime.UtcNow.AddMinutes(3);
            while (true)
            {
                uint wait = WaitForSingleObject(process.Process, 100);
                if (wait == 0) break;
                if (wait != WaitTimeout) throw new Win32Exception();
                if (!approved && promptSeen.IsSet)
                {
                    byte[] answer = Encoding.ASCII.GetBytes("APPROVE\r");
                    using (var input = new FileStream(inputWrite, FileAccess.Write))
                    {
                        input.Write(answer, 0, answer.Length);
                        input.Flush();
                        approved = true;
                        // Keep the side open while maintenance runs.
                        uint completed = WaitForSingleObject(process.Process, WaitForever);
                        Check(completed == 0);
                    }
                    break;
                }
                if (DateTime.UtcNow >= deadline)
                {
                    // Closing input cancels a pending prompt. Never terminate started maintenance.
                    inputWrite.Dispose();
                    Check(WaitForSingleObject(process.Process, WaitForever) == 0);
                    break;
                }
            }
            int exit;
            Check(GetExitCodeProcess(process.Process, out exit));
            ClosePseudoConsole(console);
            console = IntPtr.Zero;
            reader.GetAwaiter().GetResult();
            return new Result { ExitCode = exit, Approved = approved, Output = transcript.ToString() };
        }
        finally
        {
            if (inputWrite != null) inputWrite.Dispose();
            if (console != IntPtr.Zero) ClosePseudoConsole(console);
            if (reader != null) reader.Wait();
            if (process.Thread != IntPtr.Zero) CloseHandle(process.Thread);
            if (process.Process != IntPtr.Zero) CloseHandle(process.Process);
            if (initialized) DeleteProcThreadAttributeList(attributes);
            if (attributes != IntPtr.Zero) Marshal.FreeHGlobal(attributes);
            if (inputRead != null) inputRead.Dispose();
            if (outputRead != null) outputRead.Dispose();
            if (outputWrite != null) outputWrite.Dispose();
            promptSeen.Dispose();
        }
    }

    static void Check(bool success)
    {
        if (!success) throw new Win32Exception();
    }
}
