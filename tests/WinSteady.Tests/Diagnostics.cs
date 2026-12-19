using WinSteady.Core;
using WinSteady.Windows;
namespace WinSteady.Tests;

public class Diagnostics
{
    [Fact]
    public void MissingProviderAfterFailure()
    {
        var i = new Inventory();
        History h = new();
        h.Trends.Add(new("SMART", "device", Health.Critical, "NVMe", "fixture", i.Captured.AddDays(-1)));
        i.Add("SMART", "other", Health.Healthy, "NVMe", "fixture");
        i.Add("SMART", "device", Health.Healthy, "CIM", "fixture");
        i.Compare(h);
        Assert.True(i.For(new(Job.Sfc), new(), i.Captured).CriticalDisk);
        var fresh = new Inventory();
        fresh.Add("SMART", "device", Health.Healthy, "NVMe", "fixture");
        fresh.Compare(h);
        Assert.False(fresh.For(new(Job.Sfc), new(), fresh.Captured).CriticalDisk);
    }
    [Fact]
    public void NvmePage()
    {
        var b = Protection.NvmeRequest();
        Assert.Equal(49, b[0]);
        Assert.Equal(2, b[16]);
        b[0] = b[4] = 48;
        Evidence Read() => Protection.DecodeNvme(b, b.Length, "fixture", DateTimeOffset.UtcNow);
        Assert.Equal(Health.Unknown, Read().Health);
        b[49] = 52; b[50] = 1; b[51] = 100; b[52] = 5; b[53] = 7;
        Assert.Equal(Health.Healthy, Read().Health);
        Assert.Equal(35, Read().Metrics!["Temperature"]);
        b[53] = 101;
        Assert.Equal(Health.Warning, Read().Health);
        // Temperature alone (bit 1) passes when the drive cools: a warning. Spare, reliability or read-only bits are critical.
        b[48] = 2;
        Assert.Equal(Health.Warning, Read().Health);
        b[48] = 4;
        Assert.Equal(Health.Critical, Read().Health);
        // A lifetime media error count is a warning. A new one is critical through the Trend comparison.
        b[48] = 0; b[48 + 160 + 15] = 1;
        Assert.Equal(Health.Warning, Read().Health);
        Assert.False(Read().Metrics!.ContainsKey("MediaErrors"));
        Assert.Equal(Health.Unknown, Protection.DecodeNvme(b, 559, "fixture", default).Health);
        b[27] = 127;
        Assert.Equal(Health.Unknown, Read().Health);
    }
    [Fact]
    public void Ntfs98()
    {
        const string p = "Microsoft-Windows-Ntfs";
        Assert.True(StorageEvents.InformationalNtfs(p, 98, 4, 0, "0"));
        Assert.False(StorageEvents.InformationalNtfs(p, 98, 4, 0, null));
        Assert.False(StorageEvents.InformationalNtfs(p, 98, 4, 0, "1"));
        Assert.False(StorageEvents.InformationalNtfs(p, 98, 2, 0, "0"));
        Assert.False(StorageEvents.InformationalNtfs(p, 55, 4, 0, "0"));
        Assert.False(StorageEvents.InformationalNtfs("other", 98, 4, 0, "0"));
        Assert.Equal(Health.NotApplicable, Inventory.Space(SafetyTests.Os with { Protected = true, Free = 1 }, new()));
    }
    [Fact]
    public void HardwareHold()
    {
        byte[] raw = new byte[200];
        "CPER"u8.CopyTo(raw);
        raw.AsSpan(6, 4).Fill(255); raw[10] = raw[12] = 1; raw[20] = 200;
        Assert.Equal(1, StorageEvents.Severity(Convert.ToHexString(raw)));
        raw[20] = 199;
        Assert.Null(StorageEvents.Severity(Convert.ToHexString(raw)));
        var i = new Inventory { Volumes = [SafetyTests.Os], Ac = true, Servicing = false, Reboot = false, LowLoad = true, StorageLogAvailable = true };
        i.Add("Hardware", "machine", Health.Critical, "WHEA-Logger", "fatal");
        Request job = new(Job.CheckDisk);
        var s = i.For(job, new(), i.Captured);
        Assert.False(s.CriticalDisk);
        Assert.Equal(Permit.Defer, Policy.Decide(job, s).Permit);
    }
}
