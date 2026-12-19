using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace WinSteady.App;

// The tray menu, drawn like the rest of the app: rounded, themed, same font and icons.
public partial class MainWindow
{
    Window? trayMenu;
    System.Windows.Threading.DispatcherTimer? trayWatch;

    [StructLayout(LayoutKind.Sequential)] struct CursorPoint { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out CursorPoint point);
    [StructLayout(LayoutKind.Sequential)] struct ScreenRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MonitorInfo { public int Size; public ScreenRect Monitor, Work; public int Flags; }
    [DllImport("user32.dll")] static extern nint MonitorFromPoint(CursorPoint point, int flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint window, out ScreenRect rect);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll")] static extern nint SetWindowLongPtr(nint window, int index, nint value);
    delegate nint HookProc(int code, nint wParam, nint lParam);
    [DllImport("user32.dll", SetLastError = true)] static extern nint SetWindowsHookEx(int id, HookProc proc, nint module, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern nint GetModuleHandle(string? name);
    [StructLayout(LayoutKind.Sequential)] struct MouseHook { public int X, Y; public uint Data, Flags, Time; public nint Extra; }

    void ShowTrayMenu()
    {
        if (trayMenu != null) { trayMenu.Close(); }
        Brush Pick(string key, Brush fallback) => Resources[key] as Brush ?? fallback;
        Brush panel = Pick("Panel", SystemColors.WindowBrush), ink = Pick("Ink", SystemColors.WindowTextBrush),
            muted = Pick("Muted", SystemColors.GrayTextBrush), line = Pick("Line", SystemColors.ActiveBorderBrush),
            hover = Pick("Hover", SystemColors.HighlightBrush), accent = Pick("AccentText", SystemColors.HighlightBrush);
        var font = new FontFamily("Segoe UI Variable Text, Segoe UI");
        var icons = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        var list = new StackPanel { Margin = new Thickness(4) };
        var menu = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, Topmost = true, SizeToContent = SizeToContent.WidthAndHeight, FontFamily = font, FontSize = 13,
            ShowActivated = false, Opacity = 0, Title = "WinSteady menu",
            FlowDirection = Loc.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            Content = new Border
            {
                Margin = new Thickness(12), Background = panel, BorderBrush = line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                MinWidth = 240, Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Opacity = 0.25, Direction = 270 },
                Child = list
            }
        };
        trayMenu = menu;
        bool closing = false;
        System.Windows.Threading.DispatcherTimer? watch = null;
        void Close(string why = "item")
        {
            if (closing) return;
            closing = true;
            watch?.Stop();
            menu.Close();
            if (trayMenu == menu) trayMenu = null;
        }

