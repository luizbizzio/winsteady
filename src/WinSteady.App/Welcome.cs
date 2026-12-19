using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using WinSteady.Core;

namespace WinSteady.App;

public partial class MainWindow
{
    // One thing the guide asks about. A null Values list means an on/off switch.
    sealed record GuideItem(string Key, string Label, string[]? Values, string Recommended, string Current, string? Note = null)
    {
        public bool IsSwitch => Values == null;
    }

    sealed record GuideStep(string Title, string Detail, GuideItem[] Items);

    static readonly string[] DayChoices = ["0", "1", "2", "3", "7", "14", "30"];
    static readonly string[] RestartChoices = ["0", "7", "14", "30"];
    static readonly string[] RepairChoices = [RestoreSchedule.Smart, RestoreSchedule.Weekly, RestoreSchedule.Monthly, RestoreSchedule.ManualOnly];

    string CurrentSetting(string key) => currentSettings is not { } s ? "" : key switch
    {
        "ScanHealthDays" => s.ScanHealthDays.ToString(CultureInfo.InvariantCulture),
        "SfcDays" => s.SfcDays.ToString(CultureInfo.InvariantCulture),
        "CheckDiskDays" => s.CheckDiskDays.ToString(CultureInfo.InvariantCulture),
        "RetrimDays" => s.RetrimDays.ToString(CultureInfo.InvariantCulture),
        "DefragDays" => s.DefragDays.ToString(CultureInfo.InvariantCulture),
        "ComponentCleanupDays" => s.ComponentCleanupDays.ToString(CultureInfo.InvariantCulture),
        "CleanupDays" => (s.CleanupDays ?? 0).ToString(CultureInfo.InvariantCulture),
        "RestoreHealthPolicy" => s.RestoreHealthPolicy,
        "Maintenance" => s.Maintenance.ToString("HH:mm", CultureInfo.InvariantCulture),
        "WeeklyDays" => s.WeeklyDays.ToString(CultureInfo.InvariantCulture),
        "RestartDays" => s.RestartDays.ToString(CultureInfo.InvariantCulture),
        "RestorePoints" => s.RestorePoints ? "true" : "false",
        "NotifySuccess" => s.NotifySuccess ? "true" : "false",
        _ => ""
    };

