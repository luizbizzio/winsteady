using WinSteady.Core;
using WinSteady.Windows;
using WinSteady.App;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
namespace WinSteady.Tests;

public class Readiness
{
    [Fact]
    public async Task DashboardLoadsOnStaWithoutShowingWindow()
    {
        var complete = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.Resources.MergedDictionaries.Add((System.Windows.ResourceDictionary)System.Windows.Application.LoadComponent(
                    new Uri("/WinSteady;component/English.xaml", UriKind.Relative)));
                // Fixtures use English assertions and change the process-wide language.
                // Create the live window last so its own language stays active for the check.
                var portable = new MainWindow(new FixtureDashboard(installed: false));
                CheckPortableCommands(portable);
                portable.Close();
                CheckQuietStart();
                CheckPresentationCatalog();
                var window = new WinSteady.App.MainWindow();
                string title = window.Title;
                var mark = Assert.IsType<Border>(window.FindName("BrandMark"));
                Assert.IsType<Viewbox>(mark.Child);
                Assert.Equal("WinSteady logo", System.Windows.Automation.AutomationProperties.GetName(mark));
                Assert.NotNull(window.Icon);
                if (Environment.GetEnvironmentVariable("WINSTEADY_LIVE_READONLY") == "1")
                    CheckDashboard(window);
                window.Close();
                app.Shutdown();
                complete.SetResult(title);
            }
            catch (Exception e) { complete.SetException(e); }
        });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.Equal("WinSteady", await complete.Task.WaitAsync(TimeSpan.FromSeconds(90)));
    }

    // Start minimized covers every opening, by hand or by Windows. The windows that were asked for are shown.
    static void CheckQuietStart()
    {
        var ordinary = new MainWindow(new FixtureDashboard());
        Assert.True(ordinary.StartsQuietly());
        ordinary.Close();
        var userMode = new MainWindow(new FixtureDashboard()) { UserModeChosen = true };
        Assert.False(userMode.StartsQuietly());
        userMode.Close();
        var handoff = new MainWindow(new FixtureDashboard()) { OpenedByHandoff = true };
        Assert.False(handoff.StartsQuietly());
        handoff.Close();
    }

    static void CheckPortableCommands(MainWindow window)
    {
        window.SelectPage("Settings");
        Assert.NotNull(Find<ComboBox>(window, "ThemePicker"));
        window.SelectPage("Maintenance");
        Assert.Null(Find<Button>(window, "Action-cleanup-WindowsTemp-write"));
        window.SelectPage("Overview");
    }

    static void CheckPresentationCatalog()
    {
        var fixture = new FixtureDashboard();
        var window = new MainWindow(fixture);
        try
        {
            window.SelectPage("Maintenance");
            var read = new DashboardAction("Refresh", ["configure"], Preview: true, Administrator: true);
            Pump(window, () => _ = window.RunAction("Maintenance", read), () => !window.IsBusy);
            Assert.Equal("Maintenance", ((TextBlock)window.FindName("Heading")).Text);
            // Routines that are switched off wait in a folded list.
            for (int off = 1; off <= 6; off++)
                if (Find<System.Windows.Controls.Primitives.ToggleButton>(window, $"Disclosure-Turned-off-({off})") is { } folded) folded.IsChecked = true;
            Assert.Equal(fixture.Features.Automation, Find<Button>(window, "Action-repair-Sfc-write") != null);
            Assert.NotNull(Find<ComboBox>(window, "SfcDays"));
            Assert.NotNull(Find<ComboBox>(window, "CleanupDays"));
            var policy = Find<ComboBox>(window, "RestoreHealthPolicy")!;
            Assert.Equal("Smart", policy.SelectedValue);
            Pump(window, () => policy.SelectedValue = "ManualOnly", () => !window.IsBusy);
            Assert.Equal(["configure", "RestoreHealthPolicy", "ManualOnly"], fixture.LastCommand);
            Assert.Same(policy, Find<ComboBox>(window, "RestoreHealthPolicy"));
            Assert.Equal("ManualOnly", window.VisibleSettings!.RestoreHealthPolicy);
            Assert.Equal(23, window.VisibleSettings!.ScanHealthDays);
            Assert.Equal("23", Find<ComboBox>(window, "ScanHealthDays")!.SelectedValue);
            Assert.Null(Find<Button>(window, "Save-ScanHealthDays"));
            var frequency = Find<ComboBox>(window, "ScanHealthDays")!;
            var body = (StackPanel)window.FindName("PageBody");
            var status = (FrameworkElement)window.FindName("StatusBar");
            bool disabled = false, announced = false;
            body.IsEnabledChanged += (_, _) => disabled |= !body.IsEnabled;
            var observer = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(UIElement.VisibilityProperty, status.GetType())!;
            EventHandler changed = (_, _) => announced |= status.Visibility == Visibility.Visible;
            observer.AddValueChanged(status, changed);
            Pump(window, () => frequency.SelectedValue = "14", () => !window.IsBusy);
            Assert.Same(frequency, Find<ComboBox>(window, "ScanHealthDays"));
            Assert.Equal(14, window.VisibleSettings!.ScanHealthDays);
            Assert.Equal("14", Find<ComboBox>(window, "ScanHealthDays")!.SelectedValue);
            Assert.Equal(["configure", "ScanHealthDays", "14"], fixture.LastCommand);
            Pump(window, () => frequency.SelectedValue = "23", () => !window.IsBusy);
            Assert.Equal(23, window.VisibleSettings!.ScanHealthDays);
            Assert.False(disabled);
            Assert.False(announced);
            observer.RemoveValueChanged(status, changed);
            Assert.Null(Find<Button>(window, "Save-Maintenance"));
            Pump(window, () => Find<ComboBox>(window, "Maintenance-minute")!.SelectedIndex = 35, () => !window.IsBusy);
            Assert.Equal(["configure", "Maintenance", "06:35"], fixture.LastCommand);
            Assert.Equal(new TimeOnly(6, 35), window.VisibleSettings!.Maintenance);
            window.SelectPage("Windows integrity");
            Assert.Equal("Health", ((TextBlock)window.FindName("Heading")).Text);
            Assert.Null(Find<Button>(window, "Action-repair-Sfc-write")); // Health only offers a fix when a reading is a problem.
            Assert.Null(Find<Button>(window, "Action-boot-check-write"));
            window.SelectPage("Maintenance");
            Assert.Equal("Maintenance", ((TextBlock)window.FindName("Heading")).Text);
            var restore = Assert.IsType<CheckBox>(Find<CheckBox>(window, "RestorePoints"));
            bool before = restore.IsChecked == true;
            Pump(window, () => restore.IsChecked = !before, () => !window.IsBusy);
            Assert.Equal(["configure", "RestorePoints", before ? "false" : "true"], fixture.LastCommand);
            Assert.Same(restore, Find<CheckBox>(window, "RestorePoints"));
            Assert.Equal(!before, Find<CheckBox>(window, "RestorePoints")!.IsChecked);
            window.SelectPage("Maintenance");
            Assert.Equal(fixture.Features.Settings, Find<TextBox>(window, "HibernateMinutes") != null);
            // A PC without a battery (a desktop, or the build server) has no battery timer.
            if (fixture.Features.Settings && WinSteady.Windows.PowerState.HasBattery()) Assert.NotNull(Find<TextBox>(window, "HibernateBatteryMinutes"));
            else Assert.Null(Find<TextBox>(window, "HibernateBatteryMinutes"));
            Assert.Null(Find<Button>(window, "Action-restart-read"));
            Assert.Equal(fixture.Features.Restart, Find<ComboBox>(window, "RestartDays") != null);
            window.SelectPage("History");
            // Nothing stopped midway, so nothing asks for a review.
            Assert.Null(Find<Button>(window, "Action-reconcile-write"));
            fixture.Journal = new(new(Job.Sfc), Outcome.Running, Health.Unknown, "") { Started = DateTimeOffset.UtcNow.AddHours(-1) };
            window.SelectPage("History");
            Assert.NotNull(Find<Button>(window, "Action-reconcile-write"));
            fixture.Journal = null;
            window.SelectPage("Settings");
            // It covers opening by hand too, so it can be changed while Start with Windows is off.
            Assert.False(Find<CheckBox>(window, "RunAtLogon")!.IsChecked);
            Assert.True(Find<CheckBox>(window, "StartMinimized")!.IsEnabled);
            Assert.Null(Find<CheckBox>(window, "SettingsLock"));
            foreach (var page in Presentation.Pages)
            {
                window.SelectPage(page.Name);
                Assert.NotEmpty(((StackPanel)window.FindName("PageBody")).Children.Cast<UIElement>());
            }
        }
        finally { window.Close(); }
    }

    static T? Find<T>(DependencyObject root, string id) where T : DependencyObject
    {
        if (root is T target && AutomationProperties.GetAutomationId(root) == id) return target;
        if (root is ItemsControl items && items.ItemsSource == null)
        {
            var match = items.Items.OfType<DependencyObject>().Select(child => Find<T>(child, id)).FirstOrDefault(found => found != null);
            if (match != null) return match;
        }
        return LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>().Select(child => Find<T>(child, id)).FirstOrDefault(found => found != null);
    }

    static void Pump(Window window, Action start, Func<bool> finished, int seconds = 20)
    {
        var frame = new DispatcherFrame();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (_, _) => { if (finished() || watch.Elapsed > TimeSpan.FromSeconds(seconds)) frame.Continue = false; };
        window.Dispatcher.BeginInvoke(start);
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        Assert.True(finished());
    }

    sealed class FixtureDashboard(bool installed = true) : IDashboardBackend
    {
        Settings settings = new() { ScanHealthDays = 23 };
        internal string[] LastCommand { get; private set; } = [];
        public bool Installed => installed;
        public bool Administrator => installed;
        public (bool Settings, bool Offline, bool Restart, bool Cleanup, bool Automation) Features => MaintenanceCommands.Features;
        public Summary Last() => new(DateTimeOffset.UtcNow, [], [], null) { Preferences = settings };
        public (Summary Snapshot, List<Result>? Plan) Collect(bool preview, CancellationToken cancel, IProgress<(int Percent, string Stage)>? progress = null) => (Last(), null);
        public DashboardResponse Execute(string[] args, bool preview, Func<string, bool> confirm, IProgress<string> progress)
        {
            LastCommand = args;
            if (preview && args is ["cleanup", "UserTemp"])
                return new(0, [new("User temporary files", "Estimate", "Read-only estimate from the test fixture", "Fixture")]);
            if (args is ["configure", var key, var value] && !preview)
            {
                if (!confirm($"Change machine setting {key} to {value}?")) return new(6, []);
                settings = SettingsEditor.Change(settings, key, value);
            }
            return new(0, [], settings);
        }
        public int ReadTheme() => 0;
        public Result? Journal { get; set; }
        public ShellPrefs ReadShell() => new(RunAtLogon: false, Language: "en-US");
        public void SaveTheme(int theme) { }
        public string Export(Summary summary, string path) => throw new InvalidOperationException();
    }

    // Explicitly opt in on an ordinary Windows account. No settings, export or action controls invoked.
    static void CheckDashboard(MainWindow window)
    {
        Assert.False(Install.Admin);
        Assert.False(Install.Installed);
        // A live smoke test must not replace the interactive user's saved check.
        Pump(window, () => _ = window.Collect(true), () => !window.IsBusy, 75);
        window.SelectPage("Storage");
        var mode = (TextBlock)window.FindName("ModeLabel");
        Assert.Equal(Loc.T("Portable copy · read only"), mode.Text);
        Assert.Contains(window.AssessmentChecks, evidence => evidence.Module == "SMART");
    }
    class RestartFixture : IRestartSystem
    {
        public int Reads;
        public bool ReturnUser;
        public RestartFacts Read() => new(DateTimeOffset.UtcNow, DateTime.Today, TimeSpan.FromDays(20), false,
            new(true, false, true, false, false, true, false, false), ReturnUser && Reads++ == 0 ? [] : [new(3, "a", true, false, TimeSpan.FromHours(2))], "boot");
        public Consent? Ask(Session user, Guid id, string boot) => null;
        public bool RequestNonForcedRestart() => throw new InvalidOperationException("Unauthorized restart");
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeferFailedApprovalOrNewSession(bool user)
    {
        Settings c = new() { RestartDays = 7, WindowStart = new(22, 0), WindowEnd = new(4, 0) };
        var result = await Restarts.Run(c, new RestartFixture { ReturnUser = user }, TimeProvider.System, CancellationToken.None);
        Assert.Equal(Permit.Defer, result.Permit);
    }
    [Fact]
    public void RecheckDoesNotClearCriticalTrend()
    {
        var i = new Inventory();
        History h = new();
        h.Trends.Add(new("SMART", "d", Health.Unknown, "fixture", "", i.Captured.AddDays(-1), Metrics: new() { { "ReadErrorsUncorrected", 1 } }));
        i.Add("SMART", "d", Health.Unknown, "fixture", "", metrics: new() { { "ReadErrorsUncorrected", 2 } });
        i.Compare(h);
        Assert.Contains(i.Checks, x => x.Health == Health.Critical);
    }
    // An old uncorrectable error is a warning. A new one stays critical for 30 days, not just until the next check.
    [Fact]
    public void NewLostDataStaysCriticalForThirtyDays()
    {
        var i = new Inventory();
        History h = new();
        Evidence Reading(DateTimeOffset at, double count, Health health = Health.Warning) =>
            new("SMART", "d", health, "fixture", "", at, Metrics: new() { { "ReadErrorsUncorrected", count } });
        h.Trends.Add(Reading(i.Captured.AddDays(-10), 1));
        h.Trends.Add(Reading(i.Captured.AddDays(-5), 2));
        h.Trends.Add(Reading(i.Captured.AddDays(-1), 2));
        i.Checks.Add(Reading(i.Captured, 2));
        i.Compare(h);
        Assert.True(i.For(new(Job.Sfc), new(), i.Captured).CriticalDisk);
        var later = new Inventory { Captured = i.Captured.AddDays(25) };
        later.Checks.Add(Reading(later.Captured, 2));
        later.Compare(h);
        Assert.False(later.For(new(Job.Sfc), new(), later.Captured).CriticalDisk);
        // An older critical reading is settled by a later complete one that is not critical.
        History held = new();
        held.Trends.Add(Reading(i.Captured.AddDays(-1), 5, Health.Critical));
        Assert.Single(held.CriticalHolds(i.Captured));
        held.Trends.Add(new("SMART", "d", Health.Unknown, "fixture", "Counters not exposed", i.Captured));
        Assert.Single(held.CriticalHolds(i.Captured));
        held.Trends.Add(Reading(i.Captured, 5));
        Assert.Empty(held.CriticalHolds(i.Captured.AddMinutes(1)));
    }
    // A step cut off by a shutdown becomes a failure with a retry, not a hold that stops all maintenance.
    [Fact]
    public void UnfinishedStepBecomesARetry()
    {
        var fixture = Directory.CreateTempSubdirectory("WinSteady-fixture-");
        try
        {
            var store = new SecureStore(fixture.FullName);
            store.Put("history.json", new History());
            Assert.Null(store.Abandon(new(), DateTimeOffset.UtcNow));
            var running = new Result(new(Job.RestoreHealth), Outcome.Running, Health.Unknown, "Verification pending") { Started = DateTimeOffset.UtcNow.AddMinutes(-5) };
            store.Begin(running);
            Assert.Throws<InvalidDataException>(() => store.Load());
            var done = store.Abandon(new(), DateTimeOffset.UtcNow);
            Assert.Equal(Outcome.Failed, done!.Status);
            var h = store.Load();
            var stamp = h.Get(new(Job.RestoreHealth));
            Assert.NotNull(stamp.Retry);
            Assert.False(WinSteady.Core.Calendar.AutomaticHold(stamp, new(), DateTimeOffset.UtcNow.AddHours(1)));
            Assert.Equal(running.Started, h.SfcOwed);
            Assert.Empty(h.Outstanding());
        }
        finally { fixture.Delete(true); }
    }
    // A damaged history falls back to the copy from the previous save instead of stopping every run.
    [Fact]
    public void DamagedHistoryUsesThePreviousCopy()
    {
        var fixture = Directory.CreateTempSubdirectory("WinSteady-fixture-");
        try
        {
            var store = new SecureStore(fixture.FullName);
            var first = new History { Catchups = 1 };
            store.Put("history.json", first);
            store.Put("history.json", new History { Catchups = 2 });
            File.WriteAllText(Path.Combine(fixture.FullName, "history.json"), "{\"Version\":1,");
            Assert.Equal(1, store.Load().Catchups);
            File.WriteAllText(Path.Combine(fixture.FullName, "history.json.last"), "broken");
            Assert.ThrowsAny<Exception>(() => store.Load());
            store.Put("settings.json", new Settings { RetryLimit = 2 });
            store.Put("settings.json", new Settings { RetryLimit = 1 });
            File.WriteAllText(Path.Combine(fixture.FullName, "settings.json"), "");
            Assert.Equal(2, store.Read<Settings>("settings.json").RetryLimit);
            // Settings that read but are out of range (RetryLimit 9) also fall back, first to the copy, then to the defaults.
            File.WriteAllText(Path.Combine(fixture.FullName, "settings.json"), System.Text.Json.JsonSerializer.Serialize(new Settings { RetryLimit = 9 }, Wire.Options));
            Assert.Equal(2, store.Read<Settings>("settings.json").RetryLimit);
            File.WriteAllText(Path.Combine(fixture.FullName, "settings.json.last"), "broken");
            Assert.Equal(new Settings().RetryLimit, store.Read<Settings>("settings.json").RetryLimit);
        }
        finally { fixture.Delete(true); }
    }
    // A clock moved back during a job must not leave an invalid history.
    [Fact]
    public void ClockMovedBackKeepsHistoryValid()
    {
        var h = new History();
        var now = DateTimeOffset.UtcNow;
        h.Record(new(new(Job.Sfc), Outcome.Completed, Health.Healthy, "") { Started = now, Ended = now.AddMinutes(-3) }, TimeZoneInfo.Utc, new());
        Assert.Equal(now, h.Recent.Single().Ended);
    }
    [Fact]
    public void RecordRedaction()
    {
        var fixture = Directory.CreateTempSubdirectory("WinSteady-fixture-");
        try
        {
            var store = new SecureStore(fixture.FullName);
            store.Log(new(new(Job.QuickRecovery, "private-key"), Outcome.Failed, Health.Unknown, "password=private-key"));
            var log = File.ReadAllText(Assert.Single(Directory.GetFiles(fixture.FullName)));
            Assert.DoesNotContain("private-key", log);
        }
        finally { fixture.Delete(true); }
    }
}
