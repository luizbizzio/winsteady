using System.Windows;

namespace WinSteady.App;

public partial class MainWindow
{
    partial void InitializeDesignControls()
    {
        var design = (DesignDashboard)backend;
        currentSettings = design.Last().Preferences;
        monitoring = design.ReadMonitoring();
        DesignModeLabel.Text = "DESIGN PREVIEW MODE";
        TopBar.Visibility = Visibility.Collapsed;
        Title = "WinSteady · Design Preview Mode";
        DesignPanel.Visibility = Visibility.Visible;
        DesignScenarios.ItemsSource = Enum.GetValues<DesignScenario>();
        DesignScenarios.SelectedItem = design.Scenario;
        // For README screenshots: the window as people see it, with US dates and without the preview controls.
        if (Environment.GetEnvironmentVariable("WINSTEADY_SCREENSHOTS") == "1")
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.DefaultThreadCurrentCulture = new("en-US");
            DesignPanel.Visibility = Visibility.Collapsed;
            Title = "WinSteady";
            if (Enum.TryParse<DesignScenario>(Environment.GetEnvironmentVariable("WINSTEADY_SCENARIO"), out var chosen))
            {
                design.Scenario = chosen;
                summary = Readable.Apply(design.Last());
                currentSettings = summary.Preferences;
            }
        }
        DesignScenarios.SelectionChanged += (_, _) =>
        {
            if (DesignScenarios.SelectedItem is not DesignScenario scenario) return;
            design.Scenario = scenario;
            summary = design.Last();
            operation = null;
            unverifiedIntegrityAttempt = null;
            plan = null;
            planAt = null;
            Announce($"Design Preview Mode · {scenario} scenario");
            Render();
        };
    }
}