    GuideStep[] BuildGuide()
    {
        var checks = summary?.Checks ?? [];
        var steps = new List<GuideStep>();
        GuideItem Pref(string key, string label, string[] values, string recommended) => new(key, label, values, recommended, CurrentSetting(key));
        GuideItem Switch(string key, string label, bool recommended, string current, string? note = null) => new(key, label, null, recommended ? "true" : "false", current, note);
        string Bool(bool value) => value ? "true" : "false";

        // Everything that lives in Maintenance, then the notification and administrator choices.
        string[] hours = [.. Enumerable.Range(0, 24).Select(h => $"{h:00}:00")];
        steps.Add(new("Automatic maintenance", "WinSteady checks your PC every day and runs routine upkeep in the background. You can change the schedule later.",
            [Switch("schedule", "Run maintenance automatically", true, Bool(currentSettings?.Automatic ?? true)),
             .. currentSettings != null ? [Pref("Maintenance", "Daily time", hours, "06:00")] : Array.Empty<GuideItem>()]));
        if (currentSettings != null)
        {
            steps.Add(new("Routines", "How often each routine runs. You can still run any of them yourself from Maintenance.",
            [
                Pref("SfcDays", "Check system files", DayChoices, "3"),
                Pref("ScanHealthDays", "Scan Windows components", DayChoices, "3"),
                Pref("RestoreHealthPolicy", "Repair Windows components", RepairChoices, RestoreSchedule.Smart),
                Pref("CheckDiskDays", "Scan system drive", DayChoices, "14"),
                .. HasSsd ? [Pref("RetrimDays", "Trim system SSD", DayChoices, "3")] : Array.Empty<GuideItem>(),
                .. HasHardDisk ? [Pref("DefragDays", "Optimize hard drive", DayChoices, "30")] : Array.Empty<GuideItem>(),
                Pref("ComponentCleanupDays", "Clean Windows components", DayChoices, "30"),
                Pref("CleanupDays", "Temporary file cleanup", DayChoices, "7")
            ]));
            steps.Add(new("Recovery", "WinSteady asks Windows for a restore point on a schedule, so you can take the PC back to an earlier state if something goes wrong.",
            [
                Switch("RestorePoints", "Restore points", true, CurrentSetting("RestorePoints")),
                Pref("WeeklyDays", "Restore point frequency", ["7", "14", "30"], "14")
            ]));
            if (backend.Features.Restart) steps.Add(new("Scheduled restart", "Restarts the PC inside the configured window after it has been idle, with a countdown you can cancel. Review the window and countdown in Maintenance.",
                [Pref("RestartDays", "Restart the PC", RestartChoices, "0")]));
        }
        var hibernation = checks.FirstOrDefault(e => e.Module == "Hibernation")?.Metrics;
        var powerItems = new List<GuideItem>();
        if (backend.Features.Settings && hibernation != null && currentSettings != null)
        {
            bool full = hibernation.GetValueOrDefault("Full") != 0;
            powerItems.Add(Switch("hibernateFull", "Full hibernation", true, Bool(full), "Needs extra disk space."));
            bool laptop = WinSteady.Windows.PowerState.HasBattery();
            powerItems.Add(Switch("hibernateAc", laptop ? "Hibernate when plugged in" : "Hibernate after sleep", true, Bool(hibernation.GetValueOrDefault("AcSeconds") > 0), Loc.T("After {0} min asleep.", currentSettings.HibernateMinutes)));
            if (laptop) powerItems.Add(Switch("hibernateDc", "Hibernate on battery", true, Bool(hibernation.GetValueOrDefault("DcSeconds") > 0), Loc.T("After {0} min asleep.", currentSettings.HibernateBatteryMinutes)));
        }
        if (backend.Features.Settings && checks.FirstOrDefault(e => e.Module == "Fast Startup")?.Metrics?.GetValueOrDefault("Enabled") is { } startup)
            powerItems.Add(Switch("faststartup", "Full shutdown", true, Bool(startup == 0), "Turns Fast Startup off."));
        if (powerItems.Count != 0)
            steps.Add(new("Power", "Hibernation saves your session to disk when the PC sleeps for a while. Full shutdown makes Windows start clean every time, because Fast Startup can pile up errors, leave updates half applied and cause trouble with drivers and dual boot.", [.. powerItems]));
        var trim = checks.FirstOrDefault(e => e.Module == "TRIM");
        if (backend.Features.Settings && trim is { Health: Health.Healthy or Health.Warning or Health.Critical })
            steps.Add(new("SSD", "TRIM lets Windows tell the drive which space is free. WinSteady only turns it on.",
                [Switch("trim", "TRIM", true, Bool(trim.Health == Health.Healthy), trim.Health == Health.Healthy ? "Already on." : null)]));
        if (backend.Features.Automation && currentSettings != null)
            steps.Add(new("Notifications", "Get a message when maintenance finishes without problems. Problems are always shown.", [Switch("NotifySuccess", "Notify when maintenance succeeds", false, CurrentSetting("NotifySuccess"))]));
        return [.. steps];
    }

    // The same icons the app uses for these settings.
    static string GuideIcon(string key) => key switch
    {
        "schedule" or "Maintenance" => "\uE787", "SfcDays" => "\uE8A5", "ScanHealthDays" => "\uE721", "RestoreHealthPolicy" => "\uE90F",
        "CheckDiskDays" => "\uEDA2", "RetrimDays" or "trim" => "\uE950", "DefragDays" => "\uE8B7", "CleanupDays" => "\uE74D", "ComponentCleanupDays" => "\uE7B8", "RestorePoints" or "WeeklyDays" => "\uE777",
        "RestartDays" => "\uE72C", "hibernateFull" => "\uE708", "hibernateAc" => PlugIcon, "hibernateDc" => "\uEBA0", "faststartup" => "\uE7E8",
        "NotifySuccess" => "\uEA8F", _ => "\uE946"
    };

    string GuideLabel(GuideItem item, string value) => Loc.T(item.IsSwitch ? value == "true" ? "On" : "Off" : Presentation.FormatSaved(item.Key, value));

    // First-run guide: full page, nothing changes until the last screen is approved.
    async void ShowWelcome()
    {
        if (WelcomeLayer.Visibility == Visibility.Visible) return;
        bool needsAdministrator = backend.Installed && !backend.Administrator && !DesignMode;
        // Cover the dashboard at once, so it never shows for a moment while the guide waits for the saved settings.
        WelcomeLayer.Child = null;
        WelcomeLayer.Visibility = Visibility.Visible;
        var failed = new List<string>();
        async Task ReadSaved()
        {
            try
            {
                var response = await Task.Run(() => backend.Execute(["configure"], true, _ => false, new Progress<string>()));
                currentSettings = response.Code == 0 ? response.Settings : null;
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException or System.IO.InvalidDataException or System.Text.Json.JsonException)
            { currentSettings = null; }
            protectedSettingsLoaded = currentSettings != null;
            if (currentSettings == null) failed.Add("Settings");
            else if (!backend.ScheduleVerified(currentSettings)) failed.Add("Schedule synchronization pending");
        }
        if (!needsAdministrator && !DesignMode && backend.Installed) await ReadSaved();
        var steps = needsAdministrator || failed.Count != 0 ? [] : BuildGuide();
        var answers = steps.SelectMany(s => s.Items).ToDictionary(i => i.Key, i => i.Recommended);
        int index = failed.Count == 0 ? 0 : steps.Length + 1;
        bool applying = false;
        var host = new StackPanel { MaxWidth = 560, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(32) };
        var scroller = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = host };
        WelcomeLayer.Child = scroller;
        WelcomeLayer.Visibility = Visibility.Visible;
        void Close()
        {
            WelcomeLayer.Visibility = Visibility.Collapsed;
            WelcomeLayer.Child = null;
            if (failed.Count == 0) try { backend.SaveSetupDone(); } catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
            Render();
            Heading.Focus();
        }

