using WinSteady.Windows;
using WinSteady.Core;
namespace WinSteady.Tests;

public class PolicyReview
{
    [Fact]
    public void WorstStorageEvidenceWins()
    {
        Assert.Equal(Health.Critical, Probe.CombinedHealth(Health.Critical, Health.Unknown, Health.Warning));
        Assert.Equal(Health.Unknown, Probe.CombinedHealth(Health.Healthy, Health.Unknown));
        var i = new Inventory { Volumes = [SafetyTests.Os, SafetyTests.Os with { System = false, Health = Health.Critical }] };
        Assert.True(i.For(new(Job.Sfc), new(), i.Captured).CriticalDisk);
    }
    [Fact]
    public void NoDuplicateOrGuessedBootCheck()
    {
        Assert.Equal(BootStatus.Unknown, Offline.Parse(new(0, "D: ist nicht fehlerhaft."), "D:"));
        Assert.Equal(BootStatus.Unknown, Offline.Parse(new(0, "D: is not dirty.\nD: is dirty."), "D:"));
        Assert.Equal(BootStatus.Unknown, Offline.Parse(new(1, "D: is not dirty."), "D:"));
        Assert.Equal(BootStatus.Unknown, Offline.Parse(new(0, "D: is not dirty."), "E:"));
        Assert.Equal(BootStatus.Scheduled, Offline.Parse(new(0, "D: has been scheduled to be checked manually the next time the system restarts."), "D:"));
        var v = SafetyTests.Os;
        var i = new Inventory { Volumes = [v], StorageLogAvailable = true, Ac = true, Reboot = false, Servicing = false, LowLoad = true };
        History h = new();
        Permit Decide(BootStatus status, bool? dirty = false) => Offline.Assess(i, h, new(), v, status, dirty, i.Captured).Permit;
        Assert.Equal(Permit.Defer, Decide(BootStatus.Clear));
        i.Add("NTFS review", v.Id, Health.Warning, "System", "test");
        Assert.Equal(Permit.Allow, Decide(BootStatus.Clear));
        Assert.Equal(Permit.Defer, Decide(BootStatus.Dirty));
        Assert.Equal(Permit.Defer, Decide(BootStatus.Clear, null));
        Assert.Equal(Permit.Defer, Decide(BootStatus.Scheduled));
        i.Add("Disk", "device", Health.Critical, "test", "test");
        Assert.Equal(Permit.Block, Decide(BootStatus.Clear));
        Assert.False(Protection.ReadDirtyFlag([0, 0, 0, 0], 4));
        Assert.True(Protection.ReadDirtyFlag([1, 0, 0, 0], 4));
        Assert.Null(Protection.ReadDirtyFlag([0, 0, 0, 0], 0));
        Assert.Null(Protection.ReadDirtyFlag([0, 0], 4));
    }
    [Fact]
    public void SettingsAreScoped()
    {
        Assert.Null(Protection.TrimState(new(0, "NTFS DisableDeleteNotify = 0\nNTFS DisableDeleteNotify = 1")));
        Assert.Null(Protection.TrimState(new(0, "ReFS DisableDeleteNotify = 0")));
        Assert.True(Protection.TrimState(new(0, "NTFS DisableDeleteNotify = 0 (Disabled)")));
        Assert.Null(SettingsChange.Proposal("HibernateType", "absent", "disk"));
        Assert.Null(SettingsChange.Proposal("Trim", null, "disk"));
        Assert.Null(SettingsChange.Proposal("FastStartup", null, "disk"));
        var off = SettingsChange.Proposal("FastStartup", "enabled", "disk")!;
        Assert.Equal(("enabled", "disabled"), (off.Before, off.Applied));
        Assert.True(off.CanRestore("disabled", "disk"));
        Assert.False(off.CanRestore("enabled", "disk"));
        var on = SettingsChange.Proposal("FastStartup", "disabled", "disk")!;
        Assert.Equal(("disabled", "enabled"), (on.Before, on.Applied));
        var change = SettingsChange.Proposal("HibernateType", "reduced", "disk");
        Assert.True(change!.CanRestore("full", "disk"));
        Assert.False(change.CanRestore("full", "another"));
        var i = new Inventory { Volumes = [SafetyTests.Os] };
        Assert.True(SettingsChange.Applicable("Trim", i));
        i.Volumes.Add(SafetyTests.Os with { System = false, FileSystem = "ReFS" });
        Assert.False(SettingsChange.Applicable("Trim", i));
        Assert.Equal(Permit.Manual, Policy.Decide(new(Job.SpotFix), new(true, false, true, false, false, true, false, false)).Permit);
    }
}
