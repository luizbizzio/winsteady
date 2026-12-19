using WinSteady.Core;
using WinSteady.Windows;
namespace WinSteady.Tests;

public class SafetyTests
{
    public static readonly Volume Os = new(@"\\?\Volume{b4886611-19b0-4bba-b74c-ef4ed2d805ab}\", "D:", "NTFS", true, true, false, true, true, true, Health.Healthy, 100UL << 30, 50UL << 30);
    [Fact]
    public void Storage()
    {
        Assert.True(Os.Ntfs);
        Assert.False((Os with { Protected = true }).Ntfs);
        Assert.False((Os with { Fixed = false }).Ntfs);
        Assert.False((Os with { FileSystem = "ReFS" }).Ntfs);
        Assert.False((Os with { Mapped = false }).CanTrim);
        Assert.Equal(Health.Critical, Inventory.Space(Os with { Free = 1 }, new()));
        Assert.Equal(Health.Unknown, Inventory.Space(Os with { Total = 0 }, new()));
    }
    [Theory]
    [InlineData("disk", 7, true)]
    [InlineData("disk", 129, false)]
    [InlineData("stornvme", 129, true)]
    [InlineData("Ntfs", 98, true)]
    [InlineData("Other", 98, false)]
    public void Providers(string name, int id, bool match) => Assert.Equal(match, StorageEvents.Matches(name, id));
    [Fact]
    public void Gates()
    {
        var s = new Safety(true, false, true, false, false, true, false, false);
        var r = new Request(Job.RestoreHealth);
        Assert.Equal(Permit.Allow, Policy.Decide(r, s).Permit);
        foreach (var unsafeState in new[]{s with{OnAc=false},s with{Servicing=null},s with{Servicing=true},s with{Reboot=true},
            s with{SpaceOk=false},s with{StorageKnown=false},s with{OfflineRepair=true},s with{OperationActive=true}})
            Assert.Equal(Permit.Defer, Policy.Decide(r, unsafeState).Permit);
    }
}