        void Item(string glyph, string text, Action? click, bool strong = false)
        {
            text = Loc.T(text);
            var label = new TextBlock { Text = text, Foreground = click == null ? muted : ink, VerticalAlignment = VerticalAlignment.Center,
                FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal };
            var icon = new TextBlock { Text = glyph, FontFamily = icons, FontSize = 15, Width = 28, Foreground = click == null ? muted : accent, VerticalAlignment = VerticalAlignment.Center };
            var row = new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 8, 14, 8), Background = Brushes.Transparent,
                Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, label } } };
            System.Windows.Automation.AutomationProperties.SetName(row, text);
            if (click != null)
            {
                row.Cursor = Cursors.Hand;
                row.MouseEnter += (_, _) => row.Background = hover;
                row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
                row.MouseLeftButtonUp += (_, _) => { Close(); Dispatcher.BeginInvoke(click); };
            }
            list.Children.Add(row);
        }
        void Separator() => list.Children.Add(new Border { Height = 1, Background = line, Margin = new Thickness(6, 4, 6, 4) });

        // Status first, like the tooltip: what WinSteady is doing, or what it found.
        var status = new StackPanel { Margin = new Thickness(10, 8, 10, 6) };
        status.Children.Add(new TextBlock { Text = "WinSteady", FontWeight = FontWeights.SemiBold, Foreground = ink });
        status.Children.Add(new TextBlock { Text = maintenanceStep ?? (checking ? Loc.T("Checking your PC…") : TrayStatus()), Foreground = muted, FontSize = 12, Margin = new Thickness(0, 2, 0, 0) });
        if (PausedUntil() is { } until) status.Children.Add(new TextBlock { Text = Loc.T("Paused until {0}", Presentation.Time(until)), Foreground = muted, FontSize = 12 });
        list.Children.Add(status);
        Separator();
        Item("\uE8A7", "Open WinSteady", RestoreFromTray, strong: true);
        Item("\uE72C", checking ? "Checking…" : "Check now", checking ? null : CheckFromTray);
        var actions = backend.Installed ? PageActions("Maintenance") : [];
        if (actions.FirstOrDefault(a => a.Arguments is ["run"]) is { } run)
            // In user mode the tray offers what the window offers: these stay visible but cannot be clicked.
            Item("\uE768", "Run maintenance now", IsBusy || maintenanceStep != null || NeedsAdministrator(run) ? null : () => RunFromTray(run));
        if (actions.FirstOrDefault(a => a.Preference == "PauseDays") is { } pause)
        {
            bool paused = PausedUntil() != null;
            Item(paused ? "\uE768" : "\uE769", paused ? "Unpause" : "Pause for 1 day", IsBusy || NeedsAdministrator(pause) ? null : () => PauseFromTray(pause, paused ? "0" : "1"));
        }
        if (pendingUpdate is { } update)
            Item("\uE896", Loc.T("Install update {0}", update.Version), () => { RestoreFromTray(); SelectPage("About"); });
        Separator();
        Item("\uE7E8", "Exit", ExitFromTray);

        // The menu closes on a click outside it, on Escape, or on Alt or the Windows key.
        // In screen pixels, so it holds on every monitor whatever its scale.
        bool Inside(int x, int y)
        {
            var handle = new System.Windows.Interop.WindowInteropHelper(menu).Handle;
            if (handle == 0 || !GetWindowRect(handle, out var r)) return false;
            // The rim around the card is only shadow.
            int rim = (int)Math.Round(12 * GetDpiForWindow(handle) / 96.0);
            return x >= r.Left + rim && x <= r.Right - rim && y >= r.Top + rim && y <= r.Bottom - rim;
        }
        // A real click comes through a mouse hook, which also says whether the click was sent by a program rather than a
        // button. The state of the buttons alone was seen "down" while nobody pressed one.
        nint hook = 0;
        HookProc? hookProc = null;
        hookProc = (code, wParam, lParam) =>
        {
            if (code >= 0 && wParam is 0x201 or 0x204 or 0x207 or 0x20B)
            {
                var info = Marshal.PtrToStructure<MouseHook>(lParam);
                if (!Inside(info.X, info.Y))
                {
                    if ((info.Flags & 3) == 0) Dispatcher.BeginInvoke(() => Close("press outside"));
                }
            }
            return CallNextHookEx(hook, code, wParam, lParam);
        };
        hook = SetWindowsHookEx(14, hookProc, GetModuleHandle(null), 0);
        menu.Closed += (_, _) => { if (hook != 0) { UnhookWindowsHookEx(hook); hook = 0; } GC.KeepAlive(hookProc); };
        watch = trayWatch = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        watch.Tick += (_, _) =>
        {
            if ((GetAsyncKeyState(0x12) & 0x8000) != 0 || (GetAsyncKeyState(0x5B) & 0x8000) != 0 || (GetAsyncKeyState(0x5C) & 0x8000) != 0) Close("alt or win key");
            // The menu never takes the focus, so Escape is read here.
            if ((GetAsyncKeyState(0x1B) & 0x8000) != 0) Close("escape");
        };
        watch.Start();
        menu.KeyDown += (_, e) => { if (e.Key == Key.Escape) Close("escape"); };
        menu.Loaded += (_, _) =>
        {
            // Open above and to the left of the pointer, inside the work area of the monitor the pointer is on.
            // Moving there first lets the menu take that monitor's scale; it is placed once its size is final.
            GetCursorPos(out var cursor);
            var handle = new System.Windows.Interop.WindowInteropHelper(menu).Handle;
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(MonitorFromPoint(cursor, 2), ref info)) { menu.Opacity = 1; return; }
            const uint place = 0x0001 | 0x0004 | 0x0010; // SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE
            SetWindowPos(handle, 0, info.Work.Left, info.Work.Top, 0, 0, place);
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
            {
                if (!GetWindowRect(handle, out var r)) return;
                int width = r.Right - r.Left, height = r.Bottom - r.Top;
                int rim = (int)Math.Round(12 * GetDpiForWindow(handle) / 96.0);
                var work = info.Work;
                int x = Math.Clamp(cursor.X - width + rim, work.Left, Math.Max(work.Left, work.Right - width));
                int y = Math.Clamp(cursor.Y - height + rim, work.Top, Math.Max(work.Top, work.Bottom - height));
                SetWindowPos(handle, 0, x, y, 0, 0, place);
                menu.Opacity = 1;
            });
        };
        // The menu must not take the focus: the hidden-icons flyout of the taskbar closes as soon as it loses it,
        // and the menu was opened from that flyout. Clicks on the menu still work without activating it.
        menu.SourceInitialized += (_, _) =>
        {
            var handle = new System.Windows.Interop.WindowInteropHelper(menu).Handle;
            SetWindowLongPtr(handle, -20, GetWindowLongPtr(handle, -20) | 0x08000000 | 0x80);
        };
        menu.Closed += (_, _) => watch?.Stop();
        menu.Left = -10000;
        menu.Top = -10000;
        menu.Show();
    }
}
