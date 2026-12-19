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
