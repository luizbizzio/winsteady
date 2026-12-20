using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using WinSteady.Windows;

namespace WinSteady.App;

internal record NavigationState(string Page, int Theme, double Left, double Top, double Width, double Height, bool Maximized, int ActionIndex = -1, int Section = 0)
{
    internal bool HasValidBounds => double.IsFinite(Left) && double.IsFinite(Top) && double.IsFinite(Width) && double.IsFinite(Height)
        && Width is >= 100 and <= 20000 && Height is >= 100 and <= 20000;
}

internal static class GuiHandoff
{
    internal const int Limit = 4096;
    internal const byte Ready = 1, Transfer = 2, Shown = 3, Finish = 4;

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int pid);

    internal static void VerifyPeer(PipeStream pipe, bool server, int expected)
    {
        bool found = server ? GetNamedPipeClientProcessId(pipe.SafePipeHandle, out int pid) : GetNamedPipeServerProcessId(pipe.SafePipeHandle, out pid);
        if (!found || pid != expected) throw new UnauthorizedAccessException("Unexpected dashboard handoff peer.");
    }

    internal static async Task Expect(PipeStream pipe, byte expected, CancellationToken token)
    {
        byte[] bytes = new byte[1];
        await pipe.ReadExactlyAsync(bytes, token);
        if (bytes[0] != expected) throw new InvalidDataException("Unexpected dashboard handoff state.");
    }

    internal static async Task<NavigationState> ReadState(PipeStream pipe, CancellationToken token)
    {
        byte[] length = new byte[4];
        await pipe.ReadExactlyAsync(length, token);
        int size = BitConverter.ToInt32(length);
        if (size is < 1 or > Limit) throw new InvalidDataException("Invalid dashboard handoff size.");
        byte[] bytes = new byte[size];
        await pipe.ReadExactlyAsync(bytes, token);
        return Decode(bytes);
    }

    internal static async Task TransferWindow(PipeStream pipe, Action relinquish, Action hide, CancellationToken token)
    {
        await Expect(pipe, Ready, token);
        relinquish();
        await pipe.WriteAsync(new byte[] { Transfer }, token);
        await Expect(pipe, Shown, token);
        hide();
        await pipe.WriteAsync(new byte[] { Finish }, token);
    }

    internal static NavigationState Decode(byte[] bytes)
    {
        var state = JsonSerializer.Deserialize<NavigationState>(bytes, new JsonSerializerOptions
        { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow });
        if (state == null || state.Page == null || !DashboardModel.Sections.ContainsKey(state.Page) ||
            state.Theme is < 0 or > 2 || !state.HasValidBounds || state.ActionIndex < -1 || state.Section is < 0 or > 3 || state.Section != 0 && state.Page != "Maintenance" ||
            state.ActionIndex >= DashboardModel.Actions(state.Page, true, (true, true, true, true, true)).Length)
            throw new InvalidDataException("Invalid navigation state.");
        return state;
    }
}

public partial class App
{
    // The administrator window gives way to an ordinary one started by the desktop shell.
    internal void LeaveAdministrator(MainWindow window)
    {
        if (!Install.Installed || !Install.Admin || lease == null) throw new UnauthorizedAccessException();
        lease.ReleaseOwnership();
        try { UserMode.Start(); }
        catch
        {
            lease.TryOwn();
            throw;
        }
        window.CloseForHandoff();
    }

    internal async Task Elevate(MainWindow window, NavigationState state)
    {
        if (!Install.Installed || Install.Admin || lease == null || !lease.Reserve()) throw new UnauthorizedAccessException();
        bool transferred = false;
        bool released = false;
        try
        {
            string path = Environment.ProcessPath ?? throw new InvalidOperationException();
            Install.Trusted(path);
            using var identity = WindowsIdentity.GetCurrent();
            var user = identity.User ?? throw new UnauthorizedAccessException();
            var acl = new PipeSecurity();
            acl.SetAccessRuleProtection(true, false);
            acl.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
            string name = "WinSteady.Gui." + Guid.NewGuid().ToString("N");
            using var pipe = NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 0, 0, acl);
            var start = new ProcessStartInfo(path) { UseShellExecute = true, Verb = "runas", WorkingDirectory = Path.GetDirectoryName(path)! };
            start.ArgumentList.Add("--gui-handoff");
            start.ArgumentList.Add(name);
            start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            using var successor = await Task.Run(() => Process.Start(start) ?? throw new InvalidOperationException());
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            // A successor that dies during startup never connects. Give up at once instead of waiting out the timeout.
            var connected = pipe.WaitForConnectionAsync(wait.Token);
            if (await Task.WhenAny(connected, successor.WaitForExitAsync(wait.Token)) != connected && successor.HasExited)
                throw new InvalidOperationException("The administrator dashboard closed during startup.");
            await connected;
            GuiHandoff.VerifyPeer(pipe, true, successor.Id);
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(state);
            await pipe.WriteAsync(BitConverter.GetBytes(data.Length), wait.Token);
            await pipe.WriteAsync(data, wait.Token);
            await GuiHandoff.TransferWindow(pipe, () => { lease.ReleaseOwnership(); released = true; }, window.Hide, wait.Token);
            transferred = true;
            window.CloseForHandoff();
        }
        finally
        {
            if (!transferred && released)
            {
                // Closing the pipe aborts the disabled child's startup. An ordinary token cannot terminate an elevated child.
                if (!window.IsVisible) window.Show();
                window.Activate();
                if (!lease.TryOwn())
                {
                    window.ShowElevationRecovery();
                    do { await Task.Delay(150); } while (!lease.TryOwn());
                }
            }
            if (!transferred) lease.ReleaseReservation();
        }
    }

    async Task AcceptElevation(string[] args)
    {
        if (args is not ["--gui-handoff", var name, var parentText] || !name.StartsWith("WinSteady.Gui.", StringComparison.Ordinal) ||
            !Guid.TryParseExact(name["WinSteady.Gui.".Length..], "N", out _) || !int.TryParse(parentText, out int parentId) || parentId <= 0)
            throw new UnauthorizedAccessException();
        Install.Check();
        using var parent = Process.GetProcessById(parentId);
        using var current = Process.GetCurrentProcess();
        if (parent.SessionId != current.SessionId || !string.Equals(parent.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Unexpected dashboard parent.");
        using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        await pipe.ConnectAsync(wait.Token);
        GuiHandoff.VerifyPeer(pipe, false, parentId);
        using var identity = WindowsIdentity.GetCurrent();
        if (!Equals(pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier)), identity.User))
            throw new UnauthorizedAccessException("Elevation requires the same Windows account.");
        var state = await GuiHandoff.ReadState(pipe, wait.Token);
        var window = new MainWindow { IsEnabled = false, Opacity = 0, ShowActivated = false, ShowInTaskbar = false, OpenedByHandoff = true };
        window.RestoreNavigation(state);
        try
        {
            ShowDashboard(window);
            await pipe.WriteAsync(new byte[] { GuiHandoff.Ready }, wait.Token);
            await GuiHandoff.Expect(pipe, GuiHandoff.Transfer, wait.Token);
            if (lease?.TryOwn() != true) throw new InvalidOperationException("Dashboard handoff did not transfer ownership.");
            await pipe.WriteAsync(new byte[] { GuiHandoff.Shown }, wait.Token);
            await GuiHandoff.Expect(pipe, GuiHandoff.Finish, wait.Token);
            window.ShowInTaskbar = true;
            window.IsEnabled = true;
            window.Opacity = 1;
            window.Activate();
            window.RestoreActionFocus();
        }
        catch { window.ExitApp(); throw; }
    }
}
