using WinSteady.Core;
using WinSteady.Windows;
namespace WinSteady.Tests;

public class MonitoringTests
{
    [Theory]
    [InlineData("x.tmp", 0, 1, true)]
    [InlineData("x.tmp", 1024, 1, false)]
    [InlineData("x.tmp", 16, 1, false)]
    [InlineData("x.tmp", 0, 2, false)]
    [InlineData(@"..\x.tmp", 0, 1, false)]
    [InlineData("report.dmp", 0, 1, false)]
    [InlineData("x.tmp:stream", 0, 1, false)]
    public void Files(string file, int mask, int links, bool expected)
    {
        var now = DateTime.UtcNow;
        Assert.Equal(expected, Cleanup.Eligible(Category.UserTemp, file, (FileAttributes)mask, (uint)links, now.AddDays(-8), now, new()));
        Assert.False(Cleanup.Eligible(Category.WindowsTemp, file, 0, 1, now, now, new()));
    }
    [Fact]
    public void Providers()
    {
        Assert.Null(Monitoring.Kind("Application", "Microsoft-Windows-WER-SystemErrorReporting", 1001));
        Assert.Null(Monitoring.Kind("System", "other", 41));
        Assert.Equal("BugCheck", Monitoring.Kind("System", "Microsoft-Windows-WER-SystemErrorReporting", 1001));
    }
    [Fact]
    public void Timeline()
    {
        Inventory i = new();
        i.Add("Updates", "machine", Health.NotApplicable, "WUA", "update");
        i.Add("BugCheck", "machine", Health.Warning, "System", "crash");
        Monitoring.Correlate(i);
        Assert.Contains("Cause unconfirmed", i.Checks.Last().Detail);
    }
}
