using System.Reflection;
using WinSteady.Core;
using WinSteady.Windows;
using Xunit;

namespace WinSteady.Tests;

public class ValidationProfileTests
{
    [Fact]
    public void ProfileMatchesEveryAssemblyAndAllFiveCapabilities()
    {
#if WINSTEADY_VALIDATED_AUTOMATION
        const string expected = "Release";
        const bool enabled = true;
#else
        const string expected = "Preview";
        const bool enabled = false;
#endif
        foreach (var type in new[] { typeof(ValidationProfileTests), typeof(WinSteady.App.MainWindow), typeof(Gates), typeof(Settings) })
            Assert.Equal(expected, type.Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "WinSteadyProfile").Value);
        Assert.Equal(expected, Gates.Profile);
        Gates.RequireTarget();
        Assert.Equal((enabled, enabled, enabled, enabled, enabled), MaintenanceCommands.Features);
        var response = MaintenanceCommands.Execute(["capabilities"], false, _ => throw new InvalidOperationException());
        Assert.Equal(0, response.Code);
        var data = System.Text.Json.JsonSerializer.SerializeToElement(response.Data);
        Assert.Equal(expected, data.GetProperty("Profile").GetString());
        foreach (var name in new[] { "Restart", "Deletion", "AutomaticRepairs", "BootCheck", "MachineSettings" })
            Assert.Equal(enabled, data.GetProperty(name).GetBoolean());
    }
}
