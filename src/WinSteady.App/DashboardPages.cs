using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using WinSteady.Core;

namespace WinSteady.App;

public partial class MainWindow
{
    static readonly string[] CategoryPages = ["Windows integrity", "Storage", "Hardware", "Windows Update", "Power", "Recovery", "Security"];
    static readonly TimeSpan EvidenceLifetime = TimeSpan.FromHours(32);
    Evidence[] Checks(string page) => Presentation.EvidenceFor(page, summary?.Checks ?? []).ToArray();
    Result? LatestIntegrityRun => Presentation.LatestIntegrityRun(operationHistory ?? summary?.History ?? []);
    bool UnverifiedIntegrity => unverifiedIntegrityAttempt != null || LatestIntegrityRun is { Success: false };
    // Hard drive optimization only makes sense when a hard disk is present.
    bool HasHardDisk => (summary?.Checks ?? []).Any(e => e.Module == "Mapping" && e.Metrics?.GetValueOrDefault("Ssd") == 0);
    bool HasSsd => (summary?.Checks ?? []).Any(e => e.Module == "Mapping" && e.Metrics?.GetValueOrDefault("Ssd") == 1);
    IEnumerable<Routine> ActiveRoutines => Routines.Where(r => r.Job == Job.Defrag ? HasHardDisk : r.Job != Job.Retrim || HasSsd || !HasHardDisk);
    DashboardAction[] PageActions(string page)
    {
        var actions = DashboardModel.Actions(page, backend.Installed, backend.Features);
        return actions;
    }

    void ComposePage(string page)
    {
        themePicker = null;
        if (backend.Installed && page is "Maintenance" or "Recovery" or "Power" or "Cleanup" or "History") PolicyAccess();
        switch (page)
        {
            case "Overview": Overview(); break;
            case "Maintenance": Maintenance(); break;
            case "Storage": Storage(); break;
            case "History": History(); break;
            case "Settings": Preferences(); break;
            case "About": About(); break;
        }
    }

    static readonly (string Name, string Icon, string Page, string[] Modules)[] OverviewReadings =
    [
        ("Windows integrity", "\uE9F9", "Windows integrity", ["ScanHealth", "Sfc", "CheckDisk", "RestoreHealth"]),
        ("Protection", "\uEA18", "Security", ["Antivirus", "Defender", "Encryption"]),
        ("Free space", "\uEDA2", "Storage", ["Free space"]),
        ("Drive health", "\uE950", "Storage", ["SMART", "Disk", "Storage events", "Storage event"]),
        ("Hardware", "\uE7F4", "Hardware", ["Devices", "Hardware", "BugCheck", "Unexpected shutdown", "Drivers"]),
        ("Windows Update", "\uE895", "Windows Update", ["Updates", "Servicing", "Restart"]),
        ("Power", "\uE7E8", "Power", ["Power", "Battery"]),
        ("Recovery", "\uE777", "Recovery", ["WinRE", "System Protection", "Restore points"])
    ];

    // How much a row that does nothing right now fades. Its text and boxes must stay readable on a white card.
    const double OffRow = 0.75;

    // A dismissal changes what counts, so the report is read again and every badge follows.
    void Requiet()
    {
        try { if (backend.Last() is { } last) summary = Readable.Apply(last); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException or System.Text.Json.JsonException) { }
        Render();
        UpdateTrayText();
    }

