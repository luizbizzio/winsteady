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
    [Fact]
    public void OnlyCriticalFreeSpaceHoldsRepairs()
    {
        var i = new Inventory { StorageLogAvailable = true };
        i.Volumes.Add(Os with { Total = 256UL << 30, Free = 40UL << 30 });
        Assert.Equal(Health.Warning, Inventory.Space(i.Volumes[0], new()));
        Assert.True(i.For(new(Job.RestoreHealth), new(), i.Captured).SpaceOk);
        i.Volumes[0] = i.Volumes[0] with { Free = 11UL << 30 };
        Assert.True(i.For(new(Job.RestoreHealth), new(), i.Captured).SpaceOk);
        i.Volumes[0] = i.Volumes[0] with { Free = 9UL << 30 };
        Assert.False(i.For(new(Job.RestoreHealth), new(), i.Captured).SpaceOk);
    }
    // A failing USB stick or another drive is shown but holds no work on the drive Windows runs from.
    [Fact]
    public void CriticalFindingsHoldOnlyTheirOwnDisk()
    {
        var system = Os with { DiskKey = "sys", DiskNumber = 0 };
        var other = Os with { Id = @"\\?\Volume{c4886611-19b0-4bba-b74c-ef4ed2d805ab}\", Letter = "E:", System = false, DiskKey = "usb", DiskNumber = 2 };
        Inventory Data(params Evidence[] checks) { var i = new Inventory { StorageLogAvailable = true, Volumes = [system, other] }; i.Checks.AddRange(checks); return i; }
        Evidence Critical(string module, string target) => new(module, target, Health.Critical, "test", "detail", DateTimeOffset.UtcNow);
        foreach (var module in new[] { "Disk", "SMART", "Storage events", "Trend" })
        {
            var usb = Data(Critical(module, "usb"));
            Assert.False(usb.For(new(Job.Sfc), new(), usb.Captured).CriticalDisk);
            Assert.True(usb.For(new(Job.CheckDisk, other.Id), new(), usb.Captured).CriticalDisk);
            var own = Data(Critical(module, "sys"));
            Assert.True(own.For(new(Job.Sfc), new(), own.Captured).CriticalDisk);
            Assert.True(own.For(new(Job.CheckDisk, other.Id), new(), own.Captured).CriticalDisk);
            // Not tied to a disk: it counts everywhere.
            var unknown = Data(Critical(module, "machine"));
            Assert.True(unknown.For(new(Job.Sfc), new(), unknown.Captured).CriticalDisk);
        }
        var failing = new Inventory { StorageLogAvailable = true, Volumes = [system, other with { Health = Health.Critical }] };
        Assert.False(failing.For(new(Job.Sfc), new(), failing.Captured).CriticalDisk);
        // Disks that cannot be told apart: every finding counts.
        var unmapped = new Inventory { StorageLogAvailable = true, Volumes = [system with { DiskKey = null }, other] };
        unmapped.Checks.Add(Critical("Disk", "usb"));
        Assert.True(unmapped.For(new(Job.Sfc), new(), unmapped.Captured).CriticalDisk);
    }
    [Fact]
    public void DiskEventsNameTheirDisk()
    {
        Volume[] volumes = [Os with { DiskKey = "sys", DiskNumber = 0 }, Os with { DiskKey = "usb", DiskNumber = 2 }];
        Assert.Equal("usb", StorageEvents.DiskTarget([@"\Device\Harddisk2\DR2"], volumes));
        Assert.Equal("sys", StorageEvents.DiskTarget([@"\Device\Harddisk0\DR0", "0x10"], volumes));
        Assert.Equal("disk 5", StorageEvents.DiskTarget([@"\Device\Harddisk5\DR5"], volumes));
        Assert.Equal("machine", StorageEvents.DiskTarget(["no device"], volumes));
        Assert.Equal("machine", StorageEvents.DiskTarget([@"\Device\Harddisk0\DR0", @"\Device\Harddisk2\DR2"], volumes));
    }
    // Offline repair evidence holds its own volume. Only evidence on the Windows volume, or not tied to one, holds all.
    // A Windows volume whose disk cannot be matched still gets the jobs on Windows as a whole, not the disk jobs.
    [Fact]
    public void UnmappedWindowsVolumeStillGetsMachineJobs()
    {
        var i = new Inventory { StorageLogAvailable = true, Volumes = [Os with { Mapped = false, DiskKey = null }] };
        foreach (var job in new[] { Job.Cleanup, Job.DefenderScan, Job.Sfc, Job.ScanHealth, Job.RestoreHealth, Job.RestorePoint, Job.ComponentCleanup })
            Assert.True(i.For(new(job), new(), i.Captured).StorageKnown);
        Assert.False(i.For(new(Job.CheckDisk, Os.Id), new(), i.Captured).StorageKnown);
        Assert.False(i.For(new(Job.Retrim, Os.Id), new(), i.Captured).StorageKnown);
        var sick = new Inventory { StorageLogAvailable = true, Volumes = [Os with { Mapped = false, Health = Health.Warning }] };
        Assert.False(sick.For(new(Job.Cleanup), new(), sick.Captured).StorageKnown);
        sick.Checks.Add(new("SMART", "unidentified", Health.Critical, "x", "x", sick.Captured));
        Assert.True(i.For(new(Job.Cleanup), new(), i.Captured).StorageKnown);
        i.Checks.Add(new("SMART", "disk9", Health.Critical, "x", "x", i.Captured));
        Assert.True(i.For(new(Job.Cleanup), new(), i.Captured).CriticalDisk);
    }
    [Fact]
    public void OfflineEvidenceHoldsItsOwnVolume()
    {
        var other = Os with { Id = @"\\?\Volume{c4886611-19b0-4bba-b74c-ef4ed2d805ab}\", Letter = "E:", System = false };
        var i = new Inventory { StorageLogAvailable = true, Volumes = [Os, other] };
        i.OfflineVolumes.Add(other.Id);
        Assert.False(i.For(new(Job.Sfc), new(), i.Captured).OfflineRepair);
        Assert.True(i.For(new(Job.CheckDisk, other.Id), new(), i.Captured).OfflineRepair);
        i.OfflineVolumes.Add(Os.Id);
        Assert.True(i.For(new(Job.Sfc), new(), i.Captured).OfflineRepair);
        var global = new Inventory { StorageLogAvailable = true, Volumes = [Os, other], HasOfflineEvidence = true };
        Assert.True(global.For(new(Job.Sfc), new(), global.Captured).OfflineRepair);
        Assert.Same(other, StorageEvents.MatchDevice([Os, other], [@"\Device\HarddiskVolume5", "label"], v => v == other ? @"\Device\HarddiskVolume5" : @"\Device\HarddiskVolume3"));
        Assert.Null(StorageEvents.MatchDevice([Os, other], [@"\Device\HarddiskVolumeShadowCopy18"], v => @"\Device\HarddiskVolume3"));
    }
    [Fact]
    public void UnreadableHardwareLogHoldsNothing()
    {
        var i = new Inventory { StorageLogAvailable = true, Volumes = [Os] };
        i.Add("Hardware", "machine", Health.Unknown, "Windows", "Unavailable");
        Assert.False(i.For(new(Job.Sfc), new(), i.Captured).HardwareRisk);
        i.Add("Hardware", "machine", Health.Critical, "WHEA-Logger", "fatal");
        Assert.True(i.For(new(Job.Sfc), new(), i.Captured).HardwareRisk);
    }
    // A volume asking for a scan only lets the scan through, and only when the disks are healthy.
    [Fact]
    public void ScanNeededVolumeAllowsOnlyTheScan()
    {
        var i = new Inventory { StorageLogAvailable = true };
        i.Volumes.Add(Os with { Health = Health.Warning, ScanNeeded = true });
        Assert.True(i.For(new(Job.CheckDisk, Os.Id), new(), i.Captured).StorageKnown);
        Assert.False(i.For(new(Job.Sfc), new(), i.Captured).StorageKnown);
        Assert.False(i.For(new(Job.Retrim, Os.Id), new(), i.Captured).StorageKnown);
        i.Volumes[0] = i.Volumes[0] with { ScanNeeded = false };
        Assert.False(i.For(new(Job.CheckDisk, Os.Id), new(), i.Captured).StorageKnown);
    }
    // Low free space or an update waiting for a restart can last for weeks. Low space holds only the jobs that need
    // room, and a pending restart only the jobs that use Windows servicing or repair files.
    [Fact]
    public void JobsWaitOnlyForWhatTheyNeed()
    {
        var s = new Safety(true, false, true, false, false, true, false, false);
        foreach (var job in new[] { Job.Retrim, Job.Cleanup, Job.DefenderScan, Job.DefenderFullScan, Job.Sfc, Job.ScanHealth, Job.CheckDisk, Job.ComponentCleanup })
        {
            Assert.Equal(Permit.Allow, Policy.Decide(new(job), s with { SpaceOk = false }).Permit);
            // Disk risk, a running repair tool and power still hold them.
            Assert.NotEqual(Permit.Allow, Policy.Decide(new(job), s with { CriticalDisk = true }).Permit);
            Assert.NotEqual(Permit.Allow, Policy.Decide(new(job), s with { OperationActive = true }).Permit);
            Assert.NotEqual(Permit.Allow, Policy.Decide(new(job), s with { OnAc = false }).Permit);
            Assert.NotEqual(Permit.Allow, Policy.Decide(new(job), s with { StorageKnown = false }).Permit);
        }
        foreach (var job in new[] { Job.RestoreHealth, Job.RestorePoint, Job.Defrag })
            Assert.Equal(Permit.Defer, Policy.Decide(new(job), s with { SpaceOk = false }).Permit);
        foreach (var job in new[] { Job.Retrim, Job.Cleanup, Job.DefenderScan, Job.DefenderFullScan, Job.Defrag })
        {
            Assert.Equal(Permit.Allow, Policy.Decide(new(job), s with { Reboot = true }).Permit);
            Assert.Equal(Permit.Allow, Policy.Decide(new(job), s with { Reboot = null }).Permit);
        }
        foreach (var job in new[] { Job.Sfc, Job.ScanHealth, Job.RestoreHealth, Job.CheckDisk, Job.ComponentCleanup, Job.RestorePoint })
        {
            Assert.Equal(Permit.Defer, Policy.Decide(new(job), s with { Reboot = true }).Permit);
            Assert.Equal(Permit.Defer, Policy.Decide(new(job), s with { Servicing = true }).Permit);
        }
        // Windows Update installing holds only what touches servicing.
        foreach (var job in new[] { Job.Retrim, Job.Cleanup, Job.DefenderScan, Job.DefenderFullScan, Job.Defrag })
        {
            Assert.Equal(Permit.Allow, Policy.Decide(new(job), s with { Servicing = true }).Permit);
            Assert.Equal(Permit.Allow, Policy.Decide(new(job), s with { Servicing = null }).Permit);
        }
    }
}
