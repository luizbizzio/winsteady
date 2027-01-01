using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using WinSteady.Core;

namespace WinSteady.App;

public partial class MainWindow : Window
{
    readonly IDashboardBackend backend;
    Summary? summary;
    Settings? currentSettings;
    IReadOnlyList<Result>? plan;
    IReadOnlyList<Result>? operationHistory;
    DateTimeOffset? planAt;
    OperationView? operation;
    (string Label, int Code)? unverifiedIntegrityAttempt;
    MonitoringReading monitoring = new("Schedule not checked");
    CancellationTokenSource? active;
    bool runningCommand;
    bool elevating = false;
    bool protectedSettingsLoaded;
    int theme;
    int focusedAction = -1;
    int historyFilter;
    bool showAllHistory;
    int renderedPalette = -1;
    Color renderedAccent;
    bool syncingNavigation;
    string healthPage = "Windows integrity";
    bool inRender;
    readonly Dictionary<string, Action<bool>> refreshEditors = [];
    readonly Dictionary<string, string> drafts = [];
    readonly Dictionary<int, Button> actionButtons = [];
    string Page { get; set; } = "Overview";
    internal bool IsBusy => active != null || runningCommand || elevating;
    internal IReadOnlyList<Evidence> AssessmentChecks => summary?.Checks ?? [];
    internal Settings? VisibleSettings => currentSettings;
    ComboBox? themePicker;
    bool checking;
    string[] resolved = [];
    int checkPercent;
    string checkStage = "";
    TextBlock? heroPercent, heroStage;
    ProgressBar? heroBar;
    sealed record OperationView(string Page, string Title, int Code, Row[] Rows);

#if WINSTEADY_DESIGN_PREVIEW
    static readonly bool DesignMode = true;
    // The keyboard outline on a switch should not stay behind after a mouse click.
    static MainWindow() => EventManager.RegisterClassHandler(typeof(CheckBox), UIElement.PreviewMouseLeftButtonUpEvent,
        new System.Windows.Input.MouseButtonEventHandler((sender, _) => ((CheckBox)sender).Dispatcher.BeginInvoke(() => System.Windows.Input.Keyboard.ClearFocus(), DispatcherPriority.Input)));

    public MainWindow() : this(new DesignDashboard()) { }
#else
    static readonly bool DesignMode = false;
    public MainWindow() : this(new WindowsDashboard()) { }
#endif

