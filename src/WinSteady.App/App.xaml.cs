using System.Windows;

namespace WinSteady.App;

public partial class App : Application
{
    GuiLease? lease;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // An unexpected error must leave a trace instead of closing the app without a word.
        DispatcherUnhandledException += (_, args) => { Report("Unexpected error", args.Exception); args.Handled = true; };
        TaskScheduler.UnobservedTaskException += (_, args) => { Report("Background task error", args.Exception); args.SetObserved(); };
#if !WINSTEADY_DESIGN_PREVIEW
        // Builds up to 1.0.19 kept a tray log here. Nothing writes it any more.
        try { System.IO.File.Delete(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinSteady", "tray-log.txt")); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
#endif
        try
        {
            lease = GuiLease.ForCurrentUser();
#if !WINSTEADY_DESIGN_PREVIEW
            if (e.Args.Length != 0 && e.Args is not (["--background"] or ["--user-mode"]))
            {
                await AcceptElevation(e.Args);
                return;
            }
#else
            await Task.CompletedTask;
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            if (e.Args.Length != 0 && e.Args is not ["--background"] || new System.Security.Principal.WindowsPrincipal(identity)
                .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator)) { Shutdown(1); return; }
#endif
            if (!lease.TryEnter())
            {
                // Already running, possibly hidden in the tray: bring that window forward instead.
                if (EventWaitHandle.TryOpenExisting(global::WinSteady.App.MainWindow.ShowSignalName(), out var running)) { running.Set(); running.Dispose(); }
                Shutdown();
                return;
            }
            var window = new MainWindow { BackgroundStart = e.Args is ["--background"], UserModeChosen = e.Args is ["--user-mode"] };
#if !WINSTEADY_DESIGN_PREVIEW
            MainWindow = window;
            window.Closed += (_, _) => Shutdown();
            if (await window.ElevateAtStart(this)) return;
            if (!window.IsVisible) window.ShowFirst(); else window.ApplyTray();
#else
            ShowDashboard(window);
#endif
        }
        catch (Exception ex)
        {
            Report("WinSteady could not start", ex);
            MessageBox.Show(Loc.T("WinSteady could not start (0x{0:X8}). Details are in error-log.txt in %LOCALAPPDATA%\\WinSteady.", ex.HResult), "WinSteady", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    // Last 60 lines at most, in the user's own folder.
    static void Report(string what, Exception ex)
    {
        try
        {
            string folder = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinSteady");
            System.IO.Directory.CreateDirectory(folder);
            string file = System.IO.Path.Combine(folder, "error-log.txt");
            var lines = System.IO.File.Exists(file) ? System.IO.File.ReadAllLines(file).TakeLast(60).ToList() : [];
            lines.Add($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {what}: {ex.GetType().Name} 0x{ex.HResult:X8} {ex.Message} | {ex.StackTrace?.Replace("\r\n", " | ").Replace("\n", " | ")}");
            System.IO.File.WriteAllLines(file, lines.TakeLast(60));
        }
        catch (Exception logging) when (logging is System.IO.IOException or UnauthorizedAccessException) { }
    }

    void ShowDashboard(MainWindow window)
    {
        MainWindow = window;
        window.Closed += (_, _) => Shutdown();
        window.ShowFirst();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        lease?.Dispose();
        base.OnExit(e);
    }
}
