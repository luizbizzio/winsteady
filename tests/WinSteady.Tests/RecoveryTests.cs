using WinSteady.Windows;
namespace WinSteady.Tests;

public class RecoveryTests
{
    [Fact]
    public void RestorePointAbi()
    {
        Assert.Equal(528, System.Runtime.InteropServices.Marshal.SizeOf<Recovery.RestoreInfo>());
        Assert.Equal(12, System.Runtime.InteropServices.Marshal.SizeOf<Recovery.Status>());
        Assert.Equal(4, System.Runtime.InteropServices.Marshal.OffsetOf<Recovery.Status>("Sequence").ToInt32());
    }
    [Theory]
    [InlineData("0", false)]
    [InlineData("1", true)]
    [InlineData("x", null)]
    public void Strict(string value, bool? expected)
    {
        string text = $"<WindowsRE><Wifi password='fixture'/><CloudRemediation state='{value}'/></WindowsRE>";
        Assert.Equal(expected, Recovery.CloudState(text));
        Assert.Null(Recovery.CloudState(text.Replace("Wifi", "<")));
        Assert.Null(Recovery.CloudState("<WindowsRE><CloudRemediation state='1'/><CloudRemediation state='0'/></WindowsRE>"));
    }
    // Counters that grow with normal use are noted, not warned about. Lost data and less spare still count.
    [Theory]
    [InlineData("ErrorLogEntries", WinSteady.Core.Health.NotApplicable)]
    [InlineData("UnsafeShutdowns", WinSteady.Core.Health.NotApplicable)]
    [InlineData("ReadErrorsTotal", WinSteady.Core.Health.NotApplicable)]
    [InlineData("Temperature", WinSteady.Core.Health.NotApplicable)]
    [InlineData("AvailableSpare", WinSteady.Core.Health.Warning)]
    [InlineData("CriticalWarning", WinSteady.Core.Health.Warning)]
    [InlineData("MediaErrors", WinSteady.Core.Health.Critical)]
    [InlineData("ReadErrorsUncorrected", WinSteady.Core.Health.Critical)]
    public void DiskCounterTrends(string key, WinSteady.Core.Health expected) => Assert.Equal(expected, WinSteady.Core.Inventory.TrendHealth(key));
    // A Windows in another language: the configuration file confirms Windows RE is on, and never reports it off.
    [Fact]
    public void ReAgentFileOnlyConfirmsEnabled()
    {
        const string on = """
            <?xml version='1.0' encoding='utf-8'?>
            <WindowsRE version="2.0">
              <WinreLocation path="\Recovery\WindowsRE" id="0" offset="1022973968384" guid="{25a3a427-50ad-401e-b6b4-fa24fa2c3bbd}"/>
              <InstallState state="1"/>
            </WindowsRE>
            """;
        Assert.True(Recovery.ReAgentEnabled(on));
        Assert.Null(Recovery.ReAgentEnabled(on.Replace("state=\"1\"", "state=\"0\"")));
        Assert.Null(Recovery.ReAgentEnabled(on.Replace("\\Recovery\\WindowsRE", "")));
        Assert.Null(Recovery.ReAgentEnabled(on.Replace("{25a3a427-50ad-401e-b6b4-fa24fa2c3bbd}", "{00000000-0000-0000-0000-000000000000}")));
        Assert.Null(Recovery.ReAgentEnabled(on.Replace("<InstallState state=\"1\"/>", "<InstallState state=\"1\"/><InstallState state=\"1\"/>")));
        Assert.Null(Recovery.ReAgentEnabled("<WindowsRE><"));
    }
    [Fact]
    public void Reused()
    {
        Assert.False(Recovery.Created([12], [12], 12));
        Assert.False(Recovery.Created([12], [12], 13));
        Assert.True(Recovery.Created([12], [12, 13], 13));
    }
    [Fact]
    public void Battery()
    {
        Assert.Null(Recovery.Retention(0, 10));
        Assert.Null(Recovery.Retention(100, double.NaN));
        Assert.Equal(80, Recovery.Retention(100, 80));
    }
}
