using System.Security.Principal;
using System.Windows;
using WinSteady.Core;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace WinSteady.App;

// The notification-area icon: closing the window keeps WinSteady running here.
public partial class MainWindow
{
    System.Windows.Forms.NotifyIcon? tray;
    ShellPrefs shell = new();
    Drawing.Icon? trayPlain, trayAlert;
    // What the background task is doing, for the tooltip and the menu.
    string? maintenanceStep;
    bool exitRequested;
    // Started by Switch to user mode, so Start as administrator does not send it straight back.
    internal bool UserModeChosen { get; init; }

    internal static string ShowSignalName()
    {
        using var id = WindowsIdentity.GetCurrent();
#if WINSTEADY_DESIGN_PREVIEW
        return @"Local\WinSteady.DesignPreview.Gui.Show." + id.User?.Value;
#else
        return @"Local\WinSteady.Gui.Show." + id.User?.Value;
#endif
    }

    // The window that takes over from an ordinary one (Start as administrator) is shown at once: it was asked for.
    internal bool OpenedByHandoff { get; init; }
    // True while the first show hides the window again, so that is not taken for the window being opened.
#pragma warning disable CS0414 // Read only where Start as administrator exists, not in the design preview.
    bool settling;
#pragma warning restore CS0414

    // Started by hand or by Windows, with Start minimized on, the window opens in the tray. Not the first time after setup,
    // when the welcome guide needs the window, and not for the window of a mode switch or an administrator handoff.
    internal bool StartsQuietly()
    {
        bool setupDone = true;
        try { setupDone = backend.ReadSetupDone(); } catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
        return shell.StartMinimized && setupDone && !UserModeChosen && !OpenedByHandoff;
    }

    // First show of the window. Started in the background it opens in the tray instead.
    internal void ShowFirst()
    {
        ApplyTray();
        if (!StartsQuietly()) { Show(); return; }
        if (shell.TrayIcon)
        {
            // The window is shown for an instant to be created, never activated, and hidden again. That show is not an
            // opening: Start as administrator asks only when the window is opened from the tray.
            settling = true;
            try
            {
                ShowActivated = false;
                ShowInTaskbar = false;
                WindowState = WindowState.Minimized;
                Show();
                Hide();
                ShowInTaskbar = true;
                WindowState = WindowState.Normal;
                ShowActivated = true;
            }
            finally { settling = false; }
        }
        else
        {
            WindowState = WindowState.Minimized;
            Show();
        }
    }

