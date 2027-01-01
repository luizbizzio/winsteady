using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using WinSteady.Core;

namespace WinSteady.App;

public partial class MainWindow
{

    // Sections are always open: a heading with its rows underneath, no collapsing.
    StackPanel Category(string key, string title, string icon, UIElement content, string? status = null)
    {
        var section = new StackPanel();
        // The first block of a page is the state itself, so it needs no heading of its own.
        if (title == "Current state")
        {
            section.Children.Add(content);
            AutomationProperties.SetAutomationId(section, "Category-" + key);
            AutomationProperties.SetName(section, title);
            return section;
        }
        var head = SectionHeading(title, icon, status);
        section.Children.Add(head);
        section.Children.Add(content);
        AutomationProperties.SetAutomationId(section, "Category-" + key);
        AutomationProperties.SetName(section, title);
        return section;
    }
    // Every section on every page starts the same way. The rows above end with their own gap, so the
    // space before a heading is always that gap plus this top margin.
    DockPanel SectionHeading(string title, string icon = "", string? status = null)
    {
        var head = new DockPanel { Margin = new Thickness(0, 10, 0, 8) };
        if (!string.IsNullOrEmpty(status))
        {
            var count = Text(status, 12, "Muted");
            count.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(count, Dock.Right);
            head.Children.Add(count);
        }
        var text = Text(title, 15, "AccentText", FontWeights.SemiBold);
        AutomationProperties.SetHeadingLevel(text, AutomationHeadingLevel.Level2);
        var line = new StackPanel { Orientation = Orientation.Horizontal, Children = { text } };
        if (!string.IsNullOrEmpty(icon))
        {
            var glyph = Glyph(icon, 16, "AccentText");
            glyph.Margin = new Thickness(0, 0, 8, 0);
            glyph.VerticalAlignment = VerticalAlignment.Center;
            line.Children.Insert(0, glyph);
        }
        head.Children.Add(line);
        return head;
    }

    sealed record Choice(string Label, string Value)
    {
        public override string ToString() => Label;
    }

    static TextBlock Text(string text, double size = 14, string brush = "Ink", FontWeight? weight = null, Thickness? margin = null)
    {
        var control = new TextBlock { Text = Loc.T(text), FontSize = size, FontWeight = weight ?? FontWeights.Normal, TextWrapping = TextWrapping.Wrap, Margin = margin ?? default };
        control.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return control;
    }

    static TextBlock Glyph(string glyph, double size = 17, string brush = "AccentText")
    {
        var icon = Text(glyph, size, brush);
        icon.FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.Focusable = false;
        return icon;
    }

    static Border Surface(UIElement child, string background = "Panel", double padding = 12, double radius = 4)
    {
        var surface = new Border { Child = child, Padding = new Thickness(padding), CornerRadius = new CornerRadius(radius), BorderThickness = new Thickness(1) };
        surface.SetResourceReference(BackgroundProperty, background);
        surface.SetResourceReference(BorderBrushProperty, "Line");
        return surface;
    }

    static Border RowSurface(UIElement child)
    {
        var row = Surface(child, padding: 10, radius: 4);
        row.Margin = new Thickness(0, 0, 0, 8);
        return row;
    }

    static Border Divider(double verticalGap = 8)
    {
        var line = new Border { Height = 1, Margin = new Thickness(0, verticalGap, 0, verticalGap) };
        line.SetResourceReference(BackgroundProperty, "Line");
        return line;
    }

    static StackPanel Stack(IEnumerable<UIElement> elements)
    {
        var panel = new StackPanel();
        foreach (var element in elements) panel.Children.Add(element);
        return panel;
    }


    static DetailRow Aligned(UIElement label, UIElement editor, double minimum = 144, bool alignStackedStart = false) => new()
    {
        MinimumLabelWidth = minimum, AlignStackedStart = alignStackedStart, Children = { label, editor }
    };