    internal MainWindow(IDashboardBackend backend)
    {
        this.backend = backend;
        InitializeComponent();
        theme = 0;
        try { theme = backend.ReadTheme(); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
        ApplyTheme();
        // The language is needed before anything is put in words, readings included.
        try { Loc.Use(backend.ReadShell().Language); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
        // The strip only appears when there is something to do: ask for administrator, or note a read-only portable copy.
        ModeLabel.Text = Loc.T("Portable copy · read only");
        // The installed app always says which mode it runs in, at the foot of the rail. Only a portable copy keeps the strip.
        AdministratorButton.Visibility = backend.Installed && !DesignMode ? Visibility.Visible : Visibility.Collapsed;
        AdministratorIcon.Text = backend.Administrator ? "\uE83D" : "\uE77B";
        TopBar.Visibility = DesignMode || backend.Installed ? Visibility.Collapsed : Visibility.Visible;
        if (backend.Administrator && backend.Installed && !DesignMode) Title = Loc.T("WinSteady · Administrator");
        try { summary = backend.Last() is { } last ? Readable.Apply(last) : null; }
        catch (Exception ex) when (ex is System.IO.IOException or System.IO.InvalidDataException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException) { }
        currentSettings = summary?.Preferences ?? backend.PublishedSettings();
        InitializeDesignControls();
        Pages.ItemsSource = Presentation.Navigation.Where(page => page.Name is not ("Settings" or "About"));
        SettingsNavigation.ItemsSource = Presentation.Navigation.Where(page => page.Name is "Settings" or "About");
        SelectPage("Overview");
        InitializeShell();
        LocalizeChrome();
        StartTempCleanup();
        Closing += (_, args) =>
        {
            if (runningCommand || elevating) args.Cancel = true;
            else if (!exitRequested && tray != null && shell.CloseToTray) { args.Cancel = true; Hide(); TrayHint(); }
        };
        Loaded += (_, _) =>
        {
            Adapt(this, null);
            LoadPolicyIfNeeded();
            WatchMaintenance();
            bool setupDone = true;
            try { setupDone = backend.ReadSetupDone(); } catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
            if (!setupDone && (backend.Installed || DesignMode)) ShowWelcome();
            if (backend.Installed && !DesignMode) WatchUpdates();
        };
#if !WINSTEADY_DESIGN_PREVIEW
        // Start as administrator asks once, the first time the window is really on screen. Started in the tray, or minimized
        // on the taskbar without a tray icon, that is when it is opened. Cancelling the Windows prompt leaves the normal window.
        IsVisibleChanged += (_, _) => AskElevation();
        StateChanged += (_, _) => AskElevation();
        void AskElevation()
        {
            if (askedElevation || UserModeChosen || !IsVisible || WindowState == WindowState.Minimized || !shell.StartElevated || !backend.Installed || backend.Administrator || Application.Current is not App app) return;
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                // Busy now, so it asks the next time the window is shown.
                if (IsBusy || askedElevation) return;
                askedElevation = true;
                _ = Elevate(app);
            });
        }
#endif
        void SystemAppearanceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args) => ApplyTheme();
        Closed += (_, _) => { active?.Cancel(); SystemParameters.StaticPropertyChanged -= SystemAppearanceChanged; };
        SystemParameters.StaticPropertyChanged += SystemAppearanceChanged;
    }

    partial void InitializeDesignControls();


    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (PresentationSource.FromVisual(this) is HwndSource source) source.AddHook(SystemMessage);
    }

    IntPtr SystemMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message is 0x001A or 0x031A) Dispatcher.BeginInvoke(DispatcherPriority.Background, ApplyTheme);
        return IntPtr.Zero;
    }

    void SetTheme(int index, bool persist)
    {
        if (index is < 0 or > 2 || index == theme) return;
        theme = index;
        ApplyTheme();
        if (themePicker != null) themePicker.SelectedIndex = index;
        if (!persist) return;
        try { backend.SaveTheme(theme); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { Announce("Appearance changed for this session. The preference could not be saved."); }
    }

    void ApplyTheme()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(ApplyTheme); return; }
        bool dark = theme == 2;
        if (theme == 0)
        {
            try { dark = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0; }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        bool contrast = SystemParameters.HighContrast;
        int palette = contrast ? 2 : dark ? 1 : 0;
        // One brand accent (teal, matching the logo) replaces the Windows accent so navigation, progress, focus and primary actions agree.
        Color accent = dark ? Color.FromRgb(0x4C, 0xC9, 0xBA) : Color.FromRgb(0x00, 0x6B, 0x63);
        if (renderedPalette == palette && renderedAccent == accent) return;
        renderedPalette = palette;
        renderedAccent = accent;
#pragma warning disable WPF0001 // Use the Fluent control theme shipped with the pinned WPF runtime.
        // The application theme too: controls such as ComboBox otherwise keep the Windows theme's colors,
        // which made them white on white in Light while Windows is dark.
        var mode = contrast ? ThemeMode.None : dark ? ThemeMode.Dark : ThemeMode.Light;
        if (Application.Current is { } app) app.ThemeMode = mode;
        ThemeMode = mode;
#pragma warning restore WPF0001
        void Brush(string key, string light, string night, Brush high)
        {
            if (contrast) { Resources[key] = high; return; }
            var value = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? night : light));
            value.Freeze();
            Resources[key] = value;
        }
        // Dark layers step up clearly: rail, canvas, cards, with a visible card edge.
        Brush("Canvas", "#E6ECEB", "#202020", SystemColors.WindowBrush);
        Brush("Rail", "#D9E3E1", "#181818", SystemColors.ControlBrush);
        Brush("Panel", "#F7F9F9", "#2D2D2D", SystemColors.WindowBrush);
        Brush("RowGroupFill", "#F7F9F9", "#2D2D2D", SystemColors.WindowBrush);
        Resources["RowGap"] = new Thickness(0, 0, 0, 14);
        Resources["RowInset"] = new Thickness(16, 11, 16, 11);
        // Light cards sit on a light page, so they get a thin edge. Dark cards are already lighter than the page.
        Resources["RowGroupOutline"] = new Thickness(dark || contrast ? 0 : 1);
        Brush("Ink", "#202020", "#F3F3F3", SystemColors.WindowTextBrush);
        Brush("Muted", "#4A4A4A", "#CECECE", SystemColors.WindowTextBrush);
        Brush("Line", "#C8D4D2", "#3F3F3F", SystemColors.WindowTextBrush);
        Brush("ButtonFill", "#FFFFFF", "#3A3A3A", SystemColors.ControlBrush);
        Brush("ButtonEdge", "#AFC0BD", "#4F4F4F", SystemColors.WindowTextBrush);
        Brush("ButtonHover", "#EEF3F2", "#464646", SystemColors.ControlBrush);
        Brush("Hover", "#D6E2E0", "#383838", SystemColors.ControlBrush);
        Brush("Tint", "#C9E0DC", "#213B38", SystemColors.ControlBrush);
        // A row that is off already fades as a whole. The Fluent theme would fade its boxes again, nearly to nothing in Light.
        Brush("TextControlForegroundDisabled", "#4A4A4A", "#CECECE", SystemColors.GrayTextBrush);
        Brush("TextControlBackgroundDisabled", "#F7F9F9", "#3A3A3A", SystemColors.ControlBrush);
        Brush("TextControlBorderBrushDisabled", "#BDBDBD", "#4F4F4F", SystemColors.GrayTextBrush);
        Brush("ComboBoxForegroundDisabled", "#4A4A4A", "#CECECE", SystemColors.GrayTextBrush);
        Brush("ComboBoxDropDownGlyphForegroundDisabled", "#4A4A4A", "#CECECE", SystemColors.GrayTextBrush);
        Brush("ComboBoxBackgroundDisabled", "#F7F9F9", "#3A3A3A", SystemColors.ControlBrush);
        Brush("ComboBoxBorderBrushDisabled", "#BDBDBD", "#4F4F4F", SystemColors.GrayTextBrush);
        Brush("Accent", accent.ToString(), accent.ToString(), SystemColors.HighlightBrush);
        Brush("AccentText", accent.ToString(), accent.ToString(), SystemColors.WindowTextBrush);
        double Linear(byte value) => value <= 10 ? value / 3294.6 : Math.Pow((value / 255d + 0.055) / 1.055, 2.4);
        string onAccent = 0.2126 * Linear(accent.R) + 0.7152 * Linear(accent.G) + 0.0722 * Linear(accent.B) > 0.179 ? "#000000" : "#FFFFFF";
        Brush("OnAccent", onAccent, onAccent, SystemColors.HighlightTextBrush);
        Brush("GoodSurface", "#EAF4F0", "#233834", SystemColors.WindowBrush);
        Brush("GoodInk", "#226147", "#9DDDC0", SystemColors.WindowTextBrush);
        Brush("WarnSurface", "#FFF3DF", "#3B3326", SystemColors.WindowBrush);
        Brush("WarnInk", "#79500B", "#FFD495", SystemColors.WindowTextBrush);
        Brush("BadSurface", "#FCECEB", "#402B30", SystemColors.WindowBrush);
        Brush("BadInk", "#A23233", "#FFABA9", SystemColors.WindowTextBrush);
    }

    void Adapt(object sender, SizeChangedEventArgs? e)
    {
        if (ContentShell == null || ActualWidth <= 0) return;
        bool narrow = ActualWidth < 780;
        NavigationWidth.Width = new GridLength(narrow ? 144 : Math.Clamp(ActualWidth * 0.21, 180, 320));
        Brand.FontSize = narrow ? 16 : 18;
        ContentShell.Margin = narrow ? new Thickness(12, 12, 12, 14) : new Thickness(24, 18, 24, 17);
        ContentShell.Width = Math.Max(0, PageScroll.ActualWidth - ContentShell.Margin.Left - ContentShell.Margin.Right - SystemParameters.VerticalScrollBarWidth);
    }

    internal void SelectPage(string name)
    {
        string original = name;
        if (name == "Health") name = healthPage;
        if (!DashboardModel.Sections.ContainsKey(name)) name = "Overview";
        if (!IsBusy) StatusBar.Visibility = Visibility.Collapsed;
        bool direct = original != "Health";
        Page = name;
        UpdateTaskIndicator();
        if (Presentation.HealthPages.Contains(name)) healthPage = name;
        var target = Presentation.Destination(name);
        syncingNavigation = true;
        try
        {
            var item = Presentation.Navigation.Single(entry => entry.Name == target);
            bool bottom = target is "Settings" or "About";
            Pages.SelectedItem = bottom ? null : item;
            SettingsNavigation.SelectedItem = bottom ? item : null;
        }
        finally { syncingNavigation = false; }
        focusedAction = -1;
        PageScroll.ScrollToTop();
        RenderPage(restoreOffset: false);
        LoadPolicyIfNeeded();
        if (direct && areaAnchors.TryGetValue(name, out var anchor) && areaAnchors.Keys.First() != name)
            Dispatcher.BeginInvoke(() =>
            {
                PageBody.UpdateLayout();
                PageScroll.ScrollToVerticalOffset(anchor.TranslatePoint(new Point(0, 0), PageBody).Y);
            }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    readonly Dictionary<string, FrameworkElement> areaAnchors = [];

    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (WelcomeLayer.Visibility == Visibility.Visible) return;
        var modifiers = System.Windows.Input.Keyboard.Modifiers;
        if (modifiers == System.Windows.Input.ModifierKeys.Control && Presentation.Shortcut(e.Key) is { } page)
        {
            e.Handled = true;
            SelectPage(page.Name);
            return;
        }
        if (e.Key == System.Windows.Input.Key.F5 && modifiers == System.Windows.Input.ModifierKeys.None)
        {
            e.Handled = true;
            if (!IsBusy && backend.Installed | DesignMode) _ = Collect(false);
            return;
        }
        if (e.Key != System.Windows.Input.Key.F6) return;
        e.Handled = true;
        var navigation = Page is "Settings" or "About" ? SettingsNavigation : Pages;
        if (Pages.IsKeyboardFocusWithin || SettingsNavigation.IsKeyboardFocusWithin) Heading.Focus();
        else if (navigation.ItemContainerGenerator.ContainerFromItem(navigation.SelectedItem) is ListBoxItem item)
        {
            item.Focus();
            item.BringIntoView();
        }
    }

    // A dot next to a menu entry says a page behind it has a warning, so problems are visible without opening each page.
    void UpdateAlertDots()
    {
        foreach (var list in new[] { Pages, SettingsNavigation })
            foreach (var item in list.Items.OfType<PageInfo>())
            {
                if (list.ItemContainerGenerator.ContainerFromItem(item) is not DependencyObject container) continue;
                bool alert = DashboardModel.Sections.Keys.Where(name => Presentation.Destination(name) == item.Name)
                    .Any(name => Checks(name).Any(e => e.Health is Health.Warning or Health.Critical));
                bool critical = alert && DashboardModel.Sections.Keys.Where(name => Presentation.Destination(name) == item.Name)
                    .Any(name => Checks(name).Any(e => e.Health == Health.Critical));
                if (FindDot(container) is System.Windows.Shapes.Shape dot)
                {
                    dot.Visibility = alert ? Visibility.Visible : Visibility.Collapsed;
                    dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, critical ? "BadInk" : "WarnInk");
                }
            }
    }

    static FrameworkElement? FindDot(DependencyObject parent)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is FrameworkElement { Name: "AlertDot" } dot) return dot;
            if (FindDot(child) is { } found) return found;
        }
        return null;
    }

    void Navigate(object sender, SelectionChangedEventArgs e)
    {
        if (syncingNavigation || e.Source != sender || sender is not ListBox { SelectedItem: PageInfo item }) return;
        SelectPage(item.Name);
    }

    async void LoadPolicyIfNeeded()
    {
        // Read once when the administrator window opens, whatever the page, so no page waits for it.
        if (!IsLoaded || !IsEnabled || IsBusy || protectedSettingsLoaded || !backend.Installed || !backend.Administrator || DesignMode) return;
        await RunAction(Page, new("Read protected configuration", ["configure"], Preview: true, Administrator: true), report: false);
    }

    void Render() => RenderPage(restoreOffset: true);
    int renderId;
    void RenderPage(bool restoreOffset)
    {
        UpdateTrayText();
        EnsureScheduleRead();
        if (inRender) return;
        inRender = true;
        // Rebuilding the page must not throw you back to the top after a switch or a field change.
        int id = ++renderId;
        double keepOffset = restoreOffset ? PageScroll.VerticalOffset : 0;
        try
        {
            Heading.Text = Loc.T(Presentation.Destination(Page));
            // Pages made of settings read better in a narrower column than the tile pages.
            ContentShell.MaxWidth = Page is "Settings" or "Maintenance" or "About" ? 1100 : 1680;
            Dispatcher.BeginInvoke(UpdateAlertDots, System.Windows.Threading.DispatcherPriority.Loaded);
            Topics.Children.Clear();
            Topics.Visibility = Visibility.Collapsed;
            actionButtons.Clear();
            runButtons.Clear();
            refreshEditors.Clear();
            planPanel = null;
            PageBody.Children.Clear();
            RenderFeedback();
            // Health is one scrolling page with a section per area, so there are no tabs to hunt through.
            areaAnchors.Clear();
            if (Presentation.Destination(Page) == "Health") HealthPage();
            else ComposePage(Page);
            // Outer sections own the gap. A final row group must not add another one.
            foreach (var section in PageBody.Children.OfType<StackPanel>())
                if (section.Children.Count > 0 && section.Children[^1] is Border last) last.Margin = default;
        }
        finally
        {
            inRender = false;
            if (keepOffset > 0)
                Dispatcher.BeginInvoke(() => { if (id == renderId) { PageBody.UpdateLayout(); PageScroll.ScrollToVerticalOffset(keepOffset); } }, DispatcherPriority.Loaded);
        }
    }

    async Task ReadSchedule()
    {
        try { monitoring = await Task.Run(backend.ReadMonitoring); }
        catch (Exception) { monitoring = new("Could not verify the registered task"); }
    }

    DateTimeOffset scheduleReadAt = DateTimeOffset.MinValue;

    // The task belongs to Windows and can change outside the app, so Overview and Maintenance read it again when opened.
    void EnsureScheduleRead()
    {
        if (!backend.Installed || !backend.Administrator || Page is not ("Overview" or "Maintenance")) return;
        if (DateTimeOffset.Now - scheduleReadAt < TimeSpan.FromSeconds(30)) return;
        scheduleReadAt = DateTimeOffset.Now;
        _ = RefreshScheduleQuietly();
    }

    async Task RefreshScheduleQuietly()
    {
        await ReadSchedule();
        if (Page is "Overview" or "Maintenance" && !IsBusy) Render();
    }

    internal async Task Collect(bool preview, bool keepResult = false)
    {
        if (IsBusy) return;
        using var cancel = new CancellationTokenSource();
        active = cancel;
        checking = !preview;
        checkPercent = 0;
        checkStage = "Starting";
        // A check started on Overview reports inside the status card, so the page does not move.
        bool inline = checking && Page == "Overview";
        if (inline) Render();
        UpdateBusy();
        Announce(preview ? "Evaluating the maintenance policy. No changes will be made." : "Reading Windows health providers.", show: !inline);
        var progress = new Progress<(int Percent, string Stage)>(step =>
        {
            checkPercent = Math.Max(checkPercent, step.Percent);
            checkStage = step.Stage;
            if (!inline) Announce($"{Loc.T(step.Stage)} ({checkPercent}%)");
            UpdateTaskIndicator();
            if (heroPercent != null) heroPercent.Text = $"{checkPercent}%";
            if (heroStage != null) heroStage.Text = Loc.T(checkStage);
            if (heroBar != null) heroBar.Value = checkPercent;
        });
        try
        {
            var result = await Task.Run(() => backend.Collect(preview, cancel.Token, progress), cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            if (!preview) resolved = summary == null ? [] : Presentation.Resolved(summary.Checks, result.Snapshot.Checks);
            summary = Readable.Apply(result.Snapshot);
            operationHistory = null;
            currentSettings ??= summary.Preferences;
            if (preview)
            {
                plan = result.Plan ?? [];
                planAt = summary.PlannedAt;
            }
            if (!keepResult) operation = null;
            if (preview)
            {
                StatusBar.Visibility = Visibility.Collapsed;
                SelectPage("Maintenance");
            }
            else
            {
                checking = false;
                Render();
                Announce(resolved.Length != 0 ? Loc.T("Fixed: {0}.", string.Join(", ", resolved.Select(Loc.T))) : "Check complete.", show: resolved.Length != 0 && Page != "Overview");
            }
        }
        catch (OperationCanceledException) { Announce("Check cancelled. The previous results are still available."); }
        catch (InvalidOperationException) when (preview && backend.Installed) { Announce("No scheduled assessment is available. An administrator can evaluate the current policy."); }
        catch (Exception ex) { Announce(Loc.T("Unable to complete checks (0x{0:X8}).", ex.HResult)); }
        finally
        {
            active = null;
            bool wasChecking = checking;
            checking = false;
            if (wasChecking && Page == "Overview") Render();
            UpdateBusy();
            LoadPolicyIfNeeded();
        }
    }

    internal Task RunAction(string page, DashboardAction action, string? value = null, bool report = true) =>
        DispatchAction(page, action, value, report, editorGesture: false);

    async Task<bool> CommitEdit(string page, DashboardAction action, string value)
    {
        if (IsBusy)
        {
            if (refreshEditors.TryGetValue(action.Preference!, out var restore)) restore(true);
            return false;
        }
        try
        {
            if (!await DispatchAction(page, action, value, report: true, editorGesture: true)) return false;
            // The caption under the switch says whether anything will run, so it follows at once.
            if (action.Preference == "Automatic" && refreshEditors.TryGetValue("monitoring-caption", out var caption)) caption(false);
            if (action.Preference == "Maintenance" && backend.Administrator) await ReadSchedule();
            // A hibernation timeout only matters once it is on the power plan, so saving it applies it.
            if (action.Preference is "HibernateMinutes" or "HibernateBatteryMinutes" && !IsBusy)
            {
                string side = action.Preference == "HibernateMinutes" ? "ac" : "dc";
                var apply = PageActions(page).FirstOrDefault(a => a.Arguments is ["hibernate", var s] && s == side && !a.Preview);
                bool active = Checks("Power").FirstOrDefault(e => e.Module == "Hibernation")?.Metrics?.GetValueOrDefault(side == "ac" ? "AcSeconds" : "DcSeconds") is > 0;
                // Only an applied timeout follows the number. Applying again keeps the value Windows had at first, so Reset still returns to it.
                if (active && apply != null) await RunAction(page, apply);
            }
            return true;
        }
        finally
        {
            // Use the returned policy, including linked values.
            foreach (var (key, refresh) in refreshEditors) refresh(key == action.Preference);
        }
    }

    async Task<bool> DispatchAction(string page, DashboardAction action, string? value, bool report, bool editorGesture)
    {
        if (IsBusy) return false;
        var catalog = PageActions(page);
        bool known = catalog.Any(item => item == action || item.Arguments.SequenceEqual(action.Arguments) &&
            item.Preview == action.Preview && item.Administrator == action.Administrator && item.Preference == action.Preference);
        // Reading the saved settings is not a page action, but every page with settings needs it, Settings included.
        if (!known && !(action.Arguments is ["configure"] && action.Preview && action.Administrator && backend.Installed)) return false;
        if (NeedsAdministrator(action))
        {
            OpenAdministrator(this, new RoutedEventArgs());
            return false;
        }
        if (action.Preference != null && value == null) return false;
        string[] args = action.Preference == null ? action.Arguments : [.. action.Arguments, value!.Trim()];
        string displayPage = Page;
        bool recheck = false, succeeded = false;
        bool integrityScan = page == "Windows integrity" && args is ["repair", _] && !action.Preview;
        // Reading the saved settings happens when the window opens, out of sight: no bar, no message.
        bool silent = editorGesture || args is ["configure"] && action.Preview;
        runningCommand = true;
        runningJob = args switch { ["repair", var name] when Enum.TryParse<Job>(name, out var job) => job, ["cleanup", _] => Job.Cleanup, _ => null };
        if (args is ["run"] && !action.Preview) runningAll = true;
        RefreshRunButtons();
        // A switch that applies a setting is quick. It should not flash the progress bar at the top of the page.
        bool quiet = !action.Preview && args is ["faststartup" or "hibernate" or "rollback", ..] or ["schedule", "enable" or "disable"];
        if (!silent)
        {
            UpdateBusy();
            // A run that asks nothing needs no message: the Run button already says it is running.
            if (!report) Announce("Reading the saved configuration.", show: !quiet);
        }
        var progress = new Progress<string>(message => { if (!silent && runningCommand) Announce(message, show: !quiet); });
        try
        {
            // No confirmation dialog: a short countdown that can be cancelled protects from a stray click.
            if (args is ["restart", "now"] && !action.Preview && !await RestartCountdown()) return false;
            if (!action.Preview && Irreversible(args) && !await IrreversibleCountdown(action.Label)) return false;
            bool editConsumed = false;
            bool Authorize(string message)
            {
                if (action.Preview || editConsumed) return false;
                if (action.Preference == null)
                {
                    // Clicking the button (and letting any countdown finish) is the approval. One approval per click.
                    editConsumed = true;
                    if (args is ["restart", "now"]) return message == "Restart this PC now?";
                    return true;
                }
                if (!editorGesture || editConsumed || !Presentation.MatchesEdit(action, value, message)) return false;
                editConsumed = true;
                return true;
            }
            var result = await Task.Run(() => backend.Execute(args, action.Preview,
                message => Dispatcher.Invoke(() => Authorize(message)), progress));
            succeeded = result.Code == 0;
            if (integrityScan && result.Code != 6)
                unverifiedIntegrityAttempt = result.Code == 0 ? null : (action.Label, result.Code);
            if (args is ["schedule", _] && !action.Preview)
            {
                monitoring = new("Schedule not checked");
                await ReadSchedule();
            }
            if (result.Code == 0 && result.Settings != null)
            {
                currentSettings = result.Settings;
                protectedSettingsLoaded = true;
                if (action.Preference is { } key && drafts.GetValueOrDefault(key)?.Trim() == args[^1]) drafts.Remove(key);
            }
            if (args is ["history", "clear"] && result.Code == 0)
            {
                operationHistory = [];
                if (summary != null) summary = summary with { History = [] };
            }
            if (result.Snapshot is { } snapshot)
            {
                operationHistory = snapshot.History;
                if (DesignMode && args is not ["repair", _]) summary = snapshot;
                else if (summary != null) summary = summary with { History = snapshot.History };
            }
            if (editorGesture && result.Code == 0 && result.Settings != null)
            {
                plan = null;
                planAt = null;
                if (planPanel != null) planPanel.Visibility = Visibility.Collapsed;
                if (operation?.Title == action.Label)
                {
                    operation = null;
                    RenderFeedback();
                }
                return true;
            }
            // Declining the confirmation is the user's own choice, so it leaves no result card behind.
            if (result.Code == 6) { operation = null; StatusBar.Visibility = Visibility.Collapsed; }
            // A setting that applied cleanly shows in the page itself (switch, state line), so it needs no card.
            else if (result.Code == 0 && !action.Preview && args is ["faststartup" or "hibernate" or "rollback", ..]) { operation = null; StatusBar.Visibility = Visibility.Collapsed; }
            else if (report || result.Code != 0)
            {
                operation = new(displayPage, action.Label, result.Code, result.Settings != null ? [] : result.Rows);
                StatusBar.Visibility = Visibility.Collapsed;
            }
            else StatusBar.Visibility = Visibility.Collapsed;
            // A power change is finished by now, and reading it back takes a moment, not a full check.
            if (!action.Preview && summary != null && args is ["hibernate" or "faststartup" or "rollback", _])
            {
                try
                {
                    var before = summary;
                    summary = Readable.Apply(await Task.Run(() => backend.RefreshPower(before)));
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException or UnauthorizedAccessException) { }
            }
            if (editorGesture) RenderFeedback();
            else Render();
            // A finished repair is followed by a fresh check so the result shows what actually changed.
            recheck = result.Code == 0 && !action.Preview && backend.Administrator && args is ["repair", "ScanHealth" or "RestoreHealth" or "Sfc" or "CheckDisk"];
            // Only a visible result needs the top of the page. A quiet change leaves you where you were.
            if (Page == displayPage && report && OperationFeedback.Children.Count != 0)
            {
                PageScroll.ScrollToTop();
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, () => OperationFeedback.Children[0].Focus());
            }
        }
        catch (Exception ex) { Announce(Loc.T("Unable to display the operation result (0x{0:X8}).", ex.HResult)); }
        finally
        {
            runningCommand = false;
            runningJob = null;
            runningAll = false;
            if (!silent) UpdateBusy();
            RefreshRunButtons();
            if (!report && protectedSettingsLoaded && Page == page && actionButtons.TryGetValue(focusedAction, out var button))
            {
                button.Focus();
                button.BringIntoView();
            }
        }
        if (recheck) await Collect(false, keepResult: true);
        return succeeded;
    }

    void UpdateBusy()
    {
        PageBody.IsEnabled = !IsBusy || checking;
        AdministratorButton.IsEnabled = !IsBusy;
        DesignScenarios.IsEnabled = !IsBusy;
        UpdateTaskIndicator();
        Busy.IsIndeterminate = IsBusy;
        Busy.Visibility = IsBusy ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.Visibility = active != null ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.IsEnabled = active != null;
    }

    // A check keeps running when you leave Overview, so the rail keeps showing it.
    void UpdateTaskIndicator()
    {
        // Overview already shows the check with its stage, so the rail only carries it to the other pages, in short.
        TaskIndicator.Visibility = checking && IsBusy && Page != "Overview" ? Visibility.Visible : Visibility.Collapsed;
        if (TaskIndicator.Visibility != Visibility.Visible) return;
        TaskText.Text = $"{Loc.T("Checking your PC")} · {checkPercent}%";
        TaskIndicator.ToolTip = Loc.T(checkStage);
        TaskBar.Value = checkPercent;
    }

    void OpenTask(object sender, RoutedEventArgs e) => SelectPage("Overview");

    // Texts written in MainWindow.xaml, put in the chosen language. Called again when the language changes.
    void LocalizeChrome()
    {
        Resources["SwitchOn"] = Loc.T("On");
        Resources["SwitchOff"] = Loc.T("Off");
        Resources["SwitchUnknown"] = Loc.T("Unknown");
        StopScanButton.Content = Loc.T("Stop scan");
        CancelButton.Content = Loc.T("Cancel check");
        AdministratorLabel.Text = Loc.T(backend.Administrator ? "Administrator mode" : "User mode");
        AdministratorHint.Text = Loc.T(backend.Administrator ? "Switch to user mode" : "Switch to administrator");
        AutomationProperties.SetName(AdministratorButton, Loc.T(backend.Administrator ? "Administrator mode" : "User mode") + ". " + AdministratorHint.Text);
        ModeLabel.Text = Loc.T("Portable copy · read only");
        if (backend.Administrator && backend.Installed && !DesignMode) Title = Loc.T("WinSteady · Administrator");
        Pages.Items.Refresh();
        SettingsNavigation.Items.Refresh();
    }

    void Announce(string message, bool show = true)
    {
        if (show) StatusBar.Visibility = Visibility.Visible;
        else if (!IsBusy || checking) StatusBar.Visibility = Visibility.Collapsed;
        string shownText = Foot.Text = Loc.T(message);
        // A plain message leaves by itself. While something runs the bar stays.
        if (show)
        {
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            timer.Tick += (_, _) => { timer.Stop(); if (!IsBusy && Foot.Text == shownText) StatusBar.Visibility = Visibility.Collapsed; };
            timer.Start();
        }
        if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(Foot)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    // Shows what a background maintenance task is doing, and reloads the results when a step ends.
    void WatchMaintenance()
    {
        if (!backend.Installed || DesignMode) return;
        Job? shown = null;
        // A scheduled run with nothing due runs no tool, so no step ends, yet it publishes a new report. The tray and the
        // window pick that up within half a minute, or a cleared warning would keep the alert icon until the app restarts.
        DateTime published = PublishedStamp();
        int sinceLook = 0;
        void Look()
        {
            var activity = backend.Activity();
            BackgroundPanel.Visibility = activity == null && (background == null || DateTimeOffset.UtcNow - backgroundSeen > TimeSpan.FromSeconds(6)) ? Visibility.Collapsed : Visibility.Visible;
            // Stop only cancels a scan the Defender log shows WinSteady started (Running.StopScan).
            StopScanButton.Visibility = activity?.Job is Job.DefenderScan or Job.DefenderFullScan ? Visibility.Visible : Visibility.Collapsed;
            if (StopScanButton.Visibility != Visibility.Visible) StopScanButton.IsEnabled = true;
            if (activity != null)
            {
                string step = activity.Job switch
                {
                    Job.ScanHealth => "Scanning Windows", Job.RestoreHealth => "Repairing Windows", Job.Sfc => "Checking system files",
                    Job.CheckDisk => "Checking the drive", Job.Retrim => "Optimizing the SSD", Job.DefenderScan => "Scanning for threats", Job.DefenderFullScan => "Scanning every file", Job.Defrag => "Optimizing the hard drive",
                    Job.Cleanup => "Removing temporary files", Job.ComponentCleanup => "Cleaning old Windows files",
                    Job.RestorePoint => "Creating a restore point", _ => "Maintenance running"
                };
                // Windows tools report progress in jumps, so the time running shows that it is still going.
                var took = activity.Started is { } since ? DateTimeOffset.UtcNow - since : TimeSpan.Zero;
                string left = Presentation.TimeLeft(summary?.History ?? [], activity.Job, activity.Percent, took) is { } more ? " · " + Presentation.LeftText(more) : "";
                // Before the Windows tool reports anything, WinSteady is checking the PC is ready (load, servicing, disks).
                BackgroundText.Text = (activity.Percent is { } p ? $"{Loc.T(step)} · {p}%" : took < TimeSpan.FromMinutes(5) && activity.Job is not (Job.DefenderScan or Job.DefenderFullScan) ? Loc.T("{0} · getting ready…", Loc.T(step)) : $"{Loc.T(step)}…") + $"\n{(int)took.TotalMinutes}:{took.Seconds:00}{left}";
                if (activity.ProgressOverdue(DateTimeOffset.UtcNow))
                    BackgroundText.Text += "\n" + Loc.T("No progress update for 15 minutes. Check the Windows logs before retrying.");
                BackgroundBar.IsIndeterminate = activity.Percent == null;
                BackgroundBar.Value = activity.Percent ?? 0;
            }
            bool republished = false;
            if (++sinceLook >= 30)
            {
                sinceLook = 0;
                var stamp = PublishedStamp();
                republished = stamp != published && activity == null;
                if (republished) published = stamp;
            }
            if ((shown != null && activity?.Job != shown || republished) && !IsBusy)
            {
                try { if (backend.Last() is { } last) { summary = Readable.Apply(last); operationHistory = null; Render(); } }
                catch (Exception ex) when (ex is System.IO.IOException or System.IO.InvalidDataException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException) { }
            }
            shown = activity?.Job;
            // One run can pass from one tool to the next (a repair, then a check of the files), with a gap in between.
            if (activity != null) { background = activity; backgroundSeen = DateTimeOffset.UtcNow; }
            else if (DateTimeOffset.UtcNow - backgroundSeen > TimeSpan.FromSeconds(6)) background = null;
            // A run of everything is over once nothing has been running for a few seconds.
            if (activity == null && !runningCommand) { if (++quietTicks >= 3) runningAll = false; } else quietTicks = 0;
            RefreshRunButtons();
            maintenanceStep = background == null ? null : BackgroundText.Text;
            UpdateTrayText();
        }
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => Look();
        timer.Start();
        Closed += (_, _) => timer.Stop();
        Look();
    }

    static DateTime PublishedStamp()
    {
#if WINSTEADY_DESIGN_PREVIEW
        return default;
#else
        try { return System.IO.File.GetLastWriteTimeUtc(System.IO.Path.Combine(WinSteady.Windows.Install.Public, "summary.json")); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or ArgumentException) { return default; }
#endif
    }

    async void StopScan(object sender, RoutedEventArgs e)
    {
        if (!backend.Administrator) { OpenAdministrator(sender, e); return; }
        StopScanButton.IsEnabled = false;
        BackgroundText.Text = Loc.T("Stopping the scan…");
        bool stopped = false;
        try { stopped = await Task.Run(backend.StopScan); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        // Never a scan WinSteady cannot tell is its own: Windows Security handles that one.
        if (!stopped) { StopScanButton.IsEnabled = true; Announce("This scan could not be confirmed as the one WinSteady started, so it was left running. Use Windows Security to stop it."); }
    }

    void OpenAdministrator(object sender, RoutedEventArgs e)
    {
#if !WINSTEADY_DESIGN_PREVIEW
        if (IsBusy || !backend.Installed || Application.Current is not App app) return;
        if (!backend.Administrator) { _ = Elevate(app); return; }
        try { app.LeaveAdministrator(this); }
        catch (Exception ex) { Announce(Loc.T("Could not open user mode (0x{0:X8}).", ex.HResult)); }
#endif
    }

#if !WINSTEADY_DESIGN_PREVIEW
    async Task Elevate(App app)
    {
        elevating = true;
        IsEnabled = false;
        UpdateBusy();
        try { await app.Elevate(this, CaptureNavigation()); }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { Announce("Administrator request cancelled."); }
        catch (Exception ex) { Announce(Loc.T("Administrator dashboard unavailable (0x{0:X8}).", ex.HResult)); }
        finally { elevating = false; IsEnabled = true; UpdateBusy(); }
    }

#if !WINSTEADY_DESIGN_PREVIEW
    bool askedElevation;
    // Start as administrator, opened by hand: goes straight to the administrator window, without showing a normal one first.
    // Cancelling the Windows prompt shows the normal window. True when the administrator window took over.
    internal async Task<bool> ElevateAtStart(App app)
    {
        if (StartsQuietly() || UserModeChosen || !shell.StartElevated || !backend.Installed || backend.Administrator || DesignMode) return false;
        askedElevation = true;
        try
        {
            await app.Elevate(this, CaptureNavigation());
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or UnauthorizedAccessException or System.IO.IOException or OperationCanceledException or System.IO.InvalidDataException)
        { return false; }
    }
#endif

    internal NavigationState CaptureNavigation()
    {
        var bounds = RestoreBounds;
        if (bounds.IsEmpty) bounds = new Rect(Left, Top, Width, Height);
        // Never shown yet: where the window would have opened, centred on the work area.
        if (!double.IsFinite(bounds.X) || !double.IsFinite(bounds.Y))
        {
            var area = SystemParameters.WorkArea;
            bounds = new Rect(area.Left + Math.Max(0, (area.Width - Width) / 2), area.Top + Math.Max(0, (area.Height - Height) / 2), Width, Height);
        }
        return new(Page, theme, bounds.X, bounds.Y, bounds.Width, bounds.Height, WindowState == WindowState.Maximized, focusedAction,
            0);
    }

    internal void RestoreNavigation(NavigationState state)
    {
        SelectPage(state.Page);
        SetTheme(state.Theme, false);
        focusedAction = state.ActionIndex;
        if (!state.HasValidBounds) return;
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        WindowStartupLocation = WindowStartupLocation.Manual;
        Width = Math.Min(state.Width, Math.Max(MinWidth, screen.Width));
        Height = Math.Min(state.Height, Math.Max(MinHeight, screen.Height));
        Left = Math.Clamp(state.Left, screen.Left, Math.Max(screen.Left, screen.Right - Width));
        Top = Math.Clamp(state.Top, screen.Top, Math.Max(screen.Top, screen.Bottom - Height));
        if (state.Maximized) WindowState = WindowState.Maximized;
    }

    internal void RestoreActionFocus()
    {
        if (actionButtons.TryGetValue(focusedAction, out var button))
        {
            for (DependencyObject? element = button; element != null; element = LogicalTreeHelper.GetParent(element))
                if (element is Expander section) section.IsExpanded = true;
            button.Focus();
            button.BringIntoView();
        }
        LoadPolicyIfNeeded();
    }

    internal void CloseForHandoff() { elevating = false; ExitApp(); }
    internal void ShowElevationRecovery() => Announce("Waiting for the failed administrator launch to release the window.");
#endif

    CancellationTokenSource? restartCountdown;

    void Cancel(object sender, RoutedEventArgs e)
    {
        restartCountdown?.Cancel();
        active?.Cancel();
    }

    Task<bool> RestartCountdown() =>
        Countdown(10, left => Loc.T("Restarting in {0} s. Save your work.", left), "Restart cancelled.");

    // Work that cannot be undone gets a short countdown in the status bar instead of a dialog.
    static bool Irreversible(string[] args) => args is ["history", "clear"] or ["cleanup", "WindowsTemp"] or ["run"] or ["repair", _] or ["boot-check"];

    Task<bool> IrreversibleCountdown(string label) =>
        Countdown(5, left => Loc.T("{0} starts in {1} s. It cannot be undone.", Loc.T(label), left), "Cancelled. Nothing was changed.");

    async Task<bool> Countdown(int seconds, Func<int, string> text, string cancelled)
    {
        using var cancel = restartCountdown = new CancellationTokenSource();
        object label = CancelButton.Content;
        CancelButton.Content = Loc.T("Cancel");
        CancelButton.Visibility = Visibility.Visible;
        CancelButton.IsEnabled = true;
        try
        {
            for (int left = seconds; left > 0; left--)
            {
                Announce(text(left));
                await Task.Delay(1000, cancel.Token);
            }
            return true;
        }
        catch (OperationCanceledException)
        {
            Announce(cancelled);
            return false;
        }
        finally
        {
            restartCountdown = null;
            CancelButton.Content = label;
            CancelButton.Visibility = Visibility.Collapsed;
        }
    }

    void Export()
    {
        if (summary == null || IsBusy) return;
        var dialog = new SaveFileDialog { Filter = "HTML report|*.html|JSON report|*.json", FileName = "WinSteady-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") };
        if (DesignMode) dialog.AddToRecent = false;
        if (dialog.ShowDialog(this) != true) return;
        try { Announce(backend.Export(summary, dialog.FileName)); }
        catch (Exception) { Announce("Choose a new writable local file. Existing files are preserved."); }
    }

    static string StatusText(int code) => code switch
    {
        0 => "Done.", 2 => "That value is not valid. Check it and try again.",
        3 => "WinSteady could not verify its authorization or installation.", 4 => "This is not supported on this PC.",
        5 => "Not run. Something is blocking it right now.", 6 => "Cancelled. Nothing was changed.",
        7 => "It failed. Check the result before trying again.", 8 => "A restart is needed to finish.",
        9 => "Another operation is running, or a file is in use.", 10 => "The last operation was interrupted. Check History before continuing.",
        11 => "No result saved yet.", 12 => "The result could not be confirmed.", 13 => "Microsoft Defender cancelled the scan.", _ => Loc.T("Finished with exit code {0}.", code)
    };
}