    void InitializeShell()
    {
        try { shell = backend.ReadShell(); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
        Loc.Use(shell.Language);
        FlowDirection = Loc.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        if (Application.Current is not App) return;
        // A window that may hand over to the administrator window at once waits: that one shows its own icon,
        // and two icons would sit in the tray while it starts. ShowFirst adds it when this window stays.
        if (!(shell.StartElevated && backend.Installed && !backend.Administrator)) ApplyTray();
        // Keep the Windows startup entry in step with the saved choice, for installed copies only.
        if (backend.Installed && !DesignMode)
            try { backend.SaveShell(shell); } catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
        var signal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSignalName());
        var registered = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) => Dispatcher.BeginInvoke(RestoreFromTray), null, -1, false);
        Closed += (_, _) => { registered.Unregister(null); signal.Dispose(); DisposeTray(); };
    }

    internal void SetShell(ShellPrefs value)
    {
        bool language = value.Language != shell.Language;
        shell = value;
        if (language)
        {
            Loc.Use(value.Language);
            FlowDirection = Loc.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            LocalizeChrome();
            // Readings are put in words when they are loaded, so they are loaded again in the new language.
            try { if (!runningCommand && backend.Last() is { } last) summary = Readable.Apply(last); }
            catch (Exception ex) when (ex is System.IO.IOException or System.IO.InvalidDataException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException) { }
            Render();
        }
        try { backend.SaveShell(value); } catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
        ApplyTray();
    }

    void DisposeTray()
    {
        tray?.Dispose();
        tray = null;
        trayAlert?.Dispose();
        trayPlain?.Dispose();
        trayAlert = trayPlain = null;
    }

    internal void ApplyTray()
    {
        if (Application.Current is not App) return;
        if (!shell.TrayIcon)
        {
            DisposeTray();
            return;
        }
        if (tray != null) return;
        System.Drawing.Icon? icon = null;
        try
        {
            if (Application.GetResourceStream(new Uri("pack://application:,,,/Assets/WinSteady.ico")) is { } resource)
                using (resource.Stream) icon = new System.Drawing.Icon(resource.Stream);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UriFormatException) { }
        trayPlain = icon ?? (Drawing.Icon)Drawing.SystemIcons.Application.Clone();
        trayAlert = WithDot(trayPlain);
        tray = new Forms.NotifyIcon { Icon = trayPlain, Text = DesignMode ? Loc.T("WinSteady (Design Preview)") : "WinSteady", Visible = true };
        UpdateTrayText();
        tray.MouseClick += (_, args) => Dispatcher.BeginInvoke(args.Button == Forms.MouseButtons.Right ? ShowTrayMenu : RestoreFromTray);
        tray.BalloonTipClicked += (_, _) => Dispatcher.BeginInvoke(RestoreFromTray);
    }

    // The same icon with an amber dot, shown while something needs attention.
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool DestroyIcon(nint icon);

    internal static Drawing.Icon WithDot(Drawing.Icon plain)
    {
        using var image = new Drawing.Bitmap(32, 32);
        using (var canvas = Drawing.Graphics.FromImage(image))
        {
            canvas.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var sized = new Drawing.Icon(plain, 32, 32);
            canvas.DrawIcon(sized, new Drawing.Rectangle(0, 0, 32, 32));
            using var edge = new Drawing.SolidBrush(Drawing.Color.FromArgb(32, 32, 32));
            using var amber = new Drawing.SolidBrush(Drawing.Color.FromArgb(255, 185, 0));
            canvas.FillEllipse(edge, 16, 16, 16, 16);
            canvas.FillEllipse(amber, 18, 18, 12, 12);
        }
        var handle = image.GetHicon();
        try
        {
            using var borrowed = Drawing.Icon.FromHandle(handle);
            return (Drawing.Icon)borrowed.Clone();
        }
        finally { DestroyIcon(handle); }
    }

    DateTimeOffset? PausedUntil() => currentSettings?.PausedUntil is { } until && until > DateTimeOffset.UtcNow ? until : null;

    async void RunFromTray(DashboardAction run)
    {
        if (IsBusy) return;
        // A permission prompt needs the window behind it, or it looks like it came from nowhere.
        if (NeedsAdministrator(run)) RestoreFromTray();
        operation = null;
        await RunAction("Maintenance", run);
        if (operation is { Code: not 0 } failed) tray?.ShowBalloonTip(4000, "WinSteady", Loc.T(StatusText(failed.Code)), Forms.ToolTipIcon.None);
    }

    async void PauseFromTray(DashboardAction pause, string days)
    {
        if (IsBusy) return;
        if (NeedsAdministrator(pause)) RestoreFromTray();
        await CommitEdit("Maintenance", pause, days);
        Render();
        UpdateTrayText();
    }

    // What the tray shows on hover: the Overview in three lines.
    string TrayStatus()
    {
        if (summary == null) return Loc.T("No readings yet");
        int open = summary.Checks.Count(c => c.Health is Health.Warning or Health.Critical);
        return open == 0 ? Loc.T("Nothing needs attention") : open == 1 ? Loc.T("1 thing needs attention") : Loc.T("{0} things need attention", open);
    }

    void UpdateTrayText()
    {
        if (tray == null) return;
        bool attention = summary?.Checks.Any(c => c.Health is Health.Warning or Health.Critical) == true;
        if ((attention ? trayAlert : trayPlain) is { } wanted && !ReferenceEquals(tray.Icon, wanted)) tray.Icon = wanted;
        string text = "WinSteady\n" + (maintenanceStep ?? (checking ? Loc.T("Checking your PC…") : TrayStatus()));
        if (maintenanceStep == null && !checking && summary != null)
        {
            text += "\n" + Loc.T("Last check {0}", Presentation.Time(summary.Created));
            if (PausedUntil() is { } until) text += "\n" + Loc.T("Paused until {0}", Presentation.Time(until));
            else if (summary.Next is { } next) text += "\n" + Loc.T("Next {0}", Presentation.Time(next));
        }
        tray.Text = text.Length > 120 ? text[..120] : text;
    }

    async void CheckFromTray()
    {
        if (IsBusy) return;
        UpdateTrayText();
        await Collect(false);
        UpdateTrayText();
        tray?.ShowBalloonTip(4000, "WinSteady", TrayStatus(), System.Windows.Forms.ToolTipIcon.None);
    }

    // Said once: closing the window did not quit the app.
    void TrayHint()
    {
        if (shell.HintShown || tray == null) return;
        tray.ShowBalloonTip(5000, Loc.T("WinSteady is still running"), Loc.T("It stays in the tray. Right-click the icon to open it or exit."), System.Windows.Forms.ToolTipIcon.None);
        SetShell(shell with { HintShown = true });
    }

    void RestoreFromTray()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    void ExitFromTray()
    {
        if (IsBusy)
        {
            RestoreFromTray();
            Announce("Wait for the running task to finish before exiting.");
            return;
        }
        ExitApp();
    }

    internal void ExitApp()
    {
        exitRequested = true;
        Close();
    }
}