    static void Help(FrameworkElement element, string detail)
    {
        if (detail.Length == 0) return;
        detail = Loc.T(detail);
        element.ToolTip = new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap, MaxWidth = 315 };
        AutomationProperties.SetHelpText(element, detail);
    }

    static Border RowGroup(IEnumerable<UIElement> rows, double minHeight = 50)
    {
        var body = new StackPanel();
        foreach (var row in rows)
        {
            if (body.Children.Count > 0) body.Children.Add(Divider(0));
            var container = new Border { Child = row, MinHeight = minHeight };
            container.SetResourceReference(Border.PaddingProperty, "RowInset");
            body.Children.Add(container);
        }
        var group = Surface(body, padding: 0);
        group.SetResourceReference(Border.BorderThicknessProperty, "RowGroupOutline");
        group.SetResourceReference(Border.BackgroundProperty, "RowGroupFill");
        group.SetResourceReference(MarginProperty, "RowGap");
        return group;
    }

    void Add(FrameworkElement element)
    {
        element.Margin = new Thickness(0, 0, 0, 14);
        PageBody.Children.Add(element);
    }

    StackPanel Group(string title, string? description = null)
    {
        var group = CreateGroup(title, description);
        Add(group);
        return group;
    }

    StackPanel CreateGroup(string title, string? description = null)
    {
        var group = new StackPanel();
        var head = SectionHeading(title);
        if (description != null) head.Margin = new Thickness(0, 10, 0, 3);
        group.Children.Add(head);
        if (description != null) group.Children.Add(Text(description, 12, "Muted", margin: new Thickness(0, 0, 0, 8)));
        return group;
    }

    static Border Empty(string text) => RowSurface(Text(text, 13, "Muted"));

    static FrameworkElement? Dot(Health health)
    {
        if (health is not (Health.Warning or Health.Critical)) return null;
        var dot = new System.Windows.Shapes.Ellipse { Width = 9, Height = 9, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, health == Health.Critical ? "BadInk" : "WarnInk");
        dot.ToolTip = Loc.T(health == Health.Critical ? "Critical" : "Needs attention");
        return dot;
    }

    static DockPanel TitleWithDot(string title, Health health, string status, string brush)
    {
        var line = new DockPanel { LastChildFill = true };
        if (Dot(health) is { } dot) { DockPanel.SetDock(dot, Dock.Left); line.Children.Add(dot); }
        line.Children.Add(StatusTitle(title, status, brush));
        return line;
    }

    static DockPanel StatusTitle(string title, string status, string brush, string? glyph = null)
    {
        var line = new DockPanel { LastChildFill = true };
        if (glyph != null)
        {
            var icon = Glyph(glyph, 18, "Ink");
            icon.Margin = new Thickness(0, 0, 12, 0);
            DockPanel.SetDock(icon, Dock.Left);
            line.Children.Add(icon);
        }
        if (status.Length > 0)
        {
            var badge = Text(status, 12, brush, FontWeights.SemiBold, new Thickness(11, 0, 0, 0));
            badge.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(badge, Dock.Right);
            line.Children.Add(badge);
        }
        line.Children.Add(Text(title, 14, weight: FontWeights.SemiBold));
        return line;
    }

    static DockPanel WithIcon(string glyph, UIElement body)
    {
        FrameworkElement icon = glyph switch { PlugIcon => Drawn(PlugShape), FullScanIcon => Drawn(FullScanShape), _ => Glyph(glyph, 18, "AccentText") };
        icon.Margin = new Thickness(0, 0, 12, 0);
        return new DockPanel { Children = { icon, body } };
    }

    // The icon font has no power plug or striped shield, so these are drawn in the same thin outline style.
    const string PlugIcon = "plug", FullScanIcon = "full-scan";
    const string PlugShape = "M6,1.5 V5.5 M12,1.5 V5.5 M3.5,5.5 H14.5 V9 A5.5,5.5 0 0 1 3.5,9 Z M9,14.5 V17.5";
    const string FullScanShape = "M9,1.5 L15.5,4 V9 C15.5,13 12.8,15.9 9,17.5 C5.2,15.9 2.5,13 2.5,9 V4 Z M5.5,6.5 H12.5 M5.5,9.5 H12.5 M6.5,12.5 H11.5";
    static System.Windows.Shapes.Path Drawn(string shape)
    {
        var path = new System.Windows.Shapes.Path
        {
            Data = System.Windows.Media.Geometry.Parse(shape),
            StrokeThickness = 1.2, StrokeStartLineCap = System.Windows.Media.PenLineCap.Round, StrokeEndLineCap = System.Windows.Media.PenLineCap.Round,
            StrokeLineJoin = System.Windows.Media.PenLineJoin.Round, Width = 18, Height = 19, VerticalAlignment = VerticalAlignment.Center, Focusable = false
        };
        path.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "AccentText");
        return path;
    }

    static Border Notice(string title, string detail, string ink, string background, string glyph)
    {
        var body = new StackPanel();
        body.Children.Add(StatusTitle(title, "", ink, glyph));
        body.Children.Add(Text(detail, 13, ink, margin: new Thickness(0, 5, 0, 0)));
        return Surface(body, background, 10, 6);
    }

    // Every action button on every page shares one width, so their edges line up.
    const double ActionWidth = 92;
    Button Button(string label, Action click, string? id = null, bool primary = false)
    {
        label = Loc.T(label);
        var control = new Button { Content = label, Style = (Style)FindResource(primary ? "PrimaryButton" : "ActionButton"),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, MinWidth = ActionWidth };
        AutomationProperties.SetName(control, label);
        if (id != null) AutomationProperties.SetAutomationId(control, id);
        control.Click += (_, _) => click();
        return control;
    }

    static int Rank(Health health) => health switch
    {
        Health.Critical => 0, Health.Warning => 1, Health.Unknown => 2, Health.Unsupported => 3, Health.Healthy => 4, _ => 5
    };

    static (string Ink, string Background, string Icon) HealthStyle(Health health) => health switch
    {
        Health.Healthy => ("GoodInk", "GoodSurface", "\uE73E"), Health.Critical => ("BadInk", "BadSurface", "\uEA39"),
        Health.Warning => ("WarnInk", "WarnSurface", "\uE7BA"), _ => ("Muted", "Tint", "\uE946")
    };

    static string ResultInk(string status) => status switch
    {
        // A step that waited (on battery, the PC in use, Windows updating) is not a problem, so it is not shown in warning colors.
        "Failed" or "Interrupted" => "BadInk", "PendingRestart" or "Inconclusive" => "WarnInk", _ => "Muted"
    };

    static StackPanel FindingContent(Evidence evidence, bool showLabel = true, bool detail = false)
    {
        var contents = new StackPanel();
        var old = evidence.Expired(DateTimeOffset.UtcNow);
        // A problem is a yellow or red dot, not a word. Only unusual states (unknown, stale) say so in text.
        string status = old ? "Stale" : evidence.Health is Health.Unknown or Health.Unsupported ? Presentation.HealthLabel(evidence.Health) : "";
        if (showLabel) contents.Children.Add(TitleWithDot(Presentation.EvidenceLabel(evidence.Module), evidence.Health, status, HealthStyle(evidence.Health).Ink));
        else if (status.Length > 0) contents.Children.Add(Text(status, 12, HealthStyle(evidence.Health).Ink, FontWeights.SemiBold, new Thickness(0, 6, 0, 0)));
        var observation = Text(evidence.Detail, 13, "Muted", margin: new Thickness(0, 2, 0, 0));
        contents.Children.Add(observation);
        if (detail)
        {
            if (evidence.Recommendation is { Length: > 0 } recommendation) contents.Children.Add(Text(recommendation, 13, "Muted", margin: new Thickness(0, 5, 0, 0)));
            contents.Children.Add(Text(Presentation.Time(evidence.Observed), 12, "Muted", margin: new Thickness(0, 7, 0, 0)));
        }
        return contents;
    }

    // A quiet "Details" link that reveals text in place, without a frame around it.
    UIElement Disclosure(string heading, Func<UIElement> content)
    {
        var host = new StackPanel();
        var arrow = new TextBlock { Text = "\uE70D", FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 10, Margin = new Thickness(6, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        arrow.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var label = Text(heading, 12, "Muted");
        var toggle = new System.Windows.Controls.Primitives.ToggleButton
        {
            Style = (Style)FindResource("PlainToggle"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { label, arrow } }
        };
        AutomationProperties.SetName(toggle, heading);
        AutomationProperties.SetAutomationId(toggle, "Disclosure-" + heading.Replace(' ', '-'));
        UIElement? body = null;
        toggle.Checked += (_, _) => { body ??= content(); if (!host.Children.Contains(body)) host.Children.Add(body); body.Visibility = Visibility.Visible; arrow.Text = "\uE70E"; };
        toggle.Unchecked += (_, _) => { if (body != null) body.Visibility = Visibility.Collapsed; arrow.Text = "\uE70D"; };
        host.Children.Add(toggle);
        return host;
    }


    static string Took(TimeSpan span) => span.TotalMinutes >= 1 ? Loc.T("{0} min", (int)span.TotalMinutes) : Loc.T("{0} s", Math.Max(1, (int)span.TotalSeconds));

    static string JobIcon(Job job) => job switch
    {
        Job.Sfc => "\uE8A5", Job.ScanHealth => "\uE721", Job.RestoreHealth => "\uE90F", Job.CheckDisk => "\uEDA2",
        Job.Retrim => "\uE950", Job.DefenderScan or Job.DefenderFullScan => "\uEA18", Job.Defrag => "\uE8B7", Job.Cleanup => "\uE74D", Job.ComponentCleanup => "\uE7B8", Job.RestorePoint => "\uE777", Job.Restart => "\uE72C", _ => "\uE81C"
    };

    // One thin line like a routine: icon, what ran and when, the result on the right, and Run to repeat it.
    UIElement ResultRow(Result result, int times = 1)
    {
        string status = result.Action.Job == Job.Sfc && result.Status == Outcome.Completed && !result.Success ? "Inconclusive" : result.Status.ToString();
        string ink = ResultInk(status);
        if (ink == "Muted" && result.Success) ink = "GoodInk";
        // A scan that finished but found a problem is not a plain success.
        bool found = status == "Completed" && result.Health is Health.Warning or Health.Critical;
        if (found) ink = result.Health == Health.Critical ? "BadInk" : "WarnInk";
        var row = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(Text(Loc.T(Presentation.JobLabel(result.Action.Job)) + (times > 1 ? " · " + Loc.T("{0} times", times) : "")));
        string summary = (result.Detail ?? "").Split('\n')[0].Trim();
        // Older history carries the technical wording.
        if (summary == "Windows ReTrim operation. Device receipt unverified.") summary = "Windows told the SSD which space is free.";
        summary = Readable.Detail(Presentation.PlainCleanup(summary));
        if (summary.Length > 0) row.Children.Add(Text(summary, 12, "Muted", margin: new Thickness(0, 2, 0, 0)));
        // Finish time, like Overview and Maintenance, then how long it took.
        row.Children.Add(Text(Presentation.Time(result.Ended is { } end && end >= result.Started ? end : result.Started) + (result.Ended is { } at && at >= result.Started ? " · " + Loc.T("took {0}", Took(at - result.Started)) : "") + (result.Action.Manual ? " · " + Loc.T("run by you") : ""),
            12, "Muted", margin: new Thickness(0, 3, 0, 0)));
        // Only what the summary line does not already say: further detail lines, a native exit code, a warning-level health result.
        var more = new List<UIElement>();
        foreach (var line in (result.Detail ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Skip(1)) more.Add(Text(line, 12, "Muted"));
        if (result.NativeCode is { } code) more.Add(Text(Loc.T("Windows exit code {0}", Presentation.ExitCode(code)), 12, "Muted"));
        if (result.Health is Health.Warning or Health.Critical && result.Action.Job is Job.ScanHealth or Job.RestoreHealth or Job.Sfc or Job.CheckDisk)
            more.Add(Text(Loc.T("Result: {0}", Loc.T(Presentation.HealthLabel(result.Health))), 12, HealthStyle(result.Health).Ink));
        if (more.Count != 0) row.Children.Add(Disclosure("Details", () => Stack(more)));
        var icon = Glyph(JobIcon(result.Action.Job), 18, "AccentText");
        icon.Margin = new Thickness(0, 0, 12, 0);
        var left = new DockPanel { Children = { icon, row } };
        var outcome = Text(found ? "Problem found" : Presentation.OutcomeLabel(status), 13, ink);
        outcome.HorizontalAlignment = HorizontalAlignment.Right;
        outcome.VerticalAlignment = VerticalAlignment.Center;
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(new Border { Width = 110, Margin = new Thickness(0, 0, 12, 0), Child = outcome });
        return Aligned(left, right);
    }

    // Run buttons say "Running…" and stay off while anything runs, so a second run cannot be started by accident.
    readonly List<(Button Button, string Label, Job? Job)> runButtons = [];
    Job? runningJob;
    bool runningAll;
    int quietTicks;
    DateTimeOffset backgroundSeen;
    WinSteady.Windows.Running.Activity? background;

    void Track(Button button, string label, Job? job)
    {
        runButtons.Add((button, label, job));
        RefreshRunButtons();
    }

    void RefreshRunButtons()
    {
        bool any = background != null || runningCommand || runningAll;
        foreach (var (button, label, job) in runButtons)
        {
            bool mine = job == null ? runningAll : runningJob == job || !runningAll && background?.Job == job;
            button.Content = Loc.T(mine ? "Running…" : label);
            button.IsEnabled = !any && !ReferenceEquals(button.Tag, AdministratorOnly);
        }
    }

    // A result card that is not a failure leaves by itself after five seconds, sliding down and fading.
    object? shownOperation;
    DateTimeOffset feedbackUntil;
    System.Windows.Threading.DispatcherTimer? feedbackTimer;

    static void Slide(FrameworkElement card, double from, double to, double from_opacity, double to_opacity, int ms, bool easeIn, Action? done = null)
    {
        if (!SystemParameters.ClientAreaAnimation) { card.Opacity = to_opacity; done?.Invoke(); return; }
        var move = new System.Windows.Media.TranslateTransform(0, from);
        card.RenderTransform = move;
        var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = easeIn ? System.Windows.Media.Animation.EasingMode.EaseIn : System.Windows.Media.Animation.EasingMode.EaseOut };
        move.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease });
        var fade = new System.Windows.Media.Animation.DoubleAnimation(from_opacity, to_opacity, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease };
        if (done != null) fade.Completed += (_, _) => done();
        card.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    void RenderFeedback()
    {
        feedbackTimer?.Stop();
        OperationFeedback.Children.Clear();
        if (operation is not { } result || Presentation.Destination(result.Page) != Presentation.Destination(Page)) return;
        bool lasting = result.Code is 7 or 10;
        bool fresh = !ReferenceEquals(shownOperation, result);
        if (fresh) { shownOperation = result; feedbackUntil = DateTimeOffset.UtcNow.AddSeconds(5); }
        else if (!lasting && DateTimeOffset.UtcNow >= feedbackUntil) { operation = null; return; }
        string tone = result.Code is 7 or 10 ? "BadInk" : result.Code == 0 ? "GoodInk" : "WarnInk";
        string glyph = result.Code == 0 ? "\uE73E" : result.Code is 7 or 10 ? "\uEA39" : "\uE7BA";
        var panel = new StackPanel();
        // One row of the result says what ran and how it ended; the dismiss button sits on the same line.
        var close = Button("Dismiss", () => { operation = null; RenderFeedback(); });
        AutomationProperties.SetName(close, "Dismiss result");
        var single = result.Rows.Length == 1 ? result.Rows[0] : null;
        panel.Children.Add(Aligned(StatusTitle(result.Title, "", tone, glyph), close));
        // One plain sentence says what happened. Several rows each get a title, a state and a detail.
        if (single != null)
        {
            string line = !string.IsNullOrWhiteSpace(single.Detail) ? Readable.Detail(single.Detail) : result.Code == 0 ? "" : StatusText(result.Code);
            if (line.Length != 0) panel.Children.Add(Text(line, 13, result.Code == 0 ? "Muted" : tone, margin: new Thickness(26, 2, 0, 2)));
            if (!string.IsNullOrWhiteSpace(single.Technical))
                panel.Children.Add(Disclosure("Details", () => Text(single.Technical, 12, "Muted")));
        }
        else
        {
            if (result.Code != 0) panel.Children.Add(Text(StatusText(result.Code), 13, tone, margin: new Thickness(26, 2, 0, 4)));
            foreach (var row in result.Rows)
            {
                panel.Children.Add(StatusTitle(row.Title, Presentation.OutcomeLabel(row.Status), ResultInk(row.Status)));
                if (!string.IsNullOrWhiteSpace(row.Detail)) panel.Children.Add(Text(Readable.Detail(row.Detail), 13, "Muted", margin: new Thickness(0, 2, 0, 4)));
                if (!string.IsNullOrWhiteSpace(row.Technical)) panel.Children.Add(Disclosure("Details", () => Text(row.Technical, 12, "Muted")));
            }
        }
        var surface = Surface(panel, result.Code is 7 or 10 ? "BadSurface" : result.Code == 0 ? "Tint" : "WarnSurface");
        surface.Focusable = true;
        AutomationProperties.SetName(surface, $"{result.Title}. {StatusText(result.Code)}");
        surface.Margin = new Thickness(0, 0, 0, 11);
        OperationFeedback.Children.Add(surface);
        if (fresh) Slide(surface, 24, 0, 0, 1, 200, easeIn: false);
        if (lasting) return;
        feedbackTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Math.Max(50, (feedbackUntil - DateTimeOffset.UtcNow).TotalMilliseconds)) };
        feedbackTimer.Tick += (_, _) =>
        {
            feedbackTimer?.Stop();
            Slide(surface, 0, 36, 1, 0, 250, easeIn: true, done: () =>
            {
                if (!ReferenceEquals(operation, result)) return;
                operation = null;
                OperationFeedback.Children.Clear();
            });
        };
        feedbackTimer.Start();
    }

    void PolicyAccess()
    {
        if (DesignMode) return;
        if (!backend.Installed)
        {
            Add(Notice("Portable mode", "Install WinSteady to change machine policy.", "Muted", "Panel", "\uEA18"));
            return;
        }
        // Nothing is hidden in user mode: what needs an administrator is shown dimmed, and the rail offers the switch.
        if (!backend.Administrator && currentSettings == null)
            Add(Notice("Saved settings unavailable", "Administrator access is required to view saved policy.", "Muted", "Panel", "\uEA18"));
    }

    // User mode only shows: every change and every Run needs the administrator window.
    bool NeedsAdministrator(DashboardAction action) => action.Administrator && !backend.Administrator;

    // An action only an administrator may start stays visible but cannot be pressed in user mode.
    void Dim(Control control, DashboardAction action)
    {
        if (!NeedsAdministrator(action)) return;
        control.IsEnabled = false;
        control.Tag = AdministratorOnly;
        ToolTipService.SetShowOnDisabled(control, true);
        control.ToolTip = Loc.T("Only administrators can change this. Switch to administrator at the bottom of the menu.");
    }
    // A control that another switch turns on stays off in user mode.
    bool UserMode => backend.Installed && !backend.Administrator;
    static readonly object AdministratorOnly = new();

    // Lets a switch finish sliding before the work behind it starts.
    Task SwitchSettled() => IsVisible ? Task.Delay(170) : Task.CompletedTask;

    void ActionRows(Panel parent, Func<DashboardAction, bool> include, string? owner = null)
    {
        string page = owner ?? Page;
        var actions = PageActions(page);
        var rows = new List<UIElement>();
        for (int index = 0; index < actions.Length; index++)
        {
            var action = actions[index];
            if (action.Preference != null || !include(action)) continue;
            int position = index;
            string caption = Presentation.ActionVerb(action);
            var button = Button(caption, async () => { focusedAction = page == Page ? position : -1; await RunAction(page, action); }, id: $"Action-{string.Join('-', action.Arguments)}-{(action.Preview ? "read" : "write")}");
            button.HorizontalAlignment = HorizontalAlignment.Right;
            button.Margin = new Thickness(0);
            AutomationProperties.SetName(button, Loc.T(action.Label) + (NeedsAdministrator(action) ? " " + Loc.T("Administrator access required.") : ""));
            Dim(button, action);
            if (page == Page)
            {
                button.GotKeyboardFocus += (_, _) => focusedAction = position;
                actionButtons[position] = button;
            }
            var copy = new StackPanel();
            var label = Text(Presentation.ActionLabel(action));
            copy.Children.Add(label);
            string detail = Presentation.ActionDescription(action.Arguments);
            Help(label, detail);
            Help(button, detail);
            if (Presentation.ActionHint(action) is { } hint) copy.Children.Add(Text(hint, 12, "Muted", margin: new Thickness(0, 2, 0, 0)));
            var module = action.Arguments switch
            {
                ["trim", _] when action.Preview => "TRIM",
                ["hibernate", "full"] when action.Preview => "Hibernation",
                ["restart"] => "Restart",
                ["repair", "RestorePoint"] => "Restore points",
                _ => null
            };
            if (module != null && Checks(page).Where(e => e.Module == module).OrderBy(e => Rank(e.Health)).ThenByDescending(e => e.Observed).FirstOrDefault() is { } reading)
                copy.Children.Add(FindingContent(reading, showLabel: false));
            else if (action.Arguments is ["repair", "RestorePoint"])
                copy.Children.Add(Text("No earlier restore point found.", 12, "Muted"));
            var icon = action.Arguments[0] switch
            {
                "rollback" => "\uE7A7", "cleanup" => "\uE74D", "hibernate" => "\uE708", "restart" => "\uE777",
                "schedule" or "boot-check" => "\uE787", "trim" => "\uEDA2", "faststartup" => "\uE7E8", "run" => "\uE768",
                "repair" when action.Arguments[1] == "RestorePoint" => "\uE777",
                "repair" when action.Arguments[1] == "RestoreHealth" => "\uE90F", _ => "\uE721"
            };
            rows.Add(Aligned(WithIcon(icon, copy), button, minimum: 120));
        }
        if (rows.Count != 0) parent.Children.Add(RowGroup(rows));
    }

    void SettingsRows(Panel parent, string owner, params string[] keys)
    {
        var settings = PageActions(owner).Where(action => action.Preference != null).ToDictionary(action => action.Preference!);
        var rows = keys.Where(settings.ContainsKey).Select(key => SettingRow(settings[key], owner)).ToArray();
        if (rows.Length != 0) parent.Children.Add(RowGroup(rows));
    }

    UIElement SettingRow(DashboardAction action, string page, Routine? routine = null, bool bare = false)
    {
        string key = action.Preference!;
        string saved = currentSettings == null ? "" : DashboardModel.PreferenceValue(currentSettings, key);
        // A pause with 3 days left shows as the next choice up, 1 week.
        if (key == "PauseDays" && int.TryParse(saved, out int left)) saved = left == 0 ? "0" : left <= 1 ? "1" : left <= 7 ? "7" : "30";
        var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        UIElement caption = key switch
        {
            "RestorePoints" => WithIcon("\uEA18", label),
            "HistoryDays" => WithIcon("\uE823", label),
            "TempDays" => WithIcon("\uE74D", label),
            "MaxCpuPercent" => WithIcon("\uE950", label),
            "RetryLimit" => WithIcon("\uE72C", label),
            "AllowWindowsUpdateSource" => WithIcon("\uE895", label),
            "WarningGiB" or "WarningPercent" => WithIcon("\uE7BA", label),
            "CriticalGiB" or "CriticalPercent" => WithIcon("\uEA39", label),
            "LogDays" => WithIcon("\uE8A5", label),
            "NotifySuccess" => WithIcon("\uEA8F", label),
            "WeeklyDays" => WithIcon("\uE777", label),
            "IdleMinutes" => WithIcon("\uE916", label),
            "CountdownMinutes" => WithIcon("\uE823", label),
            _ => label
        };
        if (routine != null) caption = WithIcon(routine.Icon, label);
        // Routines use the same names as the Run rows in Health and Storage; the Windows tool name stays as a hint.
        string name = routine != null && routine.Job != Job.Cleanup
            ? Presentation.ActionLabel(new DashboardAction(action.Label, ["repair", routine.Job.ToString()])) : key == "RestorePoints" ? "Create restore points" : action.Label;
        var title = Text(name);
        bool restore = key == "RestoreHealthPolicy";
        string help = restore ? Presentation.RestoreHint(saved) : Presentation.SettingDescription(key);
        // The command behind a routine (SFC /scannow, DISM ...) is for whoever looks for it, so it sits in the tooltip.
        Help(title, routine != null && action.Label.Contains('/') ? $"{action.Label} · {Loc.T(help)}" : help);
        label.Children.Add(title);
        var hint = Text(help, 12, "Muted", margin: new Thickness(0, 2, 0, 0));
        if (help.Length > 0) label.Children.Add(hint);
        if (routine != null) AddRoutineHistory(label, routine);
        var run = routine == null ? null : ManualButton(routine);
        // In user mode, a setting only an administrator may change keeps its control, dimmed and showing the saved value.
        bool dimmed = currentSettings != null && !backend.Administrator && NeedsAdministrator(action);
        if (currentSettings == null || backend.Administrator && !protectedSettingsLoaded && !DesignMode)
        {
            var readout = Text(currentSettings == null ? "Unavailable" : Presentation.FormatSaved(key, saved), 13, "Muted");
            Help(readout, currentSettings == null ? "Saved value is unavailable." : Loc.T("Last published value. {0}", help));
            return bare ? readout : Aligned(caption, run == null ? readout : RoutineControls(readout, run));
        }

        string input = drafts.GetValueOrDefault(key, saved);
        string savedLabel = Loc.T("Saved: {0}", Loc.T(Presentation.FormatSaved(key, saved)));
        // A routine keeps its switch, frequency and Run on one line.
        Panel editor = routine != null ? new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center }
            : new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        bool syncing = false;
        Action<string> display;
        void AddEditor(Control control, string? suffix = null)
        {
            AutomationProperties.SetName(control, suffix == null ? Loc.T(action.Label) : $"{Loc.T(action.Label)}, {Loc.T(suffix)}");
            AutomationProperties.SetAutomationId(control, suffix == null ? key : key + "-" + suffix);
            Help(control, $"{savedLabel}. {Loc.T(help)}");
            control.VerticalAlignment = VerticalAlignment.Center;
            editor.Children.Add(control);
        }

        if (key is "AllowWindowsUpdateSource" or "NotifySuccess" or "RestorePoints" or "OnlyOnAc" or "BlockWindow" or "Automatic")
        {
            var toggle = new CheckBox { Style = (Style)FindResource("SettingsSwitch"), IsChecked = saved == "true" };
            async void RequestChange(object sender, RoutedEventArgs args)
            {
                var requested = toggle.IsChecked == true ? "true" : "false";
                if (syncing || requested == saved) return;
                await SwitchSettled();
                await CommitEdit(page, action, requested);
            }
            toggle.Checked += RequestChange;
            toggle.Unchecked += RequestChange;
            AddEditor(toggle);
            display = value => toggle.IsChecked = value == "true";
        }
        else if (key is "Maintenance" or "WindowStart" or "WindowEnd" or "BlockedStart" or "BlockedEnd")
        {
            bool parsed = TimeOnly.TryParseExact(input, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out TimeOnly time);
            var hour = new ComboBox { ItemsSource = Times(24), Width = 70, Padding = new Thickness(8, 3, 5, 3), SelectedIndex = parsed ? time.Hour : -1, MinHeight = 32 };
            var minute = new ComboBox { ItemsSource = Times(60), Width = 70, Padding = new Thickness(8, 3, 5, 3), SelectedIndex = parsed ? time.Minute : -1, MinHeight = 32 };
            display = value =>
            {
                bool valid = TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var updated);
                hour.SelectedIndex = valid ? updated.Hour : -1;
                minute.SelectedIndex = valid ? updated.Minute : -1;
            };
            async void Selected(object sender, SelectionChangedEventArgs args)
            {
                if (syncing || hour.SelectedItem is not string h || minute.SelectedItem is not string m) return;
                string requested = $"{h}:{m}";
                if (requested == saved) return;
                await CommitEdit(page, action, requested);
            }
            hour.SelectionChanged += Selected;
            minute.SelectionChanged += Selected;
            AddEditor(hour, "hour");
            editor.Children.Add(Text(":", margin: new Thickness(3, 5, 3, 0)));
            AddEditor(minute, "minute");
        }
        else if (restore || key is "PauseDays" or "WeeklyDays" or "ScanHealthDays" or "SfcDays" or "CheckDiskDays" or "RetrimDays" or "DefragDays" or "CleanupDays" or "ComponentCleanupDays" or "DefenderScanDays" or "DefenderFullScanDays" or "RestartDays" or "MaxCpuPercent")
        {
            // The CPU limit is a share of the whole CPU, in steps of 5, or Off. A value saved by hand stays in the list.
            int[] numbers = key == "PauseDays" ? [0, 1, 7, 30] : key == "MaxCpuPercent"
                ? [.. Enumerable.Range(0, 21).Select(n => n * 5).Union(int.TryParse(saved, out int cpu) ? [cpu] : []).Order()] : key == "RestartDays" ? [0, 3, 5, 7, 10, 14, 21, 30, 45, 60, 90] : Presentation.Intervals(key != "WeeklyDays");
            IEnumerable<string> values = numbers.Select(number => number.ToString(CultureInfo.InvariantCulture));
            if (restore)
                values = new[] { RestoreSchedule.Smart, RestoreSchedule.Weekly, RestoreSchedule.Monthly, RestoreSchedule.ManualOnly }.Concat(Enumerable.Range(1, 90)
                    .Select(n => n.ToString(CultureInfo.InvariantCulture)));
            var choices = values.Select(value => new Choice(Loc.T(Presentation.FormatSaved(key, value)), value)).ToArray();
            // Based on the theme style, or the open list falls back to the old Windows look.
            var accessibleItems = new Style(typeof(ComboBoxItem), TryFindResource(typeof(ComboBoxItem)) as Style);
            accessibleItems.Setters.Add(new Setter(AutomationProperties.NameProperty, new System.Windows.Data.Binding(nameof(Choice.Label))));
            var interval = new ComboBox { ItemsSource = choices, DisplayMemberPath = nameof(Choice.Label), SelectedValuePath = nameof(Choice.Value), SelectedValue = input,
                ItemContainerStyle = accessibleItems, Width = key == "MaxCpuPercent" ? 106 : 150, Padding = new Thickness(8, 3, 5, 3), MinHeight = 32, MaxDropDownHeight = 280 };
            interval.SelectionChanged += async (_, _) =>
            {
                if (syncing || interval.SelectedValue is not string selected || selected == saved) return;
                await CommitEdit(page, action, selected);
            };
            AddEditor(interval);
            display = value => interval.SelectedValue = value;
            if (routine != null || key is "RestartDays")
            {
                // A routine reads as one line: switch, how often, Run.
                string off = restore ? RestoreSchedule.ManualOnly : "0";
                string on = key switch { "SfcDays" or "ScanHealthDays" or "RetrimDays" => "3", "CheckDiskDays" => "14", "ComponentCleanupDays" or "DefenderFullScanDays" or "DefragDays" => "30", "CleanupDays" or "DefenderScanDays" => "7", "RestartDays" => "7", _ => RestoreSchedule.Smart };
                var power = new CheckBox { Style = (Style)FindResource("SettingsSwitch"), IsChecked = saved != off, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(power, Loc.T("{0} on or off", Loc.T(name)));
                AutomationProperties.SetAutomationId(power, key + "-On");
                interval.IsEnabled = saved != off;
                async void PowerChanged(object sender, RoutedEventArgs args)
                {
                    if (syncing) return;
                    await CommitEdit(page, action, power.IsChecked == true ? on : off);
                }
                power.Checked += PowerChanged;
                power.Unchecked += PowerChanged;
                editor.Children.Insert(0, power);
                display = value =>
                {
                    interval.SelectedValue = value;
                    power.IsChecked = value != off;
                    interval.IsEnabled = value != off;
                };
            }
        }
        else
        {
            var readback = Text(savedLabel, 12, "AccentText", margin: new Thickness(0, 2, 0, 0));
            label.Children.Add(readback);
            var save = Button("Save", async () => await CommitEdit(page, action, drafts.GetValueOrDefault(key, input)), id: "Save-" + key, primary: true);
            save.Margin = new Thickness(6, 0, 0, 0);
            AutomationProperties.SetName(save, Loc.T("Save {0}", Loc.T(action.Label)));
            void UpdateDraftDisplay(string value)
            {
                bool edited = value.Trim() != saved;
                readback.Visibility = edited ? Visibility.Visible : Visibility.Collapsed;
                save.Visibility = edited ? Visibility.Visible : Visibility.Collapsed;
                save.IsEnabled = edited && value.Trim().Length != 0;
            }
            UpdateDraftDisplay(input);
            void Change(string value)
            {
                if (value == saved) drafts.Remove(key); else drafts[key] = value;
                UpdateDraftDisplay(value);
            }
            var field = new TextBox { Text = input, Width = 76, MaxLength = 5, MinHeight = 32 };
            field.TextChanged += (_, _) => { if (!syncing) Change(field.Text); };
            display = value =>
            {
                readback.Text = savedLabel;
                var text = drafts.GetValueOrDefault(key, value);
                if (field.Text != text) field.Text = text;
                UpdateDraftDisplay(text);
            };
            AddEditor(field);
            // The unit always takes the same space, so the boxes of a card line up.
            var suffix = Text(Presentation.UnitLabel(key) ?? "", 12, "Muted", margin: new Thickness(6, 0, 0, 0));
            suffix.Width = 30;
            suffix.VerticalAlignment = VerticalAlignment.Center;
            editor.Children.Add(suffix);
            editor.Children.Add(save);
        }
        refreshEditors[key] = force =>
        {
            if (currentSettings == null) return;
            string actual = DashboardModel.PreferenceValue(currentSettings, key);
            if (!force && actual == saved) return;
            saved = actual;
            savedLabel = Loc.T("Saved: {0}", Loc.T(Presentation.FormatSaved(key, saved)));
            if (restore)
            {
                hint.Text = help = Presentation.RestoreHint(saved);
                Help(title, help);
            }
            syncing = true;
            try
            {
                display(actual);
                foreach (var control in editor.Children.OfType<Control>())
                    if (control is not System.Windows.Controls.Button) Help(control, $"{savedLabel}. {Loc.T(help)}");
            }
            finally { syncing = false; }
        };
        if (dimmed)
        {
            editor.IsEnabled = false;
            ToolTipService.SetShowOnDisabled(editor, true);
            editor.ToolTip = Loc.T("Only administrators can change this. Switch to administrator at the bottom of the menu.");
        }
        return bare ? editor : Aligned(caption, run == null ? editor : RoutineControls(editor, run));
    }

    static string[] Times(int count) => Enumerable.Range(0, count).Select(i => i.ToString("00", CultureInfo.InvariantCulture)).ToArray();

}