        List<(GuideItem Item, string To)> Changes() => steps.SelectMany(s => s.Items)
            .Where(i => answers[i.Key] != i.Current && !(i.Key == "trim" && i.Current == "true")).Select(i => (i, answers[i.Key])).ToList();

        void Header(string title, string detail, int position)
        {
            host.Children.Add(Text("WinSteady", 15, "Muted", FontWeights.SemiBold));
            var dots = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 26) };
            for (int n = 0; n <= steps.Length; n++)
            {
                var dot = new System.Windows.Shapes.Rectangle { Width = n == position ? 28 : 12, Height = 4, RadiusX = 2, RadiusY = 2, Margin = new Thickness(0, 0, 6, 0) };
                dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, n == position ? "Accent" : "Line");
                dots.Children.Add(dot);
            }
            if (steps.Length != 0) host.Children.Add(dots);
            host.Children.Add(Text(title, 30, weight: FontWeights.SemiBold, margin: steps.Length == 0 ? new Thickness(0, 26, 0, 0) : default));
            host.Children.Add(Text(detail, 15, "Muted", margin: new Thickness(0, 12, 0, 26)));
        }

        UIElement Row(GuideItem item)
        {
            FrameworkElement control;
            if (item.IsSwitch)
            {
                var toggle = new CheckBox { Style = (Style)FindResource("SettingsSwitch"), IsChecked = answers[item.Key] == "true", VerticalAlignment = VerticalAlignment.Center };
                toggle.Checked += (_, _) => answers[item.Key] = "true";
                toggle.Unchecked += (_, _) => answers[item.Key] = "false";
                control = toggle;
            }
            else
            {
                var choices = item.Values!.Select(v => new Choice(GuideLabel(item, v), v)).ToArray();
                var box = new ComboBox { ItemsSource = choices, DisplayMemberPath = nameof(Choice.Label), SelectedValuePath = nameof(Choice.Value), SelectedValue = answers[item.Key],
                    Width = 190, MinHeight = 32, VerticalAlignment = VerticalAlignment.Center };
                box.SelectionChanged += (_, _) => { if (box.SelectedValue is string v) answers[item.Key] = v; };
                control = box;
            }
            AutomationProperties.SetName(control, Loc.T(item.Label));
            AutomationProperties.SetAutomationId(control, $"Welcome-{item.Key}");
            var caption = new StackPanel();
            caption.Children.Add(Text(item.Label));
            // The administrator choice is personal, so it carries no recommendation.
            string rec = Loc.T("Recommended: {0}", GuideLabel(item, item.Recommended)) + (item.Note != null ? " · " + Loc.T(item.Note) : "");
            if (rec.Length != 0) caption.Children.Add(Text(rec, 12, "Muted", margin: new Thickness(0, 2, 0, 0)));
            return Aligned(WithIcon(GuideIcon(item.Key), caption), control);
        }

        UIElement Buttons(bool last, string primaryLabel, Action primary, bool skipVisible)
        {
            var line = new DockPanel { Margin = new Thickness(0, 28, 0, 0) };
            if (skipVisible)
            {
                var skip = Button("Use recommended", () => { foreach (var item in steps.SelectMany(s => s.Items)) answers[item.Key] = item.Recommended; index = steps.Length; Draw(); }, id: "WelcomeRecommended");
                DockPanel.SetDock(skip, Dock.Left);
                line.Children.Add(skip);
            }
            var right = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
            if (index > 0 && index <= steps.Length && !applying) { var back = Button("Back", () => { index--; Draw(); }, id: "WelcomeBack"); back.Margin = new Thickness(0, 0, 8, 0); right.Children.Add(back); }
            right.Children.Add(Button(primaryLabel, primary, id: "WelcomeNext", primary: true));
            line.Children.Add(right);
            return line;
        }

        async Task Apply()
        {
            applying = true;
            var changes = Changes();
            Draw();
            foreach (var (item, to) in changes)
            {
                bool ok;
                switch (item.Key)
                {
                    case "faststartup":
                        ok = await RunGuideAction("Power", a => a.Arguments is ["faststartup", var mode] && mode == (to == "true" ? "disable" : "enable"));
                        break;
                    case "hibernateFull":
                        ok = await RunGuideAction("Power", a => !a.Preview && (to == "true" ? a.Arguments is ["hibernate", "full"] : a.Arguments is ["rollback", "type"]));
                        break;
                    case "hibernateAc" or "hibernateDc":
                        string side = item.Key == "hibernateAc" ? "ac" : "dc";
                        ok = await RunGuideAction("Power", a => !a.Preview && (to == "true" ? a.Arguments is ["hibernate", var s] && s == side : a.Arguments is ["rollback", var r] && r == side));
                        break;
                    case "trim":
                        ok = await RunGuideAction("Storage", a => a.Arguments is ["trim", "enable"] && !a.Preview);
                        break;
                    default:
                        var choice = GuidePreference(item.Key, backend.Features);
                        ok = choice is { } edit && await CommitEdit(edit.Page, edit.Action, to)
                            && currentSettings is { } saved && DashboardModel.PreferenceValue(saved, edit.Action.Preference!) == to;
                        break;
                }
                if (!ok) failed.Add(Loc.T(item.Label));
            }
            if (!DesignMode && backend.Installed)
            {
                await ReadSaved();
                if (currentSettings is { } savedSettings)
                    foreach (var (item, to) in changes)
                        if (GuidePreference(item.Key, backend.Features) is { } edit &&
                            DashboardModel.PreferenceValue(savedSettings, edit.Action.Preference!) != to &&
                            !failed.Contains(Loc.T(item.Label))) failed.Add(Loc.T(item.Label));
            }
            applying = false;
            index = steps.Length + 1;
            Draw();
        }

        void Draw()
        {
            host.Children.Clear();
            if (needsAdministrator)
            {
                Header("Set up WinSteady", "To apply the recommended settings, WinSteady needs administrator access. Windows will ask for your permission once, then this guide continues.", 0);
                var line = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
                var authorize = Button("Authorize", () => OpenAdministrator(this, new RoutedEventArgs()), id: "WelcomeAuthorize", primary: true);
                authorize.Margin = new Thickness(0, 0, 8, 0);
                line.Children.Add(authorize);
                line.Children.Add(Button("Skip for now", Close, id: "WelcomeSkip"));
                host.Children.Add(line);
                return;
            }
            if (index > steps.Length)
            {
                if (failed.Count > 0) Header("Could not verify these choices", string.Join(", ", failed), steps.Length);
                else Header("You're all set", "Your choices are applied. You can change any of them later on the page where they live, or reopen this guide from Settings.", steps.Length);
                host.Children.Add(Buttons(true, "Open WinSteady", Close, false));
                return;
            }
            if (index == steps.Length)
            {
                var changes = Changes();
                Header(applying ? "Applying…" : "Review", applying ? "This only takes a moment." : changes.Count == 0 ? "Everything already matches the recommended setup. Nothing needs to change." : "These changes will be made when you apply.", index);
                if (changes.Count != 0)
                    host.Children.Add(RowGroup(changes.Select(c => Aligned(Text(c.Item.Label), Text($"{GuideLabel(c.Item, c.Item.Current.Length == 0 ? "false" : c.Item.Current)} → {GuideLabel(c.Item, c.To)}", 13, "Muted")))));
                if (!applying) host.Children.Add(Buttons(true, changes.Count == 0 ? "Finish" : "Apply", async () => { if (changes.Count == 0) Close(); else await Apply(); }, false));
                return;
            }
            var step = steps[index];
            Header(step.Title, step.Detail, index);
            host.Children.Add(RowGroup(step.Items.Select(Row)));
            host.Children.Add(Buttons(false, "Next", () => { index++; Draw(); }, true));
        }
        Draw();
    }

    internal static (string Page, DashboardAction Action)? GuidePreference(string key, (bool, bool, bool, bool, bool) features)
    {
        string preference = key == "schedule" ? "Automatic" : key;
        foreach (var page in DashboardModel.Sections.Keys)
            if (DashboardModel.Actions(page, true, features).FirstOrDefault(a => a.Preference == preference) is { } action)
                return (page, action);
        return null;
    }

    async Task<bool> RunGuideAction(string page, Func<DashboardAction, bool> match)
    {
        return PageActions(page).FirstOrDefault(match) is { } action && await DispatchAction(page, action, null, report: false, editorGesture: false);
    }
}