    void Overview()
    {
        var now = DateTimeOffset.UtcNow;
        Health coverage = Presentation.Coverage(summary, now);
        // Background readings that are never shown (uptime, writer health...) do not make the headline say checks failed:
        // when every area shown below has a current reading, the PC is fine.
        if (coverage == Health.Unknown && summary != null && summary.Created <= now && now - summary.Created <= EvidenceLifetime &&
            OverviewReadings.All(r => Presentation.OverviewReading(summary.Checks, r.Modules, now) is { } x &&
                x.Health is not (Health.Unknown or Health.Warning or Health.Critical) && !x.Expired(now)))
            coverage = Health.Healthy;
        // An operation that stopped or failed is not a health reading, but it still needs a look.
        var stopped = (operationHistory ?? summary?.History ?? []).OrderByDescending(r => r.Started)
            .GroupBy(r => r.Action.Job).Select(g => g.First()).Where(r => r.Status is Outcome.Interrupted or Outcome.Failed && !Retried(r))
            .OrderByDescending(r => r.Started).FirstOrDefault();

        var (headline, explanation) = coverage switch
        {
            Health.Critical => ("Critical problem found", "Back up your important files before making changes."),
            Health.Warning => ("Your PC needs attention", "Review the findings below."),
            Health.Healthy when stopped != null => (Stopped(stopped), "Check History before running it again."),
            Health.Healthy when UnverifiedIntegrity => ("Last check was healthy", "Run a new check to confirm it."),
            Health.Healthy => ("Everything looks good", ""),
            _ when summary == null => ("Check your PC", "Run a check to see how it is doing. Nothing is changed."),
            _ => ("Some checks could not run", "Run a new check to fill in the gaps.")
        };
        var colors = HealthStyle(coverage == Health.Healthy && stopped != null && !checking ? Health.Warning : coverage == Health.Healthy && UnverifiedIntegrity || checking ? Health.Unknown : coverage);
        var hero = new StackPanel();
        var message = new DockPanel { LastChildFill = true };
        var emblem = Glyph(checking ? "\uE895" : colors.Icon, 30, colors.Ink);
        emblem.Margin = new Thickness(2, 0, 16, 0);
        if (checking)
        {
            emblem.RenderTransformOrigin = new Point(0.5, 0.5);
            var turn = new System.Windows.Media.RotateTransform();
            emblem.RenderTransform = turn;
            turn.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.4))
                { RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever });
        }
        DockPanel.SetDock(emblem, Dock.Left);
        message.Children.Add(emblem);
        var copy = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        UIElement action;
        heroPercent = heroStage = null;
        heroBar = null;
        if (checking)
        {
            copy.Children.Add(Text("Checking your PC", 21, weight: FontWeights.SemiBold));
            heroStage = Text(checkStage, 12, "Muted", margin: new Thickness(0, 2, 0, 0));
            copy.Children.Add(heroStage);
            heroPercent = Text($"{checkPercent}%", 21, weight: FontWeights.SemiBold);
            heroPercent.VerticalAlignment = VerticalAlignment.Center;
            heroPercent.Margin = new Thickness(0, 0, 14, 0);
            var stop = Button("Cancel", () => active?.Cancel(), id: "CancelCheck");
            var tail = new StackPanel { Orientation = Orientation.Horizontal };
            tail.Children.Add(heroPercent);
            tail.Children.Add(stop);
            action = tail;
        }
        else
        {
            copy.Children.Add(Text(headline, 21, weight: FontWeights.SemiBold));
            if (explanation.Length != 0) copy.Children.Add(Text(explanation, 12, "Muted", margin: new Thickness(0, 2, 0, 0)));
            if (summary != null)
                copy.Children.Add(Text(Loc.T("Last checked · {0}", Presentation.Time(summary.Created)), 12, "Muted", margin: new Thickness(0, 3, 0, 0)));
            var facts = new List<string>();
            if (Presentation.OverviewReading(summary?.Checks ?? [], ["Windows"], now) is { } platform) facts.Add(platform.Detail);
            if (Presentation.OverviewReading(summary?.Checks ?? [], ["Full boot"], now) is { } boot) facts.Add(Loc.T("Last full boot {0}", boot.Detail));
            if (facts.Count != 0) copy.Children.Add(Text(string.Join(" · ", facts), 12, "Muted", margin: new Thickness(0, 2, 0, 0)));
            action = Button("Check now", async () => await Collect(false), id: "CheckNow", primary: true);
        }
        message.Children.Add(copy);
        hero.Children.Add(Aligned(message, action, minimum: 200));
        if (checking)
        {
            heroBar = new ProgressBar { Height = 6, Minimum = 0, Maximum = 100, Value = checkPercent, Margin = new Thickness(0, 14, 0, 0) };
            heroBar.SetResourceReference(System.Windows.Controls.Primitives.RangeBase.ForegroundProperty, "Accent");
            AutomationProperties.SetName(heroBar, "Check progress");
            hero.Children.Add(heroBar);
        }
        // The status card is tinted by health and larger than the category tiles so the verdict reads first.
        var heroCard = Surface(hero, colors.Background, padding: 18, radius: 8);
        heroCard.MinHeight = 104;
        hero.VerticalAlignment = VerticalAlignment.Center;
        heroCard.BorderThickness = new Thickness(4, 0, 0, 0);
        heroCard.SetResourceReference(Border.BorderBrushProperty, colors.Ink);
        Add(heroCard);

        if (resolved.Length != 0)
        {
            var done = new DockPanel { LastChildFill = true };
            var tick = Glyph("\uE73E", 18, "GoodInk");
            tick.Margin = new Thickness(0, 1, 12, 0);
            tick.VerticalAlignment = VerticalAlignment.Top;
            DockPanel.SetDock(tick, Dock.Left);
            done.Children.Add(tick);
            var said = new StackPanel();
            said.Children.Add(Text("Fixed since the last check", 14, weight: FontWeights.SemiBold));
            string names = string.Join(", ", resolved.Select(Loc.T));
            said.Children.Add(Text(resolved.Length == 1 ? Loc.T("{0} is back to normal.", names) : Loc.T("{0} are back to normal.", names), 13, "Muted", margin: new Thickness(0, 2, 0, 0)));
            done.Children.Add(said);
            var dismiss = Button("Dismiss", () => { resolved = []; Render(); });
            var banner = Surface(Aligned(done, dismiss), "GoodSurface");
            banner.Margin = new Thickness(0, 0, 0, 8);
            Add(banner);
        }

        // Say what WinSteady fixed recently, so its value is visible without opening History.
        var helped = (operationHistory ?? summary?.History ?? []).Where(r => r.Status == Outcome.Repaired && r.Started > DateTimeOffset.Now.AddDays(-3))
            .OrderByDescending(r => r.Started).FirstOrDefault();
        UIElement? helpedRow = null;
        if (helped != null)
        {
            var note = new StackPanel();
            note.Children.Add(Text(Loc.T("{0} fixed a problem", Loc.T(Presentation.JobLabel(helped.Action.Job))), 14, weight: FontWeights.SemiBold));
            string said = Readable.Detail(helped.Detail ?? "").Split('\n')[0].Split(". ")[0].Trim().TrimEnd('.');
            if (said.Length != 0) note.Children.Add(Text(said + ".", 13, "Muted", margin: new Thickness(0, 2, 0, 0)));
            note.Children.Add(Text(Presentation.Time(helped.Ended ?? helped.Started), 12, "Muted", margin: new Thickness(0, 2, 0, 0)));
            var seen = Button("Details", () => SelectPage("History"));
            helpedRow = Aligned(WithIcon("\uE73E", note), seen);
        }

        if (stopped != null && coverage != Health.Healthy)
        {
            var said = new StackPanel();
            said.Children.Add(StatusTitle(Stopped(stopped), "", "WarnInk", "\uE7BA"));
            said.Children.Add(Text("Check History before running it again.", 13, "Muted", margin: new Thickness(26, 2, 0, 0)));
            var banner = Surface(Aligned(said, Button("Open History", () => SelectPage("History"))), "WarnSurface");
            banner.Margin = new Thickness(0, 0, 0, 8);
            Add(banner);
        }

        var priorities = Dismissals.Visible(summary?.Checks ?? []).Where(e => e.Health is Health.Warning or Health.Critical)
            .OrderBy(e => Rank(e.Health)).ThenByDescending(e => e.Observed).GroupBy(e => e.Module).ToArray();
        if (priorities.Length != 0)
        {
            var alerts = Group("Needs attention");
            var rows = new List<UIElement>();
            foreach (var group in priorities.Take(4))
            {
                var evidence = group.First();
                string destination = CategoryPages.FirstOrDefault(name => DashboardModel.Sections[name].Contains(evidence.Module)) ?? "History";
                var alert = new StackPanel();
                var name = Presentation.EvidenceLabel(evidence.Module);
                alert.Children.Add(TitleWithDot(name, evidence.Health, "", HealthStyle(evidence.Health).Ink));
                var detail = Text(evidence.Detail, 13, "Muted", margin: new Thickness(0, 2, 0, 0));
                alert.Children.Add(detail);
                if (evidence.Recommendation is { Length: > 0 } advice && advice != evidence.Detail)
                    alert.Children.Add(Text(advice, 12, "Muted", margin: new Thickness(0, 3, 0, 0)));
                var link = Button("Open", () => SelectPage(destination));
                AutomationProperties.SetName(link, Loc.T("Review {0} in {1}", Loc.T(name), Loc.T(destination)));
                Help(link, Loc.T("{0}. Open {1}.", Loc.T(Presentation.HealthLabel(evidence.Health)), Loc.T(destination)));
                // A fatal hardware error cannot be dismissed, but an administrator who looked into it can mark it reviewed.
                if (HardwareReview.Reviewable(evidence) && PageActions("Hardware").FirstOrDefault(a => a.Arguments is ["hardware", "reviewed"]) is { } review)
                {
                    async void MarkReviewed()
                    {
                        await RunAction("Hardware", review);
                        if (backend.Last() is { } last) summary = Readable.Apply(last);
                        Render();
                    }
                    var reviewed = Button("Mark as reviewed", MarkReviewed, id: "HardwareReviewed");
                    Help(reviewed, "Stops these hardware errors from holding maintenance. A new error shows again.");
                    Dim(reviewed, review);
                    reviewed.Margin = new Thickness(0, 0, 8, 0);
                    link.Margin = new Thickness(0);
                    rows.Add(Aligned(alert, new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { reviewed, link } }));
                    continue;
                }
                if (evidence.Health != Health.Warning) { rows.Add(Aligned(alert, link)); continue; }
                var dismiss = Button("Dismiss", () => { Dismissals.Add(evidence); Requiet(); });
                AutomationProperties.SetName(dismiss, Loc.T("Dismiss {0}", Loc.T(name)));
                Help(dismiss, "Stop showing this warning. Critical problems are always shown.");
                dismiss.Margin = new Thickness(0, 0, 8, 0);
                link.Margin = new Thickness(0);
                rows.Add(Aligned(alert, new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { dismiss, link } }));
            }
            alerts.Children.Add(RowGroup(rows));
        }
        if (Dismissals.Count(summary) is > 0 and var hidden)
        {
            var note = Text(hidden == 1 ? Loc.T("1 dismissed warning") : Loc.T("{0} dismissed warnings", hidden), 13, "Muted");
            Add(Surface(Aligned(note, Button("Show again", () => { Dismissals.Restore(); Requiet(); }, id: "RestoreDismissed")), padding: 9));
        }

        // One list like Maintenance: what needs a look first, then what is fine.
        var listed = new List<UIElement>();
        if (helpedRow != null) listed.Add(helpedRow);
        var fineRows = new List<UIElement>();
        foreach (var item in OverviewReadings)
        {
            // The headline already says the integrity result is unconfirmed, so it gets no tile of its own.
            if (item.Name == "Windows integrity" && UnverifiedIntegrity) continue;
            var reading = Presentation.OverviewReading(summary?.Checks ?? [], item.Modules, now);
            var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var title = item.Name;
            var detail = reading?.Detail ?? "No reading available";
            var state = reading?.Health ?? Health.Unknown;
            if (reading is { Module: "SMART", Health: Health.Healthy } &&
                reading.Metrics?.TryGetValue("Temperature", out var temperature) == true && double.IsFinite(temperature))
                detail = $"{temperature:G} °C" + (Presentation.LifeLeft(reading) is { } life ? Loc.T(" · {0:0}% life left", life) : " · " + Loc.T(Presentation.HealthLabel(state)));
            var status = state is Health.NotApplicable or Health.Healthy or Health.Warning or Health.Critical ? "" : Presentation.HealthLabel(state);
            if (reading != null && (reading.Expired(now) || summary!.Created > now || now - summary.Created > EvidenceLifetime))
            {
                status = "Stale";
                if (state == Health.Healthy) state = Health.Unknown;
            }
            if (item.Name == "Windows integrity" && UnverifiedIntegrity)
            {
                title = "Previous integrity reading";
                if (state is not (Health.Warning or Health.Critical)) { status = "Unverified"; state = Health.Unknown; }
            }
            body.Children.Add(TitleWithDot(title, state, "", HealthStyle(state).Ink));
            body.Children.Add(Text(detail, 13, "Muted", margin: new Thickness(0, 2, 0, 0)));
            var tileContent = new DockPanel { LastChildFill = true };
            var stateStyle = HealthStyle(state);
            var stateIcon = Glyph(stateStyle.Icon, 16, stateStyle.Ink);
            stateIcon.Margin = new Thickness(8, 0, 4, 0);
            var side = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            if (status.Length > 0)
            {
                var badge = Text(status, 12, stateStyle.Ink, FontWeights.SemiBold);
                badge.VerticalAlignment = VerticalAlignment.Center;
                side.Children.Add(badge);
            }
            side.Children.Add(stateIcon);
            DockPanel.SetDock(side, Dock.Right);
            tileContent.Children.Add(side);
            tileContent.Children.Add(WithIcon(item.Icon, body));
            // The row already has an inset, so the hover fills the row edge to edge.
            var tile = new Button { Style = (Style)FindResource("RowLink"), Content = tileContent, Margin = new Thickness(-16, -11, -16, -11) };
            AutomationProperties.SetName(tile, $"{Loc.T(title)}. {Loc.T(status)}. {Loc.T(detail)}. {Loc.T("Open {0}", Loc.T(item.Page))}");
            Help(tile, Loc.T("Open {0}", Loc.T(item.Page)));
            tile.Click += (_, _) => SelectPage(item.Page);
            // Problems already listed above are not repeated.
            if (state is Health.Warning or Health.Critical && priorities.Take(4).Any(group => item.Modules.Contains(group.Key))) continue;
            (state is Health.Healthy or Health.NotApplicable ? fineRows : listed).Add(tile);
        }
        // Areas that are fine fold into one line: Health has the details.
        if (fineRows.Count != 0)
        {
            var fineStyle = HealthStyle(Health.Healthy);
            var fineIcon = Glyph(fineStyle.Icon, 16, fineStyle.Ink);
            fineIcon.Margin = new Thickness(0, 0, 12, 0);
            var fineText = Text(listed.Count == 0 && helpedRow == null ? Loc.T("All {0} areas look fine", fineRows.Count) : Loc.T("{0} other areas look fine", fineRows.Count), 13, "Muted");
            fineText.VerticalAlignment = VerticalAlignment.Center;
            listed.Add(LinkRow(new DockPanel { Children = { fineIcon, fineText } }, Loc.T("{0}. Open Health", fineText.Text), "Health"));
        }
        if (listed.Count != 0) Add(RowGroup(listed));
        var drive = SystemDriveRow();
        string schedule = currentSettings is { } desired && !backend.ScheduleVerified(desired) ? "Schedule synchronization pending" :
            currentSettings?.Automatic == false ? "Automatic maintenance is off" : currentSettings?.PausedUntil is { } resume && resume > DateTimeOffset.UtcNow ? Loc.T("Paused until {0}", Presentation.Time(resume))
            : monitoring.Next is { } next && next > DateTimeOffset.Now ? Loc.T("Next maintenance · {0}", Presentation.Time(next))
            // Only an administrator can read the Windows task. Without that, show the saved daily time.
            : monitoring.VerifiedAt != null ? monitoring.State
            : currentSettings is { } saved ? Loc.T("Daily maintenance · {0:HH:mm}", saved.Maintenance) : "Maintenance";
        var upcoming = LinkRow(WithIcon("\uE787", Text(schedule, 13, "Muted")), Loc.T("{0}. Open Maintenance", schedule), "Maintenance");
        Add(RowGroup(drive == null ? [upcoming] : new UIElement[] { drive, upcoming }));
    }

    // A step cut off by a shutdown, or a Windows service that did not answer, says nothing about the PC and is tried
    // again on its own. It stays in History but does not take over the overview.
    static bool Retried(Result r) => r.Status == Outcome.Failed && r.Health == Health.Unknown &&
        r.Detail is "Did not finish. The PC restarted or the task stopped. It is tried again later." or "Windows did not answer in time.";
    static string Stopped(Result r) => Loc.T(r.Status == Outcome.Failed ? "{0} failed" : "{0} did not finish", Loc.T(Presentation.JobLabel(r.Action.Job)));

    // A whole row that opens another page, marked by a chevron at its end.
    Button LinkRow(UIElement content, string name, string page)
    {
        var chevron = Glyph("\uE76C", 12, "Muted");
        chevron.Margin = new Thickness(12, 0, 4, 0);
        chevron.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(chevron, Dock.Right);
        var line = new DockPanel { LastChildFill = true, Children = { chevron, content } };
        var row = new Button { Style = (Style)FindResource("RowLink"), Content = line, Margin = new Thickness(-16, -11, -16, -11) };
        AutomationProperties.SetName(row, name);
        row.Click += (_, _) => SelectPage(page);
        return row;
    }

    // The Windows drive at a glance: how full it is and, on an SSD, how much life is left.
    Button? SystemDriveRow()
    {
        var checks = summary?.Checks ?? [];
        var space = checks.Where(c => c.Module == "Free space" && c.Metrics?.GetValueOrDefault("WindowsVolume") == 1)
            .OrderByDescending(c => c.Observed).FirstOrDefault();
        if (space == null || Presentation.Capacity(space) is not { Capacity: > 0 } capacity) return null;
        var mapping = checks.Where(c => c.Module == "Mapping" && c.Target == space.Target).OrderByDescending(c => c.Observed).FirstOrDefault();
        string? disk = mapping?.Detail.StartsWith("Disk ", StringComparison.Ordinal) == true ? mapping.Detail[5..] : null;
        var smart = checks.Where(c => c.Module == "SMART" && c.Target == disk).OrderBy(c => Rank(c.Health)).FirstOrDefault();
        double freeShare = capacity.Free / (double)capacity.Capacity;
        string letter = System.Text.RegularExpressions.Regex.Match(space.Detail, @"^[A-Za-z]:").Value;
        string label = Loc.T("{0:0}% used", (1 - freeShare) * 100);
        if (smart != null && mapping?.Metrics?.GetValueOrDefault("Ssd") != 0 && Presentation.LifeLeft(smart) is { } life) label += Loc.T(" · {0:0}% life left", life);
        var body = new StackPanel { Children = { Text(letter.Length > 0 ? Loc.T("Drive {0}", letter) : "Windows drive") } };
        body.Children.Add(Meter(capacity.Capacity - capacity.Free, capacity.Capacity, label,
            freeShare < 0.10 ? "BadInk" : freeShare < 0.20 ? "WarnInk" : "Accent", "Used space on the Windows drive"));
        var icon = Glyph("\uEDA2", 18, "Muted");
        icon.Margin = new Thickness(0, 0, 12, 0);
        DockPanel.SetDock(icon, Dock.Left);
        return LinkRow(new DockPanel { LastChildFill = true, Children = { icon, body } }, Loc.T("Windows drive. {0}. Open Health", label), "Health");
    }

    StackPanel? planPanel;
    sealed record Routine(Job Job, string Key, string Icon, string Owner = "Windows integrity");
    static readonly Routine[] Routines =
    [
        new(Job.Sfc, "SfcDays", "\uE8A5"),
        new(Job.ScanHealth, "ScanHealthDays", "\uE721"),
        new(Job.RestoreHealth, "RestoreHealthPolicy", "\uE90F"),
        new(Job.CheckDisk, "CheckDiskDays", "\uEDA2"),
        new(Job.Retrim, "RetrimDays", "\uE950", "Storage"),
        new(Job.Defrag, "DefragDays", "\uE8B7", "Storage"),
        new(Job.Cleanup, "CleanupDays", "\uE74D", "Cleanup"),
        new(Job.ComponentCleanup, "ComponentCleanupDays", "\uE7B8"),
        new(Job.DefenderScan, "DefenderScanDays", "\uEA18", "Security"),
        new(Job.DefenderFullScan, "DefenderFullScanDays", FullScanIcon, "Security")
    ];

    // Every button at the end of a routine row has the same width, so the column lines up.
    const double RoutineButtonWidth = ActionWidth;

    static StackPanel RoutineControls(FrameworkElement interval, Button run)
    {
        if (interval is not Panel) interval.Width = 150;
        interval.VerticalAlignment = VerticalAlignment.Center;
        interval.Margin = new Thickness(0, 0, 8, 0);
        run.Width = RoutineButtonWidth;
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { interval, run } };
    }

    Button? ManualButton(Routine routine)
    {
        DashboardAction? action;
        if (routine.Job == Job.Cleanup)
        {
            // The same cleanup as the Clean up button on Storage.
            action = PageActions("Cleanup").FirstOrDefault(a => a.Arguments is ["cleanup", _] && !a.Preview);
            if (action == null || !backend.Features.Cleanup) return null;
            var clean = Button("Run", async () => await RunAction("Cleanup", action), id: "RunCleanup");
            Track(clean, "Run", Job.Cleanup);
            Dim(clean, action);
            AutomationProperties.SetName(clean, "Clean up temporary files");
            Help(clean, "Removes old temporary files and expired WinSteady logs after you approve.");
            return clean;
        }
        action = PageActions(routine.Owner).SingleOrDefault(a => a.Arguments is ["repair", var name] && name == routine.Job.ToString());
        if (action == null) return null;
        var button = Button(Presentation.ActionVerb(action),
            async () => await RunAction(routine.Owner, action), id: $"Action-repair-{routine.Job}-write");
        AutomationProperties.SetName(button, Loc.T(action.Label));
        Help(button, Presentation.ActionDescription(action.Arguments));
        Track(button, button.Content as string ?? "Run", routine.Job);
        Dim(button, action);
        return button;
    }

    void AddRoutineHistory(StackPanel label, Routine routine)
    {
        var line = Text("", 12, "Muted", margin: new Thickness(0, 3, 0, 0));
        label.Children.Add(line);
        void Refresh(bool _)
        {
            int days = currentSettings == null ? 0 : routine.Job switch
            {
                Job.ScanHealth => currentSettings.ScanHealthDays, Job.Sfc => currentSettings.SfcDays, _ => 0
            };
            line.Text = Presentation.RoutineHistory(routine.Job, operationHistory ?? summary?.History ?? [], days, DateTimeOffset.Now);
            if (routine.Job == Job.Cleanup && LastTempCleanup() is { } temp)
                line.Text = (line.Text.Length == 0 ? "" : line.Text + " ") +
                    Loc.T("Your temporary files: {0} freed on {1}.", Presentation.FileSize(temp.Bytes), Presentation.Time(temp.At));
            line.Visibility = line.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        refreshEditors["history-" + routine.Job] = Refresh;
        Refresh(false);
    }

    // Restore points in one line: switch, how often, and a button to make one now.
    UIElement RestorePointRow(Dictionary<string, DashboardAction> maintenanceSettings)
    {
        var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        label.Children.Add(Text("Restore points"));
        label.Children.Add(Text("A saved state of Windows you can go back to if something goes wrong.", 12, "Muted", margin: new Thickness(0, 2, 0, 0)));
        var controls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var recovery = PageActions("Recovery").FirstOrDefault(a => a.Preference == "RestorePoints");
        System.Windows.Controls.CheckBox? power = null;
        if (recovery != null && SettingRow(recovery, "Recovery", bare: true) is Panel switchEditor)
        {
            switchEditor.Margin = new Thickness(0, 0, 12, 0);
            power = switchEditor.Children.OfType<System.Windows.Controls.CheckBox>().FirstOrDefault();
            controls.Children.Add(switchEditor);
        }
        if (maintenanceSettings.TryGetValue("WeeklyDays", out var weekly) && SettingRow(weekly, Page, bare: true) is FrameworkElement frequency)
        {
            frequency.Margin = new Thickness(0, 0, 8, 0);
            if (power != null)
            {
                frequency.IsEnabled = power.IsChecked == true && !UserMode;
                power.Checked += (_, _) => frequency.IsEnabled = !UserMode;
                power.Unchecked += (_, _) => frequency.IsEnabled = false;
            }
            controls.Children.Add(frequency);
        }
        var make = PageActions("Recovery").FirstOrDefault(a => a.Arguments is ["repair", "RestorePoint"]);
        if (make != null)
        {
            var now = Button("Create", async () => await RunAction("Recovery", make), id: "Action-repair-RestorePoint-write");
            Dim(now, make);
            AutomationProperties.SetName(now, Loc.T(make.Label));
            Help(now, Presentation.ActionDescription(make.Arguments));
            controls.Children.Add(now);
        }
        return Aligned(WithIcon("\uE777", label), controls);
    }

    // "Will run: ..." for the next automatic run, or why it will not.
    string UpcomingRun()
    {
        if (currentSettings is not { } cfg) return "";
        if (!backend.ScheduleVerified(cfg)) return Loc.T("Schedule synchronization pending");
        if (!cfg.Automatic) return Loc.T("Automatic maintenance is off.");
        if (cfg.PausedUntil is { } until && until > DateTimeOffset.UtcNow) return Loc.T("Paused until {0}. Nothing runs by itself until then.", Presentation.Time(until));
        // Without administrator the task's next run time cannot be read, so it comes from the saved daily time.
        DateTimeOffset Daily()
        {
            var today = DateTime.Today.Add(cfg.Maintenance.ToTimeSpan());
            return new DateTimeOffset(today > DateTime.Now ? today : today.AddDays(1));
        }
        DateTimeOffset? next = monitoring.Next is { } when && when > DateTimeOffset.Now ? when : Daily();
        var results = operationHistory ?? summary?.History ?? [];
        var due = new List<string>();
        foreach (var routine in ActiveRoutines)
        {
            int days = routine.Job switch
            {
                Job.Sfc => cfg.SfcDays, Job.ScanHealth => cfg.ScanHealthDays, Job.CheckDisk => cfg.CheckDiskDays,
                Job.Retrim => cfg.RetrimDays, Job.DefenderScan => cfg.DefenderScanDays, Job.DefenderFullScan => cfg.DefenderFullScanDays, Job.Defrag => cfg.DefragDays, Job.ComponentCleanup => cfg.ComponentCleanupDays, Job.Cleanup => cfg.CleanupDays ?? cfg.WeeklyDays, _ => 0
            };
            if (days == 0) continue;
            var last = results.Where(r => r.Action.Job == routine.Job && r.Success).OrderByDescending(r => r.Started).FirstOrDefault();
            var dueAt = last == null ? DateTimeOffset.MinValue : (last.Ended ?? last.Started).AddDays(days);
            if (next == null || dueAt.LocalDateTime.Date <= next.Value.LocalDateTime.Date)
                due.Add(Loc.T(routine.Job == Job.Cleanup ? "Temporary file cleanup" : Presentation.ActionLabel(new DashboardAction("", ["repair", routine.Job.ToString()]))));
        }
        string when2 = next is { } n ? Loc.T("Next run {0}", Presentation.Time(n)) : Loc.T("Next run");
        return due.Count == 0 ? Loc.T("{0}: nothing is due.", when2) : due.Count > 2 ? Loc.T("{0}: {1} routines are due.", when2, due.Count) : Loc.T("{0}: {1}.", when2, string.Join(", ", due));
    }

    void Maintenance()
    {

        var settings = PageActions(Page).Where(a => a.Preference != null).ToDictionary(a => a.Preference!);
        var state = Stack([Text(backend.Features.Automation ? "Automatic maintenance" : backend.Installed ? "Scheduled monitoring" : "Portable mode")]);
        var timing = Text("", 12, "Muted");
        void RefreshTime(bool _)
        {
            // The time is in the editor on the right, so the caption only says what happens next.
            timing.Text = backend.Installed ? UpcomingRun() : Loc.T("Install WinSteady to configure routines and run manual repairs.");
        }
        RefreshTime(false);
        refreshEditors["monitoring-caption"] = RefreshTime;
        state.Children.Add(timing);
        // What the next automatic run will do, worked out from the saved intervals and the last results.
        if (backend.Installed && !backend.Features.Automation)
            state.Children.Add(Text("Intervals are saved. This build monitors only. Windows maintenance is disabled.", 12, "WarnInk"));
        if (backend.Installed && backend.Administrator && monitoring.Next == null)
            state.Children.Add(Text(monitoring.State, 12, "Muted"));
        var controls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (backend.Installed)
        {
            // Only the daily time can be delegated here.
            if (settings.TryGetValue("Automatic", out var automatic) && SettingRow(automatic, Page, bare: true) is FrameworkElement control)
            {
                // Same widths and gaps as the routine rows below, so the columns line up.
                control.Margin = new Thickness(0, 0, 12, 0);
                controls.Children.Add(control);
            }
            if (settings.TryGetValue("Maintenance", out var daily) && SettingRow(daily, Page, bare: true) is FrameworkElement time)
            {
                time.HorizontalAlignment = HorizontalAlignment.Right;
                controls.Children.Add(new Border { Width = 150, Margin = new Thickness(0, 0, 8, 0), Child = time });
            }
        }
        // Run now sits beside the switch, and the daily time touches the card it belongs to.
        var due = PageActions(Page).FirstOrDefault(a => a.Arguments is ["run"]);
        if (due != null)
        {
            var runDue = Button("Run", async () => await RunAction(Page, due), id: "Action-run-write");
            AutomationProperties.SetName(runDue, Loc.T(due.Label));
            Help(runDue, Presentation.ActionDescription(due.Arguments));
            runDue.Margin = new Thickness(0);
            Track(runDue, "Run", null);
            Dim(runDue, due);
            controls.Children.Add(runDue);
        }
        // The most important row of the page, so it is taller than the routines.
        var main = Aligned(WithIcon("\uE787", state), controls, minimum: 180);
        main.Margin = new Thickness(0, 14, 0, 14);
        var header = new List<UIElement> { main };
        // Quiet hours for the automatic run sit right under it too.
        if (backend.Installed && settings.ContainsKey("BlockWindow"))
        {
            UIElement? Editor(string key) => settings.TryGetValue(key, out var a) ? SettingRow(a, Page, bare: true) : null;
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(Text("Never run during this period"));
            text.Children.Add(Text("Local time. It can cross midnight.", 12, "Muted", margin: new Thickness(0, 2, 0, 0)));
            // WinSteady tries at the daily time and again every 2 hours all day. A period that covers all of them stops the automatic run.
            var blockWarning = Text("", 12, "WarnInk", margin: new Thickness(0, 2, 0, 0));
            void ShowBlockWarning()
            {
                bool all = currentSettings is { } cfg && Gate.BlocksEveryAttempt(cfg);
                blockWarning.Text = all ? Loc.T("This covers every try after {0}, so automatic maintenance never runs. Move the daily time or shorten this period.", currentSettings!.Maintenance.ToString("HH:mm")) : "";
                blockWarning.Visibility = all ? Visibility.Visible : Visibility.Collapsed;
            }
            ShowBlockWarning();
            // Follows every saved change, so it appears and goes away as the times are picked.
            refreshEditors["block-warning"] = _ => ShowBlockWarning();
            text.Children.Add(blockWarning);
            var blockSwitch = Editor("BlockWindow");
            var blockedTimes = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
                Children = { Editor("BlockedStart") ?? new Border(), CenteredText("to"), Editor("BlockedEnd") ?? new Border() } };
            if (blockSwitch is FrameworkElement blockFrame) blockFrame.Margin = new Thickness(0, 0, 12, 0);
            var line = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (blockSwitch != null) line.Children.Add(blockSwitch);
            line.Children.Add(blockedTimes);
            if (blockSwitch is Panel blockPanel && blockPanel.Children.OfType<System.Windows.Controls.CheckBox>().FirstOrDefault() is { } blockToggle)
            {
                void Follow() { blockedTimes.IsEnabled = blockToggle.IsChecked == true; blockedTimes.Opacity = blockToggle.IsChecked == true ? 1 : OffRow; }
                blockToggle.Checked += (_, _) => Follow();
                blockToggle.Unchecked += (_, _) => Follow();
                Follow();
            }
            header.Add(Aligned(WithIcon("\uE916", text), line));
        }
        // Plugged-in only belongs to the automatic run itself, so it sits in the same card.
        // A desktop has no battery, so there is nothing to skip.
        if (backend.Installed && WinSteady.Windows.PowerState.HasBattery() && settings.TryGetValue("OnlyOnAc", out var acSetting) && SettingRow(acSetting, Page, bare: true) is { } acSwitch)
        {
            var acText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            acText.Children.Add(Text("Only on AC power"));
            acText.Children.Add(Text(Presentation.SettingDescription("OnlyOnAc"), 12, "Muted", margin: new Thickness(0, 2, 0, 0)));
            header.Add(Aligned(WithIcon(PlugIcon, acText), acSwitch));
        }
        Add(RowGroup(header, 72));
        if (plan != null)
        {
            planPanel = Group("Maintenance preview", planAt is { } time ? Loc.T("Evaluated {0}", Presentation.Time(time)) : "Read-only evaluation");
            if (plan.Count == 0) planPanel.Children.Add(Empty("No work listed."));
            else planPanel.Children.Add(RowGroup(plan.Select(item =>
            {
                string status = item.Status == Outcome.Skipped && item.Detail.EndsWith("Preview: Preflight passed", StringComparison.Ordinal)
                    ? "Ready" : Presentation.OutcomeLabel(item.Status.ToString());
                return Stack([StatusTitle(Presentation.JobLabel(item.Action.Job), status, ResultInk(item.Status.ToString())),
                    Text(item.Detail, 12, "Muted", margin: new Thickness(0, 2, 0, 0))]);
            })));
            planPanel.Children.Add(Button("Close plan", () =>
            {
                plan = null;
                planAt = null;
                if (planPanel != null) planPanel.Visibility = Visibility.Collapsed;
            }));
        }
        if (!backend.Installed)
        {
            var available = Group("Available after installation");
            available.Children.Add(RowGroup(Routines.Select(r => WithIcon(r.Icon, Text(Presentation.JobLabel(r.Job))))));
            return;
        }

        UIElement RoutineRow(Routine routine) => SettingRow(settings[routine.Key], Page, routine);
        // Every routine stays on the page: a switch turns it on or off, the frequency and Run sit beside it.
        var routines = Group("Routines");
        routines.Children.Add(RowGroup(ActiveRoutines.Select(RoutineRow), 90));
        if (!backend.Features.Automation || !backend.Features.Cleanup)
            routines.Children.Add(Text("Automatic file removal is unavailable in this build.", 12, "Muted"));
        var recoveryChecks = Group("Recovery");
        recoveryChecks.Children.Add(RowGroup([RestorePointRow(settings)], 90));

        var times = new StackPanel();
        var restart = new StackPanel();
        var restartSettings = PageActions("Power").Where(a => a.Preference != null).ToDictionary(a => a.Preference!);
        UIElement? Bare(string key) => restartSettings.TryGetValue(key, out var a) ? SettingRow(a, "Power", bare: true) : null;
        UIElement Pair(string title, string detail, string? icon, params UIElement?[] parts)
        {
            var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            label.Children.Add(Text(title));
            label.Children.Add(Text(detail, 12, "Muted", margin: new Thickness(0, 2, 0, 0)));
            var line = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            foreach (var part in parts) line.Children.Add(part ?? new Border());
            return Aligned(icon == null ? label : WithIcon(icon, label), line);
        }
        var restartRows = new List<UIElement>();
        UIElement? restartEditor = null;
        var restartNow = PageActions("Power").FirstOrDefault(a => a.Arguments is ["restart", "now"]);
        if (restartSettings.ContainsKey("RestartDays"))
        {
            var restartButton = restartNow == null ? null : Button("Restart", async () => await RunAction("Power", restartNow), id: "Action-restart-now-write");
            if (restartButton != null) Dim(restartButton, restartNow!);
            if (restartButton != null) { restartButton.Margin = new Thickness(0); restartButton.Width = RoutineButtonWidth; AutomationProperties.SetName(restartButton, Loc.T("Restart now")); Help(restartButton, Presentation.ActionDescription(restartNow!.Arguments)); }
            restartEditor = Bare("RestartDays");
            // Same spacing as the routine rows above, so switch, frequency and button line up.
            if (restartEditor is FrameworkElement restartFrame) { restartFrame.Margin = new Thickness(0, 0, 8, 0); restartFrame.VerticalAlignment = VerticalAlignment.Center; }
            restartRows.Add(Pair("Restart the PC", "Restarts after this many days, only inside the window below, when nobody is using the PC.", "\uE72C", restartEditor, restartButton));
        }
        TextBlock Between(string text) => Text(text, 12, "Muted", margin: new Thickness(10, 5, 10, 0));
        restartRows.Add(Pair("Restart window", "Local time. It can cross midnight.", "\uE787", Bare("WindowStart"), Between("to"), Bare("WindowEnd")));
        foreach (var key in new[] { "IdleMinutes", "CountdownMinutes" })
            if (restartSettings.TryGetValue(key, out var timingSetting)) restartRows.Add(SettingRow(timingSetting, "Power"));
        // The window and timing only matter while restarts are on.
        if (restartEditor is Panel restartPanel && restartPanel.Children.OfType<System.Windows.Controls.CheckBox>().FirstOrDefault() is { } restartSwitch && restartRows.Count > 1)
        {
            void Follow()
            {
                foreach (var dependent in restartRows.Skip(1)) { dependent.IsEnabled = restartSwitch.IsChecked == true && !UserMode; dependent.Opacity = restartSwitch.IsChecked == true ? 1 : OffRow; }
            }
            restartSwitch.Checked += (_, _) => Follow();
            restartSwitch.Unchecked += (_, _) => Follow();
            Follow();
        }
        var restartGroup = RowGroup(restartRows, 72);
        // The first row runs something (switch, frequency and button), so it is as tall as a routine.
        if (restartEditor != null && restartGroup.Child is Panel { Children: [Border lead, ..] }) lead.MinHeight = 90;
        restart.Children.Add(restartGroup);
        if (!backend.Features.Restart) restart.Children.Add(Empty("Automatic restarts are restricted in this build."));
        (string Key, string Name, string Icon, UIElement Content)[] categories =
        [
            ("schedule", "Schedule", "\uE787", times), ("restart", "Scheduled restart", "\uE777", restart)
        ];
        foreach (var (definition, index) in categories.Select((item, index) => (item, index)))
        {
            // The schedule block only has content while the task state is unknown.
            if (definition.Key == "schedule" && definition.Content is StackPanel { Children.Count: 0 }) continue;
            if (definition.Key == "restart") MoveChildren((StackPanel)definition.Content, Group(definition.Name));
            else PageBody.Children.Add(Category(definition.Key, definition.Name, "", definition.Content));
        }
        // Power sits last: it is the least used part of the page.
        PowerControls();
    }

    // One line per reading: dot and name on the left, what it found next to it, a button only when it is a problem.
    // Same shape as a routine: state icon, title with its reading below, and the fix on the right.
    UIElement HealthRow(Evidence e)
    {
        var style = HealthStyle(e.Health);
        var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = Text(Presentation.EvidenceLabel(e.Module));
        if (e.Expired(DateTimeOffset.UtcNow)) title.Text += " · " + Loc.T("Stale");
        body.Children.Add(title);
        // A file check means little without its date. Maintenance records already carry their own.
        string found = e.Module is "ScanHealth" or "Sfc" or "CheckDisk" && e.Source != "Maintenance record" ? $"{Loc.T(e.Detail).TrimEnd('.')} · {Presentation.Time(e.Observed)}" : e.Detail;
        var detail = Text(found, 12, "Muted", margin: new Thickness(0, 2, 0, 0));
        body.Children.Add(detail);
        if (e.Recommendation is { Length: > 0 } advice && advice != e.Detail && e.Health is Health.Warning or Health.Critical)
            body.Children.Add(Text(advice, 12, style.Ink, margin: new Thickness(0, 3, 0, 0)));
        var icon = Glyph(style.Icon, 18, style.Ink);
        icon.Margin = new Thickness(0, 0, 12, 0);
        var left = new DockPanel { Children = { icon, body } };
        return Fix(e) is { } fix ? Aligned(left, fix) : left;
    }

    // A repair button for a reading that reports a problem. Healthy readings only report.
    UIElement? Fix(Evidence e)
    {
        if (e.Health is not (Health.Warning or Health.Critical)) return null;
        if (e.Module == "Restart")
        {
            var restartNow = PageActions("Power").FirstOrDefault(a => a.Arguments is ["restart", "now"]);
            if (restartNow == null) return null;
            var restartButton = Button("Restart now", async () => await RunAction("Power", restartNow), id: "Action-restart-pending");
            Dim(restartButton, restartNow);
            AutomationProperties.SetName(restartButton, Loc.T(restartNow.Label));
            return restartButton;
        }
        if (e.Module == "TRIM")
        {
            var enable = PageActions("Storage").FirstOrDefault(a => a.Arguments is ["trim", "enable"] && !a.Preview);
            if (enable == null || !backend.Features.Settings) return null;
            var turnOn = Button("Turn on", async () => await RunAction("Storage", enable), id: "Action-trim-enable-write");
            Dim(turnOn, enable);
            AutomationProperties.SetName(turnOn, Loc.T(enable.Label));
            return turnOn;
        }
        string job = e.Module == "ScanHealth" ? "RestoreHealth" : e.Module;
        var action = PageActions("Windows integrity").FirstOrDefault(a => a.Arguments is ["repair", var name] && name == job);
        if (action == null) return null;
        var button = Button(job == "RestoreHealth" ? "Repair" : "Run again",
            async () => await RunAction("Windows integrity", action), id: $"Action-repair-{job}-write");
        AutomationProperties.SetName(button, Loc.T(action.Label));
        return button;
    }

    // Health answers one question: is anything wrong? A short list per area, a dot on what needs a look, a button only on a problem.
    void HealthPage()
    {
        var all = summary?.Checks ?? [];
        string[] healthModules = ["ScanHealth", "Sfc", "CheckDisk", "Devices", "Drivers", "Battery", "Pagefile", "Hardware", "BugCheck", "Unexpected shutdown",
            "Updates", "Servicing", "Restart", "Defender", "Antivirus", "Encryption", "Restore points", "WinRE", "Quick recovery", "System Protection", "VSS",
            "Disk", "SMART", "Free space", "TRIM", "Hibernation", "Fast Startup"];
        int problems = healthModules.Count(m => all.Any(e => e.Module == m && e.Health is Health.Warning or Health.Critical));
        string line = summary == null ? "Run a check from Overview to see the state of your PC." : problems == 0 ? "Nothing needs attention." :
            problems == 1 ? "1 thing needs attention." : Loc.T("{0} things need attention.", problems);
        var headline = Text(Loc.T(line).TrimEnd('.'), 16, problems == 0 ? "Ink" : "WarnInk", FontWeights.SemiBold);
        var headStyle = HealthStyle(problems == 0 ? Health.Healthy : Health.Warning);
        var headIcon = Glyph(headStyle.Icon, 20, headStyle.Ink);
        headIcon.Margin = new Thickness(0, 0, 12, 0);
        var head = new DockPanel { Children = { headIcon, headline } };
        head.Margin = new Thickness(0, 8, 0, 8);
        Add(RowGroup([head]));
        // Drives come first: they are what loses files. Devices and drivers sit under the same heading.
        (string Title, string Area, string[] Modules)[] groups =
        [
            ("Hardware", "Storage", ["Disk", "SMART", "Free space", "TRIM", "Mapping"]),
            ("Windows files", "Windows integrity", ["ScanHealth", "Sfc", "CheckDisk"]),
            ("Updates", "Windows Update", ["Updates", "Servicing", "Restart"]),
            ("Security", "Security", ["Defender", "Antivirus", "Encryption"]),
            ("Recovery", "Recovery", ["Restore points", "WinRE", "Quick recovery", "System Protection", "VSS"]),
            ("Power", "Power", ["Power", "Sleep", "Hibernation", "Fast Startup"])
        ];
        string[] deviceModules = ["Devices", "Drivers", "Battery", "Pagefile", "Hardware", "BugCheck", "Unexpected shutdown"];
        // Settings shown on Maintenance, routine states, a missing battery and a second line about the same antivirus only show up when something is wrong.
        Evidence[] Chosen(IReadOnlyCollection<Evidence> checks, string[] modules) => modules
            .SelectMany(module => checks.Where(e => e.Module == module).OrderBy(e => Rank(e.Health)).ThenByDescending(e => e.Observed).Take(1))
            .Where(e => e.Health is Health.Warning or Health.Critical || !(e.Module is "Pagefile" or "Devices" or "Drivers" or "Hibernation" or "Fast Startup" or "Servicing" or "Restart" or "Power" or "Sleep"
                || e.Module == "Battery" && e.Health == Health.NotApplicable || e.Module == "Antivirus" && checks.Any(d => d.Module == "Defender")
                // A log that is not a fault says nothing.
                || e.Module == "Hardware" && e.Detail.StartsWith("Intel power-management", StringComparison.Ordinal)))
            .ToArray();
        bool Alarming(string area) => Checks(area).Any(e => e.Health is Health.Warning or Health.Critical);
        foreach (var group in groups.OrderBy(g => Alarming(g.Area) || g.Area == "Storage" && Alarming("Hardware") ? 0 : 1))
        {
            var checks = Checks(group.Area);
            var devices = group.Area == "Storage" ? Chosen(Checks("Hardware"), deviceModules) : [];
            bool hasReadings = devices.Length != 0 || checks.Any(e => group.Modules.Contains(e.Module));
            if (!hasReadings && !(group.Area == "Recovery" && backend.Installed)) continue;
            var heading = SectionHeading(group.Title, Presentation.Pages.FirstOrDefault(p => p.Name == group.Area)?.Icon ?? "\uE946");
            AutomationProperties.SetName(heading, Loc.T(group.Title));
            areaAnchors[group.Area] = heading;
            if (group.Area == "Storage") areaAnchors["Hardware"] = heading;
            PageBody.Children.Add(heading);
            if (group.Area == "Storage")
            {
                // Drives read better as cards, one per disk, than as a list of readings.
                var current = Page;
                try { Page = "Storage"; Storage(); }
                finally { Page = current; }
                if (checks.Where(e => e.Module == "TRIM").OrderByDescending(e => e.Observed).FirstOrDefault() is { Health: Health.Warning or Health.Critical } trim)
                    PageBody.Children.Add(RowGroup([HealthRow(trim)]));
                if (devices.Length != 0) PageBody.Children.Add(RowGroup(devices.Select(HealthRow)));
                continue;
            }
            var chosen = Chosen(checks, group.Modules);
            if (chosen.Length == 0) { PageBody.Children.Remove(heading); areaAnchors.Remove(group.Area); continue; }
            var rows = RowGroup(chosen.Select(HealthRow));
            if (hasReadings || group.Area != "Recovery") PageBody.Children.Add(rows);
        }
        if (areaAnchors.Count == 0) Add(Empty("No readings yet."));
    }


    // A thin bar with its percentage beside it.
    UIElement Meter(double value, double maximum, string label, string brush, string name)
    {
        var bar = new ProgressBar { Height = 6, Minimum = 0, Maximum = maximum, Value = value, VerticalAlignment = VerticalAlignment.Center };
        bar.SetResourceReference(System.Windows.Controls.Primitives.RangeBase.ForegroundProperty, brush);
        AutomationProperties.SetName(bar, name);
        var text = Text(label, 12, brush == "Accent" ? "Muted" : brush, FontWeights.SemiBold, new Thickness(10, 0, 0, 0));
        text.VerticalAlignment = VerticalAlignment.Center;
        var line = new DockPanel { Margin = new Thickness(0, 8, 0, 0), LastChildFill = true };
        DockPanel.SetDock(text, Dock.Right);
        line.Children.Add(text);
        line.Children.Add(bar);
        return line;
    }

    // The health card of one drive. Only SSDs report how much life is left.
    StackPanel DriveHealth(IReadOnlyCollection<Evidence> checks, Evidence drive)
    {
        var mapping = checks.Where(c => c.Module == "Mapping" && c.Target == drive.Target).OrderByDescending(c => c.Observed).FirstOrDefault();
        string? disk = mapping?.Detail.StartsWith("Disk ", StringComparison.Ordinal) == true ? mapping.Detail[5..] : null;
        var smart = checks.Where(c => c.Module == "SMART" && c.Target == disk)
            .OrderBy(c => Rank(c.Health)).ThenByDescending(c => c.Observed).FirstOrDefault();
        var card = new StackPanel();
        bool hard = mapping?.Metrics?.GetValueOrDefault("Ssd") == 0;
        string? diskName = disk == null ? null : checks.FirstOrDefault(c => c.Module == "Disk" && c.Target == disk)?.Detail.Split(" · ")[0];
        if (diskName == "Device or update details omitted") diskName = null;
        card.Children.Add(TitleWithDot(string.IsNullOrEmpty(diskName) ? "Drive health" : diskName, smart?.Health ?? Health.Unknown, "", HealthStyle(smart?.Health ?? Health.Unknown).Ink));
        if (!string.IsNullOrEmpty(diskName)) card.Children.Add(Text("Drive health", 12, "Muted", margin: new Thickness(0, 2, 0, 0)));
        if (hard)
        {
            // Hard drives report no wear level, so the card shows what Windows does report.
            card.Children.Add(Text(smart?.Detail ?? "Health could not be read for this drive.", 13, "Muted", margin: new Thickness(0, 2, 0, 0)));
            return card;
        }
        if (smart == null)
        {
            card.Children.Add(Text("Health could not be read for this drive.", 13, "Muted", margin: new Thickness(0, 2, 0, 0)));
            return card;
        }
        card.Children.Add(FindingContent(smart, showLabel: false));
        if (Presentation.LifeLeft(smart) is { } life)
            card.Children.Add(Meter(life, 100, Loc.T("{0:0}% life left", life), life < 10 ? "BadInk" : life < 30 ? "WarnInk" : "Accent", "Drive life left"));
        return card;
    }

    void Storage()
    {
        var checks = Checks(Page);
        var overview = new StackPanel();
        Add(overview);
        // One row per drive: its space on the left, its health on the right.
        var drives = checks.Where(c => c.Module == "Free space")
            .GroupBy(c => c.Target)
            .Select(g => g.OrderByDescending(c => c.Observed).First())
            .OrderByDescending(c => c.Metrics?.GetValueOrDefault("WindowsVolume") == 1).ThenBy(c => c.Detail).ToArray();
        var tiles = new StackPanel();
        string? DiskOf(Evidence drive) => checks.Where(c => c.Module == "Mapping" && c.Target == drive.Target).OrderByDescending(c => c.Observed)
            .Select(c => c.Detail.StartsWith("Disk ", StringComparison.Ordinal) ? c.Detail[5..] : null).FirstOrDefault();
        // Partitions of the same physical disk share one health card.
        var disks = drives.GroupBy(d => DiskOf(d) ?? "volume:" + d.Target).ToArray();
        foreach (var disk in disks)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var partitions = new StackPanel();
            foreach (var drive in disk)
            {
                string letter = System.Text.RegularExpressions.Regex.Match(drive.Detail, @"^[A-Za-z]:").Value;
                var space = new StackPanel { Margin = new Thickness(0, partitions.Children.Count == 0 ? 0 : 14, 0, 0) };
                space.Children.Add(TitleWithDot(letter.Length > 0 ? Loc.T("Drive {0}", letter) : "Drive", drive.Health, "", HealthStyle(drive.Health).Ink));
                // The letter is already the title, so the line starts with the file system.
                string detail = System.Text.RegularExpressions.Regex.Replace(drive.Detail, @"^[A-Za-z]:\s*(·\s*)?", "").Replace(" available of ", " free of ");
                space.Children.Add(FindingContent(drive with { Detail = detail }, showLabel: false));
                if (Presentation.Capacity(drive) is { } capacity)
                {
                    double freeShare = capacity.Capacity > 0 ? capacity.Free / (double)capacity.Capacity : 1;
                    space.Children.Add(Meter(capacity.Capacity - capacity.Free, capacity.Capacity, Loc.T("{0:0}% used", (1 - freeShare) * 100),
                        freeShare < 0.10 ? "BadInk" : freeShare < 0.20 ? "WarnInk" : "Accent", Loc.T("Used space. {0}", drive.Detail)));
                }
                partitions.Children.Add(space);
            }
            var left = Surface(partitions);
            left.Margin = new Thickness(0, 0, 4, 0);
            var right = Surface(DriveHealth(checks, disk.First()));
            right.Margin = new Thickness(4, 0, 0, 0);
            Grid.SetColumn(right, 1);
            row.Children.Add(left);
            row.Children.Add(right);
            tiles.Children.Add(row);
        }
        if (drives.Length == 0) tiles.Children.Add(Surface(Text("No drives were read yet.", 13, "Muted")));
        overview.Children.Add(tiles);
    }



    // Rows go straight into the group, so its last row is the last child and the page can trim the spacing under it like for every other group.
    static void MoveChildren(StackPanel from, Panel to)
    {
        foreach (var child in from.Children.Cast<UIElement>().ToList()) { from.Children.Remove(child); to.Children.Add(child); }
    }

    // Hibernation and Fast Startup, folded into Maintenance. The readings live in Health.
    void PowerControls()
    {
        var checks = Checks("Power");
        // A plain group like Recovery and Scheduled restart, so the spacing matches.
        var power = Group("Power");
        var hibernate = new StackPanel();
        var hibernateRows = new List<UIElement>();
        var fullOn = PageActions("Power").FirstOrDefault(x => x.Arguments is ["hibernate", "full"] && !x.Preview);
        var fullOff = PageActions("Power").FirstOrDefault(x => x.Arguments is ["rollback", "type"]);
        bool? full = checks.FirstOrDefault(e => e.Module == "Hibernation")?.Metrics?.GetValueOrDefault("Full") is { } f ? f != 0 : null;
        if (fullOn != null && fullOff != null && full != null)
        {
            var toggle = new CheckBox { Style = (Style)FindResource("SettingsSwitch"), IsChecked = full == true };
            AutomationProperties.SetName(toggle, Loc.T("Full hibernation"));
            AutomationProperties.SetAutomationId(toggle, "FullHibernation");
            Dim(toggle, fullOn);
            async void Changed(object sender, RoutedEventArgs args)
            {
                if (IsBusy) return;
                bool wanted = toggle.IsChecked == true;
                if (wanted == (full == true)) return;
                await RunAction("Power", wanted ? fullOn : fullOff);
                Render();
            }
            toggle.Checked += Changed;
            toggle.Unchecked += Changed;
            var label = new StackPanel();
            label.Children.Add(Text("Full hibernation"));
            label.Children.Add(Text("Lets the PC hibernate completely. Uses some disk space.", 12, "Muted", margin: new Thickness(0, 2, 0, 0)));
            hibernateRows.Add(Aligned(WithIcon("\uE708", label), toggle));
        }
        // Each timeout is one line: a switch (WinSteady sets it, or puts Windows back as it was) and the minutes.
        var hibernation = checks.FirstOrDefault(e => e.Module == "Hibernation")?.Metrics;
        bool? fullMode = hibernation?.GetValueOrDefault("Full") is { } fm ? fm != 0 : null;
        UIElement? TimeoutRow(string key, string title, string side, string icon)
        {
            var setting = PageActions("Power").FirstOrDefault(a => a.Preference == key);
            var apply = PageActions("Power").FirstOrDefault(a => a.Arguments is ["hibernate", var s] && s == side && !a.Preview);
            var undo = PageActions("Power").FirstOrDefault(a => a.Arguments is ["rollback", var s] && s == side);
            if (setting == null || apply == null || undo == null || SettingRow(setting, "Power", bare: true) is not FrameworkElement minutes) return null;
            bool applied = hibernation?.GetValueOrDefault(side == "ac" ? "AcSeconds" : "DcSeconds") is > 0;
            var toggle = new CheckBox { Style = (Style)FindResource("SettingsSwitch"), IsChecked = applied, IsEnabled = fullMode != false, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(toggle, Loc.T(title));
            AutomationProperties.SetAutomationId(toggle, key + "-On");
            async void Changed(object sender, RoutedEventArgs args)
            {
                if (IsBusy) return;
                bool wanted = toggle.IsChecked == true;
                if (wanted == applied) return;
                await SwitchSettled();
                await RunAction("Power", wanted ? apply : undo);
                Render();
            }
            toggle.Checked += Changed;
            toggle.Unchecked += Changed;
            Dim(toggle, apply);
            minutes.IsEnabled = applied && !UserMode;
            toggle.Checked += (_, _) => minutes.IsEnabled = !UserMode;
            toggle.Unchecked += (_, _) => minutes.IsEnabled = false;
            var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            label.Children.Add(Text(title));
            // The timer counts time asleep: where Windows never sleeps, it never starts.
            var sleep = System.Text.RegularExpressions.Regex.Match(checks.FirstOrDefault(e => e.Module == "Sleep" && e.Detail.StartsWith("Sleep timeout", StringComparison.Ordinal))?.Detail ?? "", @"AC (\d+) s · battery (\d+) s");
            bool neverSleeps = sleep.Success && sleep.Groups[side == "ac" ? 1 : 2].Value == "0";
            label.Children.Add(Text(fullMode == false ? "Needs Full hibernation. Turn it on above."
                : neverSleeps && !WinSteady.Windows.PowerState.HasBattery() ? "Windows never puts this PC to sleep, so this never happens. Set a sleep time in Windows power settings."
                : neverSleeps ? Loc.T("Windows never puts this PC to sleep {0}, so this never happens. Set a sleep time in Windows power settings.", Loc.T(side == "ac" ? "when plugged in" : "on battery"))
                : !applied ? "Off: Windows has no timer for this. Turn the switch on to use the time shown."
                : "Only starts counting once the PC is asleep. After this long asleep, it hibernates.", 12, neverSleeps && fullMode != false ? "WarnInk" : "Muted", margin: new Thickness(0, 2, 0, 0)));
            // Minutes first, switch at the right edge, so every switch on the page sits in one column.
            toggle.Margin = new Thickness(12, 0, 0, 0);
            var line = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { minutes, toggle } };
            return Aligned(WithIcon(icon, label), line);
        }
        // A desktop is always plugged in: one timer, without the battery one.
        bool laptop = WinSteady.Windows.PowerState.HasBattery();
        var timeouts = (laptop
            ? new[] { TimeoutRow("HibernateMinutes", "Hibernate when plugged in", "ac", PlugIcon), TimeoutRow("HibernateBatteryMinutes", "Hibernate on battery", "dc", "\uEBA0") }
            : new[] { TimeoutRow("HibernateMinutes", "Hibernate after sleep", "ac", "\uE708") }).OfType<UIElement>().ToList();
        hibernateRows.AddRange(timeouts);
        if (hibernateRows.Count > 0) hibernate.Children.Add(RowGroup(hibernateRows, 72));
        if (!backend.Features.Settings) hibernate.Children.Add(Empty("Changing hibernation mode is restricted in this build."));
        MoveChildren(hibernate, power);

        var startup = new StackPanel();
        double? startupOn = checks.FirstOrDefault(e => e.Module == "Fast Startup")?.Metrics?.GetValueOrDefault("Enabled");
        var off = PageActions("Power").FirstOrDefault(x => x.Arguments is ["faststartup", "disable"]);
        var on = PageActions("Power").FirstOrDefault(x => x.Arguments is ["faststartup", "enable"]);
        if (startupOn != null && off != null && on != null)
        {
            // One switch instead of a Turn on / Turn off pair. Declining the confirmation puts it back where it was.
            // The switch says "full shutdown", the opposite of Fast Startup: on means Fast Startup is off.
            var toggle = new CheckBox { Style = (Style)FindResource("SettingsSwitch"), IsChecked = startupOn == 0 };
            AutomationProperties.SetName(toggle, Loc.T("Full shutdown"));
            AutomationProperties.SetAutomationId(toggle, "FastStartup");
            Dim(toggle, off);
            Help(toggle, "Shuts Windows down completely. This turns Fast Startup off.");
            async void Changed(object sender, RoutedEventArgs args)
            {
                if (IsBusy) return;
                bool fullShutdown = toggle.IsChecked == true;
                if (fullShutdown == (startupOn == 0)) return;
                await RunAction("Power", fullShutdown ? off : on);
                Render();
            }
            toggle.Checked += Changed;
            toggle.Unchecked += Changed;
            var label = new StackPanel();
            label.Children.Add(Text("Full shutdown"));
            label.Children.Add(Text("Windows starts clean every time instead of resuming from Fast Startup. Avoids half-applied updates and driver trouble.", 12, "Muted", margin: new Thickness(0, 2, 0, 0)));
            startup.Children.Add(RowGroup([Aligned(WithIcon("\uE7E8", label), toggle)], 72));
        }
        else ActionRows(startup, a => a.Arguments is ["faststartup", _]);
        if (!backend.Features.Settings) startup.Children.Add(Empty("Changing Fast Startup is restricted in this build."));
        MoveChildren(startup, power);
    }



    // What still needs a look: the latest run of each routine, when it did not work. A run that was only postponed,
    // or that a later run made good, needs nothing from anyone.
    // What History lists. Changing a setting is not maintenance, and neither is a restore point that was not
    // needed: those only show when they failed. A postponed restore point goes away once a later one succeeds.
    static Result[] Listed(IEnumerable<Result> history)
    {
        var all = history.ToArray();
        var restored = all.Where(r => r.Success && r.Action.Job == Job.RestorePoint).Select(r => r.Started).DefaultIfEmpty(DateTimeOffset.MinValue).Max();
        return all.Where(r => !(r.Success && (r.Action.Job is Job.Hibernate or Job.Rollback or Job.TrimEnable
                || r.Action.Job == Job.RestorePoint && r.Detail?.StartsWith("A restore point from the last 24 hours", StringComparison.Ordinal) == true)
            || r.Action.Job == Job.RestorePoint && r.Status == Outcome.Deferred && r.Started <= restored)).ToArray();
    }

    static HashSet<Result> Unresolved(IEnumerable<Result> history) => history
        .Where(r => r.Status is not (Outcome.Skipped or Outcome.NotDue or Outcome.Deferred))
        .GroupBy(r => (r.Action.Job, r.Action.Target))
        .Select(g => g.MaxBy(r => r.Started)!)
        .Where(r => !r.Success && r.Status != Outcome.Running)
        .ToHashSet();

    void History()
    {
        // One question: what happened, and does anything need me? The summary and the controls share one line.
        var recent = new StackPanel();
        Add(recent);
        var filters = new ComboBox { Width = 160, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
            ItemsSource = new[] { "All results", "Needs attention", "Successful", "Repairs" }.Select(Loc.T).ToArray(), SelectedIndex = historyFilter };
        AutomationProperties.SetName(filters, Loc.T("Filter maintenance history"));
        var export = Button("Export report", Export, id: "ExportReport");
        export.IsEnabled = summary != null;
        Help(export, "Save a redacted HTML or JSON report.");
        ToolTipService.SetShowOnDisabled(export, true);
        var all = Listed(operationHistory ?? summary?.History ?? []);
        var summaryLine = new StackPanel();
        if (all.Length > 0)
        {
            int open = Unresolved(all).Count;
            var latest = all.Max(r => r.Ended is { } end && end >= r.Started ? end : r.Started);
            summaryLine.Children.Add(Text(open == 0 ? "Everything ran fine" : open == 1 ? "1 result needs attention" : Loc.T("{0} results need attention", open), 16, open == 0 ? "Ink" : "WarnInk", FontWeights.SemiBold));
            summaryLine.Children.Add(Text(all.Length == 1 ? Loc.T("Last run {0} · 1 result", Presentation.Time(latest)) : Loc.T("Last run {0} · {1} results", Presentation.Time(latest), all.Length), 12, "Muted", margin: new Thickness(0, 2, 0, 0)));
        }
        else summaryLine.Children.Add(Text("No activity yet", 16, "Ink", FontWeights.SemiBold));
        var repairs = all.Where(r => r.Status == Outcome.Repaired && r.Started > DateTimeOffset.Now.AddYears(-1)).OrderByDescending(r => r.Started).ToArray();
        if (repairs.Length != 0)
        {
            var fixedLine = Text(Loc.T("WinSteady fixed {0} {1} in the last year · last on {2:d}", repairs.Length, Loc.T(repairs.Length == 1 ? "problem" : "problems"), repairs[0].Started.LocalDateTime), 12, "GoodInk", margin: new Thickness(0, 6, 0, 0));
            fixedLine.Cursor = System.Windows.Input.Cursors.Hand;
            AutomationProperties.SetName(fixedLine, Loc.T("Show repairs"));
            fixedLine.MouseLeftButtonUp += (_, _) => filters.SelectedIndex = 3;
            summaryLine.Children.Add(fixedLine);
        }
        // The summary and the controls are one card, like Automatic maintenance.
        recent.Children.Add(RowGroup([Aligned(WithIcon("\uE81C", summaryLine), new StackPanel { Orientation = Orientation.Horizontal, Children = { filters, export } })]));
        var list = new StackPanel();
        recent.Children.Add(list);
        void Fill()
        {
            list.Children.Clear();
            var unresolved = Unresolved(operationHistory ?? summary?.History ?? []);
            var records = Listed(operationHistory ?? summary?.History ?? []).Where(result => historyFilter switch
            {
                1 => unresolved.Contains(result),
                2 => result.Success, 3 => result.Status == Outcome.Repaired, _ => true
            }).OrderByDescending(result => result.Started).ToArray();
            if (records.Length == 0) list.Children.Add(Empty(historyFilter == 0 ? "Nothing has run yet. Results appear here after your first scan or check." : "No results match this filter."));
            // The same thing several times in a day is one row with a count.
            var rows = records.GroupBy(r => (r.Started.LocalDateTime.Date, r.Action.Job, r.Action.Target, r.Action.Manual, r.Status, r.Success, r.Health))
                .Select(g => (Latest: g.First(), Times: g.Count())).ToArray();
            int shown = showAllHistory ? rows.Length : 5;
            // Grouped by day like a protection history: one heading per day, one panel of rows under it.
            foreach (var day in rows.Take(shown).GroupBy(r => r.Latest.Started.LocalDateTime.Date))
            {
                string label = day.Key == DateTime.Today ? "Today" : day.Key == DateTime.Today.AddDays(-1) ? "Yesterday" : day.Key.ToString("D", System.Globalization.CultureInfo.CurrentCulture);
                var group = CreateGroup(label);
                group.Children.Add(RowGroup(day.Select(r => ResultRow(r.Latest, r.Times))));
                list.Children.Add(group);
            }
            if (rows.Length > 5)
                list.Children.Add(Button(showAllHistory ? "Show fewer" : Loc.T("Show all {0}", rows.Length), () => { showAllHistory = !showAllHistory; Fill(); }));
        }
        filters.SelectionChanged += (_, _) => { historyFilter = filters.SelectedIndex; Fill(); };
        Fill();
        // Only while something waits for a review. A crash can leave only a private journal, with no published history yet.
        // The same journal exists while a step is running, which is not an interruption.
        var left = backend.Activity() == null ? backend.Journal : null;
        if (backend.Installed && (left != null || Presentation.NeedsReview(operationHistory ?? summary?.History ?? [])))
        {
            var journal = new StackPanel();
            if (left is { } pending)
                journal.Children.Add(Text(Presentation.JobLabel(pending.Action.Job) + " · " + Presentation.Time(pending.Started), 14, "WarnInk"));
            ActionRows(journal, a => a.Arguments is ["reconcile"]);
            PageBody.Children.Add(Category("journal", "Interrupted operations", "\uE81C", journal));
        }
    }

    void Preferences()
    {
        PolicyAccess();
        // One pause for everything that runs by itself: maintenance, restarts and updates.
        if (backend.Installed && PageActions("Maintenance").FirstOrDefault(a => a.Preference == "PauseDays") is { } pauseAction)
        {
            DateTimeOffset? Until() => currentSettings?.PausedUntil is { } u && u > DateTimeOffset.UtcNow ? u : null;
            var pauseText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            pauseText.Children.Add(Text("Pause WinSteady"));
            var pauseDetail = Text("", 12, "Muted", margin: new Thickness(0, 2, 0, 0));
            pauseText.Children.Add(pauseDetail);
            void Describe()
            {
                if (Until() is { } u) pauseDetail.Text = Loc.T("Paused until {0}. Nothing runs by itself until then.", Presentation.Time(u));
                else pauseDetail.Text = Loc.T("Stops everything WinSteady does by itself: maintenance, restarts and updates.");
            }
            Describe();
            bool paused = Until() != null;
            var lengths = new[] { (Loc.T("1 hour"), "1h"), (Loc.T("{0} hours", 4), "4h"), (Loc.T("1 day"), "1"), (Loc.T("{0} days", 3), "3"),
                (Loc.T("1 week"), "7"), (Loc.T("2 weeks"), "14"), (Loc.T("1 month"), "30") };
            var length = new ComboBox { ItemsSource = lengths.Select(x => x.Item1).ToArray(), SelectedIndex = 2, Width = 120, MinHeight = 32, Padding = new Thickness(8, 3, 5, 3), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            AutomationProperties.SetName(length, Loc.T("Pause length"));
            AutomationProperties.SetAutomationId(length, "PauseLength");
            Dim(length, pauseAction);
            // While paused, the length becomes the time left, counting down to the second.
            var countdown = Text("", 14, margin: new Thickness(0, 0, 12, 0));
            countdown.VerticalAlignment = VerticalAlignment.Center;
            System.Windows.Documents.Typography.SetNumeralAlignment(countdown, FontNumeralAlignment.Tabular);
            AutomationProperties.SetName(countdown, Loc.T("Time left in the pause"));
            void Count()
            {
                if (Until() is not { } u) return;
                var left = u - DateTimeOffset.UtcNow;
                if (left < TimeSpan.Zero) left = TimeSpan.Zero;
                string clock = left.ToString(@"hh\:mm\:ss", System.Globalization.CultureInfo.InvariantCulture);
                countdown.Text = left.TotalDays >= 1 ? Loc.T("{0} d", (int)left.TotalDays) + " " + clock : clock;
            }
            Count();
            Button? toggle = null;
            toggle = Button(paused ? "Unpause" : "Pause", async () =>
            {
                string value = Until() == null ? lengths[Math.Max(0, length.SelectedIndex)].Item2 : "0";
                // Saving takes a few seconds, so the button says so at once and takes no second click.
                toggle!.IsEnabled = false;
                toggle.Content = Loc.T(value == "0" ? "Unpausing…" : "Pausing…");
                await CommitEdit("Maintenance", pauseAction, value);
                Render();
            }, id: "PauseWinSteady");
            toggle.Margin = new Thickness(0);
            Dim(toggle, pauseAction);
            var pauseLine = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { paused ? countdown : length, toggle } };
            var tick = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(paused ? 1 : 20) };
            tick.Tick += (_, _) => { if ((Until() != null) != paused) Render(); else { Count(); Describe(); } };
            tick.Start();
            pauseLine.Unloaded += (_, _) => tick.Stop();
            Add(RowGroup([Aligned(WithIcon("\uE769", pauseText), pauseLine)], 72));
        }
        var picker = new ComboBox { ItemsSource = new[] { "System", "Light", "Dark" }.Select(Loc.T).ToArray(), SelectedIndex = theme, Width = 220, MinHeight = 32, Padding = new Thickness(8, 3, 5, 3), VerticalAlignment = VerticalAlignment.Center };
        themePicker = picker;
        AutomationProperties.SetName(picker, Loc.T("Appearance"));
        AutomationProperties.SetAutomationId(picker, "ThemePicker");
        picker.SelectionChanged += (_, _) => SetTheme(picker.SelectedIndex, true);
        Help(picker, "System follows the Windows app theme.");
        // In user mode every setting is an administrator's, the app's own look and start-up included.
        picker.IsEnabled = !UserMode;
        var description = Text("App theme");
        var language = new ComboBox { ItemsSource = Languages.All.Select(x => x.Tag == Languages.Automatic ? Loc.T(x.Name) : x.Name).ToArray(), Width = 220, MinHeight = 32, Padding = new Thickness(8, 3, 5, 3), MaxDropDownHeight = 320, VerticalAlignment = VerticalAlignment.Center,
            SelectedIndex = Math.Max(0, Array.FindIndex(Languages.All, x => x.Tag == shell.Language)) };
        AutomationProperties.SetName(language, Loc.T("Language"));
        AutomationProperties.SetAutomationId(language, "LanguagePicker");
        language.SelectionChanged += (_, _) => { if (language.SelectedIndex >= 0) SetShell(shell with { Language = Languages.All[language.SelectedIndex].Tag }); };
        language.IsEnabled = !UserMode;
        var languageText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        languageText.Children.Add(Text("Language"));
        languageText.Children.Add(Text("Automatic follows Windows. English is used when a translation is missing.", 12, "Muted", margin: new Thickness(0, 2, 0, 0)));
        void Section(string key, string title, string glyph, params UIElement[] content)
        {
            var panel = new StackPanel();
            foreach (var element in content) panel.Children.Add(element);
            PageBody.Children.Add(Category(key, title, glyph, panel));
        }
        Section("appearance", "Appearance", "\uE790", RowGroup([Aligned(WithIcon("\uE790", description), picker), Aligned(WithIcon("\uE774", languageText), language)]));
        Action? dependsOnTray = null;
        CheckBox ShellSwitch(string id, string name, string text, string glyph, bool on, Func<ShellPrefs, bool, ShellPrefs> change, List<UIElement> rows)
        {
            var box = new CheckBox { Style = (Style)FindResource("SettingsSwitch"), IsChecked = on, IsEnabled = !UserMode };
            AutomationProperties.SetName(box, Loc.T(name));
            AutomationProperties.SetAutomationId(box, id);
            async void Changed(object sender, RoutedEventArgs args)
            {
                bool on = box.IsChecked == true;
                await SwitchSettled();
                SetShell(change(shell, on));
                // Only the switch that depends on another needs updating; rebuilding the page would stall the window.
                dependsOnTray?.Invoke();
            }
            box.Checked += Changed;
            box.Unchecked += Changed;
            var label = new StackPanel();
            label.Children.Add(Text(name));
            label.Children.Add(Text(text, 12, "Muted", margin: new Thickness(0, 2, 0, 0)));
            rows.Add(Aligned(WithIcon(glyph, label), box));
            return box;
        }
        // Start-up behaviour is one card: start with Windows, minimized and tray icon.
        var startup = new List<UIElement>();
        if (backend.Installed || DesignMode)
        {
            ShellSwitch("RunAtLogon", "Start with Windows", "Opens WinSteady when you sign in.", "\uE7E8", shell.RunAtLogon, (s, on) => s with { RunAtLogon = on }, startup);
            // It covers every opening, by hand too, so it does not depend on Start with Windows.
            ShellSwitch("StartMinimized", "Start minimized", "WinSteady opens in the tray instead of a window.", "\uE921", shell.StartMinimized, (s, on) => s with { StartMinimized = on }, startup);
        }
        ShellSwitch("TrayIcon", "Show tray icon", "Shows WinSteady in the notification area, with its status and quick actions.", "\uE977", shell.TrayIcon, (s, on) => s with { TrayIcon = on }, startup);
        var closeToTray = ShellSwitch("CloseToTray", "Minimize to tray when closed", "Closing the window keeps WinSteady running in the tray. Turn off to exit when you close it.", "\uE73F", shell.CloseToTray, (s, on) => s with { CloseToTray = on }, startup);
        closeToTray.IsEnabled = shell.TrayIcon && !UserMode;
        dependsOnTray = () => closeToTray.IsEnabled = shell.TrayIcon && !UserMode;
        // Like every setting here, only the administrator window changes it. A normal window then asks for elevation when it opens.
        if (backend.Installed || DesignMode)
            ShellSwitch("StartElevated", "Start as administrator", "Asks for administrator access each time WinSteady opens. Windows shows its prompt every time.", "\uE7EF", shell.StartElevated, (s, on) => s with { StartElevated = on }, startup);
        // Start-up and notifications are both about how the app behaves, so they share one card.
        if (backend.Installed && PageActions("Maintenance").FirstOrDefault(x => x.Preference == "NotifySuccess") is { } notify)
        {
            startup.Add(SettingRow(notify, "Maintenance"));
            if (!backend.Features.Automation) startup.Add(Empty("Success notifications are unavailable in this build."));
        }
        if (startup.Count > 0) Section("general", "General", "\uE713", RowGroup(startup));
        if (backend.Installed)
        {
            // Set once and rarely touched, so they live here and not beside the routines.
            var limits = new List<UIElement>();
            foreach (var (owner, key) in new[] { ("Maintenance", "MaxCpuPercent"), ("Maintenance", "AllowWindowsUpdateSource"), ("Maintenance", "RetryLimit"), ("Cleanup", "TempDays") })
                if (PageActions(owner).FirstOrDefault(x => x.Preference == key) is { } limit) limits.Add(SettingRow(limit, owner));
            if (limits.Count != 0) Section("limits", "Maintenance limits", "\uE9D9", RowGroup(limits));

            var disk = new StackPanel();
            SettingsRows(disk, "Maintenance", "WarningGiB", "CriticalGiB", "WarningPercent", "CriticalPercent");
            Section("thresholds", "Storage", "\uEDA2", disk);

            var data = new StackPanel();
            var keep = new List<UIElement>();
            if (PageActions("History").FirstOrDefault(a => a.Preference == "HistoryDays") is { } historyDays) keep.Add(SettingRow(historyDays, "History"));
            if (PageActions("Cleanup").FirstOrDefault(a => a.Preference == "LogDays") is { } logDays) keep.Add(SettingRow(logDays, "Cleanup"));
            Border? wipeCard = null;
            if (PageActions("Settings").FirstOrDefault(a => a.Arguments is ["history", "clear"]) is { } wipe)
            {
                var wipeText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                wipeText.Children.Add(Text("Clear history"));
                wipeText.Children.Add(Text("Removes the list of past results on the History page. Schedules and settings stay.", 12, "Muted", margin: new Thickness(0, 2, 0, 0)));
                var wipeButton = Button("Clear", async () => await RunAction("Settings", wipe), id: "ClearHistory");
                Dim(wipeButton, wipe);
                AutomationProperties.SetName(wipeButton, Loc.T("Clear history"));
                wipeButton.Margin = new Thickness(0);
                Track(wipeButton, "Clear", (Job)255);
                // Its own card, tall like the one for Pause, with the button at the same place and size.
                wipeCard = RowGroup([Aligned(WithIcon("\uE74D", wipeText), wipeButton)], 72);
                wipeCard.Margin = new Thickness(0, 8, 0, 0);
            }
            if (keep.Count != 0) data.Children.Add(RowGroup(keep));
            if (wipeCard != null) data.Children.Add(wipeCard);
            Section("data", "Data", "\uE8B7", data);
        }
    }

    // One row: the version and what the last check found, with Check now, and Install now when something newer is out.
    UIElement UpdateRow()
    {
        var status = Text(Loc.T("Version {0}", backend.Version), 12, "Muted", margin: new Thickness(0, 2, 0, 0));
        var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        // The author sits on the name's line, so the card keeps two lines.
        var name = Text("WinSteady", 16, "Ink", FontWeights.SemiBold);
        var author = new System.Windows.Documents.Run("   " + Loc.T("By {0}", "Luiz Bizzio")) { FontSize = 12, FontWeight = FontWeights.Normal };
        author.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Muted");
        name.Inlines.Add(author);
        label.Children.Add(name);
        label.Children.Add(status);
        var install = Button("Install now", () => { }, id: "InstallUpdate", primary: true);
        install.Visibility = Visibility.Collapsed;
        install.Margin = new Thickness(0, 0, 8, 0);
        install.IsEnabled = !UserMode;
        var check = Button("Check for updates", () => { }, id: "CheckUpdates");
        check.Margin = new Thickness(0);
        check.IsEnabled = !UserMode;
        UpdateOffer? offer = pendingUpdate;
        void Offered(UpdateOffer found)
        {
            offer = pendingUpdate = found;
            status.Text = Loc.T("Version {0} is available. You have {1}.", found.Version, backend.Version);
            install.Visibility = Visibility.Visible;
        }
        if (offer != null) Offered(offer);
        check.Click += async (_, _) =>
        {
            check.IsEnabled = false;
            status.Text = Loc.T("Checking…");
            try
            {
                if (await backend.CheckForUpdate(CancellationToken.None) is { } found) Offered(found);
                else
                {
                    pendingUpdate = offer = null;
                    install.Visibility = Visibility.Collapsed;
                    status.Text = Loc.T("Version {0} · You are up to date.", backend.Version);
                }
            }
            catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException or InvalidOperationException or System.Text.Json.JsonException)
            {
                // With a number GitHub answered and refused. Without one there was no connection.
                status.Text = Loc.T("Could not reach GitHub. Try again later.") +
                    (ex is System.Net.Http.HttpRequestException { StatusCode: { } code } ? $" (HTTP {(int)code})" : "");
            }
            finally { check.IsEnabled = !UserMode; }
        };
        install.Click += async (_, _) =>
        {
            if (offer == null) return;
            install.IsEnabled = check.IsEnabled = false;
            await InstallUpdate(offer, message => status.Text = Loc.T(message));
            install.IsEnabled = check.IsEnabled = !UserMode;
        };
        return Aligned(WithIcon("\uE946", label), new StackPanel { Orientation = Orientation.Horizontal, Children = { install, check } });
    }

    UpdateOffer? pendingUpdate;
    bool updating;

    async Task InstallUpdate(UpdateOffer offer, Action<string> report)
    {
        if (updating) return;
        updating = true;
        try
        {
            if (DesignMode)
            {
                report("Design Preview: WinSteady would restart now to finish the update.");
                return;
            }
            // 1. WinGet, which enforces the catalog hash itself. 2. A download whose signature matches the
            // publisher built into this app. 3. Otherwise nothing runs: the official release page opens instead.
            if (backend.Installed && await Task.Run(WinGetUpdate.Locate) != null)
            {
                report("Checking the WinGet package…");
                if (!IsVisible) return;
                bool started = false;
                try { await WinGetUpdate.StartAsync(offer, () => IsVisible && !IsBusy && pendingUpdate == offer, CancellationToken.None); started = true; }
                // Not in the WinGet catalog yet, not verified, or WinGet too slow or unreachable: never forced, and the other ways still apply.
                catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or System.Net.Http.HttpRequestException or System.ComponentModel.Win32Exception) { }
                if (started) { ExitApp(); return; }
                // The window closed or another update was chosen meanwhile.
                if (!IsVisible || IsBusy || pendingUpdate != offer) return;
            }
            if (backend.Installed && Updater.PublisherConfigured)
            {
                var update = await backend.PrepareUpdate(offer, new Progress<string>(report), CancellationToken.None);
                if (!IsVisible || IsBusy || pendingUpdate != offer) return;
                backend.InstallUpdate(update);
                ExitApp();
                return;
            }
            OpenReleasePage(offer, report);
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException or InvalidOperationException or System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException or System.ComponentModel.Win32Exception)
        { report("The update could not be verified or started. Try again later."); }
        finally { updating = false; }
    }

    // The manual way: the official GitHub page of this exact release. The person downloads and runs it.
    void OpenReleasePage(UpdateOffer offer, Action<string> report)
    {
        string page = Updater.ReleasePage(offer.Version);
        report(OpenPage(page) ? Loc.T("The release page for version {0} is open. Download WinSteady-Setup there and run it.", offer.Version)
            : Loc.T("Download version {0} from {1}", offer.Version, page));
    }

    // A page of the project in the browser of the signed-in user. A browser is never started with administrator rights, so the
    // administrator window asks the desktop to open it. False when it could not, and the address is shown instead.
    bool OpenPage(string uri)
    {
        try
        {
#if !WINSTEADY_DESIGN_PREVIEW
            if (backend.Administrator) { global::WinSteady.App.UserMode.Open(uri); return true; }
#endif
            using var launch = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri) { UseShellExecute = true });
            return true;
        }
        // The desktop shell can be missing or belong to another account, and answers with many kinds of error.
        catch (Exception) { return false; }
    }

    // Looks for a new version 30 seconds after opening and then once a day, as the app can stay in the tray for weeks.
    // The time is read from the clock, so the hours the PC sleeps count too.
    void WatchUpdates()
    {
        var next = DateTimeOffset.UtcNow.AddSeconds(30);
        int failures = 0;
        bool looking = false;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        timer.Tick += async (_, _) =>
        {
            var now = DateTimeOffset.UtcNow;
            // A clock that was ahead and has been corrected must not put the next check months away.
            if (next - now > TimeSpan.FromDays(1)) next = now;
            if (looking || updating || now < next || !shell.AutoUpdate || currentSettings?.PauseDays > 0) return;
            looking = true;
            failures = await LookForUpdate() ? 0 : failures + 1;
            next = DateTimeOffset.UtcNow + Updater.NextCheck(failures);
            looking = false;
        };
        timer.Start();
        Closed += (_, _) => timer.Stop();
    }

    // Reads metadata only. No package is fetched before the user chooses to update. False when GitHub did not answer.
    async Task<bool> LookForUpdate()
    {
        try
        {
            var offer = await backend.CheckForUpdate(CancellationToken.None);
            // Said once per version, not every day.
            if (offer == null || !shell.AutoUpdate || Updater.Declined(offer.Version) || updating || pendingUpdate?.Version == offer.Version) return true;
            pendingUpdate = offer;
            if (Page == "About") Render();
            tray?.ShowBalloonTip(5000, "WinSteady", Loc.T("Version {0} is available. You have {1}.", offer.Version, backend.Version), System.Windows.Forms.ToolTipIcon.None);
            return true;
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException or InvalidOperationException or System.Text.Json.JsonException or System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException) { return false; }
    }

    TextBlock CenteredText(string s) { var b = Text(s, 12, "Muted", margin: new Thickness(10, 0, 10, 0)); b.VerticalAlignment = VerticalAlignment.Center; return b; }

    void About()
    {
        const string repository = "https://github.com/" + Updater.Repository;
        // The name, the version and its updates are one card.
        // Updates install for every account, so only an administrator checks for them or changes how.
        var auto = new CheckBox { Style = (Style)FindResource("SettingsSwitch"), IsChecked = shell.AutoUpdate, VerticalAlignment = VerticalAlignment.Center, IsEnabled = !UserMode };
        const string updateLabel = "Check for updates automatically";
        AutomationProperties.SetName(auto, Loc.T(updateLabel));
        AutomationProperties.SetAutomationId(auto, "AutoUpdate");
        auto.Checked += (_, _) => SetShell(shell with { AutoUpdate = true });
        auto.Unchecked += (_, _) => SetShell(shell with { AutoUpdate = false });
        var autoText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        autoText.Children.Add(Text(updateLabel));
        autoText.Children.Add(Text("Checks GitHub for new versions. WinGet handles installation when available.", 12, "Muted", margin: new Thickness(0, 2, 0, 0)));
        Add(RowGroup([UpdateRow(), Aligned(WithIcon("\uE895", autoText), auto)], 72));
        UIElement Row(string title, string detail, string icon, string label, Action run, string id)
        {
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(Text(title));
            text.Children.Add(Text(detail, 12, "Muted", margin: new Thickness(0, 2, 0, 0)));
            var button = Button(label, run, id: id);
            AutomationProperties.SetName(button, $"{Loc.T(label)}: {Loc.T(title)}");
            button.Margin = new Thickness(0);
            return Aligned(WithIcon(icon, text), button);
        }
        UIElement Link(string title, string detail, string icon, string label, string uri, string id) => Row(title, detail, icon, label, () =>
        {
            if (!DesignMode && !OpenPage(uri)) Announce(uri);
        }, id);
        Add(RowGroup([
            Link("GitHub repository", "github.com/" + Updater.Repository, "\uE943", "Open", repository, "OpenRepository"),
            Link("Report a problem", "Opens a new issue on GitHub.", "\uEBE8", "Open", repository + "/issues/new", "ReportProblem"),
            Link("Release notes", "What changed in each version.", "\uE7C3", "Open", repository + "/releases", "OpenReleases")
        ], 72));
        var help = new List<UIElement>();
        if (backend.Installed) help.Add(Row("Welcome guide", "Go through the first-time choices again.", "\uE897", "Open", ShowWelcome, "OpenWelcome"));
        Button? copy = null;
        var infoRow = Row("System info", "Version and Windows details, to paste into a report.", "\uE8C8", "Copy", async () =>
        {
            // The button itself says it worked, so no message appears anywhere.
            string info = $"WinSteady {backend.Version}\n{System.Runtime.InteropServices.RuntimeInformation.OSDescription} {System.Runtime.InteropServices.RuntimeInformation.OSArchitecture}";
            try { Clipboard.SetText(info); copy!.Content = Loc.T("Copied"); }
            catch (System.Runtime.InteropServices.COMException) { copy!.Content = Loc.T("Busy"); }
            await Task.Delay(1500);
            copy!.Content = Loc.T("Copy");
        }, "CopySystemInfo");
        copy = ((Panel)infoRow).Children.OfType<Button>().FirstOrDefault();
        help.Add(infoRow);
        Add(RowGroup(help, 72));
        var privacy = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        privacy.Children.Add(Text("Privacy"));
        privacy.Children.Add(Text("WinSteady sends nothing about you or your PC. It contacts GitHub to look for updates, and a Windows repair may download files from Windows Update.", 12, "Muted", margin: new Thickness(0, 2, 0, 0)));
        Add(RowGroup([
            WithIcon("\uE72E", privacy),
            Link("License", "Apache License 2.0", "\uE8A5", "Read", repository + "/blob/main/LICENSE", "OpenLicense"),
            Link("Third-party licenses", ".NET and Inno Setup.", "\uE8F1", "Read", repository + "#license", "OpenThirdParty")
        ], 72));
    }

}
