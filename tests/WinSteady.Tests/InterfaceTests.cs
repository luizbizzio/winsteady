using WinSteady.Core;
using WinSteady.Windows;
namespace WinSteady.Tests;

public class InterfaceTests
{
    [Fact]
    public void InertReport()
    {
        var i = new Inventory();
        i.Add("Disk", "private-id", Health.Unknown, "<script>alert(1)</script>", "private-model");
        var summary = Engine.Summarize(i, new(), new()).Redacted();
        Assert.DoesNotContain("private", Wire.Json(summary));
        string html = summary.Html(DateTimeOffset.UtcNow);
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("default-src 'none'", html);
    }
    [Fact]
    public void Settings()
    {
        Assert.Throws<ArgumentException>(() => SettingsEditor.Change(new(), "Commands", "exec"));
        Assert.Throws<ArgumentException>(() => SettingsEditor.Change(new(), "TempDays", "6"));
        Assert.Throws<ArgumentException>(() => SettingsEditor.Change(new(), "HibernateMinutes", "0"));
        Assert.Throws<ArgumentException>(() => SettingsEditor.Change(new(), "RestartDays", "1"));
        Assert.Throws<InvalidDataException>(() => (new Settings { HibernateMinutes = 0 }).Validate());
        Assert.Equal(12, SettingsEditor.Change(new(), "LogDays", "12").LogDays);
    }
    [Fact]
    public void Status()
    {
        Inventory i = new();
        i.Add("Disk", "local", Health.Healthy, "fixture", "report");
        var s = Engine.Summarize(i, new(), new());
        Assert.DoesNotContain("Healthy", s.Overall(i.Captured.AddDays(2)));
        i.Add("SMART", "local", Health.Unknown, "fixture", "unavailable");
        Assert.DoesNotContain("Healthy", s.Overall(i.Captured));
        i.Add("Disk", "local", Health.Critical, "fixture", "critical");
        Assert.Contains("back up", s.Overall(i.Captured));
    }
    [Fact]
    public void Portable()
    {
        Assert.False(Install.Installed);
        Assert.Throws<UnauthorizedAccessException>(() => Install.OpenStore());
    }
}
