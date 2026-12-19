using WinSteady.Core;
using WinSteady.Windows;
namespace WinSteady.Tests;

public class HardwareReview
{
    [Theory]
    [InlineData("20261216100000.000000-000", true)]
    [InlineData("20261214100000.000000-000", false)]
    [InlineData("", false)]
    public void ARestorePointFromTodayCounts(string created, bool recent) =>
        Assert.Equal(recent, Recovery.Recent(created, new DateTimeOffset(2026, 12, 16, 20, 0, 0, TimeSpan.Zero)));

    [Theory]
    [InlineData("Verification 45% complete.", 45)]
    [InlineData("[====      12.0%       ]", 12)]
    [InlineData("10%\r\n20%", 20)]
    [InlineData("V\0e\0r\0 \08\0%\0", 8)]
    [InlineData("No problems found", null)]
    [InlineData("250%", null)]
    public void ProgressIsReadFromToolOutput(string output, int? percent) => Assert.Equal(percent, Running.Parse(output));

    [Fact]
    public void LoadIsJudgedByItsAverage()
    {
        Assert.True(Probe.LowLoad([95, 30, 20, 25], 60));
        Assert.False(Probe.LowLoad([95, 90, 70], 60));
        // A load Windows does not report holds nothing.
        Assert.True(Probe.LowLoad([10, null], 60));
        Assert.True(Probe.LowLoad([null], 60));
        Assert.True(Probe.LowLoad([], 60));
        Assert.False(Probe.LowLoad([95, null], 60));
    }

    [Theory]
    [InlineData("O:BAG:BAD:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;GRGX;;;BU)", true)]
    [InlineData("O:BAG:BAD:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;0x1200a9;;;BU)", true)]
    [InlineData("O:BAG:BAD:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;GW;;;BU)", false)]
    [InlineData("O:BAG:BAD:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;FA;;;BU)", false)]
    public void OtherAccountsMayOnlyReadAndStartTasks(string sddl, bool accepted)
    {
        var error = Record.Exception(() => Install.CheckTaskAcl(sddl));
        Assert.Equal(accepted, error == null);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(100, false)]
    [InlineData(900, true)]
    public void AnIdleServicingHostIsNotActivity(int milliseconds, bool working) =>
        Assert.Equal(working, ServicingActivity.Working(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5) + TimeSpan.FromMilliseconds(milliseconds)));

    [Theory]
    [InlineData("boot notification · 7 sections · Intel PMC ×2, Intel PMC reset ×2, Intel PMC trace ×2, Intel TCSS ×1", true)]
    [InlineData("boot notification · 2 sections · Intel PMC ×1, memory ×1", false)]
    [InlineData("CPER · 1 sections · Intel PMC ×1", false)]
    [InlineData("boot notification · 1 sections · Intel MCA ×1", false)]
    [InlineData("Section details unavailable", false)]
    [InlineData("boot notification · 1 sections · malformed", false)]
    public void RecognizesIntelPowerSections(string description, bool matches) =>
        Assert.Equal(matches, Cper.PowerTelemetry(description));

    [Theory]
    [InlineData("Normal", "True", "0", Health.Healthy)]
    [InlineData("Normal", "False", "0", Health.Warning)]
    [InlineData("Normal", "True", "9", Health.Warning)]
    [InlineData("Normal", "", "0", Health.Unknown)]
    [InlineData("Passive Mode", "False", "0", Health.NotApplicable)]
    [InlineData("", "True", "0", Health.Unknown)]
    public void ProviderEvidence(string mode, string enabled, string age, Health result) =>
       Assert.Equal(result, Antivirus.Classify(mode, enabled, age));

    [Fact]
    public void UnreadableChecksKeepTheLastReading()
    {
        var at = DateTimeOffset.UtcNow;
        Evidence Read(string module, Health health) => new(module, "machine", health, "test", "detail", at);
        Summary Of(params Evidence[] checks) => new(at, [.. checks], [], null);
        Evidence Refused(string module) => new(module, "machine", Health.Unknown, "test", "Access denied by Windows.", at);
        var merged = Of(Refused("Disk"), Read("Power", Health.Unknown), Read("Servicing", Health.Unknown), Read("WinRE", Health.Unknown),
                Read("System Protection", Health.Unknown))
            .WithPublished(Of(Read("Disk", Health.Healthy), Read("Servicing", Health.Warning), Read("WinRE", Health.Healthy),
                Read("System Protection", Health.Healthy)));
        Assert.Equal(Health.Healthy, merged.Checks.Single(c => c.Module == "WinRE").Health);
        Assert.Equal(Health.Healthy, merged.Checks.Single(c => c.Module == "System Protection").Health);
        Assert.Equal(Health.Healthy, merged.Checks.Single(c => c.Module == "Disk").Health);
        Assert.Equal(Health.Unknown, merged.Checks.Single(c => c.Module == "Power").Health);
        // Nothing is happening now, so an old warning does not come back.
        Assert.Equal(Health.Unknown, merged.Checks.Single(c => c.Module == "Servicing").Health);
    }

    [Fact]
    public void FailedUpdatesSettleOnceWindowsMovesOn()
    {
        var day = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
        Evidence Row(string title, int result, int days) => new("Updates", "machine", result == 2 ? Health.NotApplicable : Health.Warning, "WUA",
            $"{title} · operation 1 · result {result} · 0x00000000", day.AddDays(days));
        var checks = new List<Evidence>
        {
            Row("2026-11 Preview Update (KB5132057) (26300.10075)", 4, 1), Row("2026-11 Preview Update (KB5132057) (26300.10075)", 4, 2),
            Row("2026-12 Security Update (KB5143579) (26300.10251)", 2, 30),
            Row("Some Driver Update", 4, 3), Row("Some Driver Update", 4, 4),
        };
        Monitoring.Settle(checks);
        var left = checks.Where(c => c.Health == Health.Warning).ToList();
        Assert.Single(left);
        Assert.StartsWith("Some Driver Update", left[0].Detail);
        // The same on a Windows in Portuguese. A .NET update is not replaced by a Windows one.
        checks =
        [
            Row("2026-11 Atualização de Visualização (KB5132057) (26300.10075)", 4, 1),
            Row("2026-11 Atualização Cumulativa para .NET Framework 3.5 e 4.8.1 para Windows 11 (KB5050001)", 4, 1),
            Row("2026-12 Atualização de Segurança (KB5143579) (26300.10251)", 2, 30),
        ];
        Monitoring.Settle(checks);
        Assert.Contains(".NET", checks.Single(c => c.Health == Health.Warning).Detail);
        // A Defender platform update installed later does not stand in for a failed Windows update.
        checks =
        [
            Row("2026-12 Atualização Cumulativa (KB5143579) (26300.10251)", 4, 1),
            Row("2026-12 Update for Windows Security platform antimalware platform - KB5007651 (Version 1.0.2507.26002)", 2, 5),
        ];
        Monitoring.Settle(checks);
        Assert.Single(checks, c => c.Health == Health.Warning);
    }

    [Fact]
    public void CrashLogBoundaries()
    {
        var b = new byte[240];
        "CPER"u8.CopyTo(b); b.AsSpan(6, 4).Fill(255);
        b[10] = b[12] = 1; b[20] = 240; b[128] = 200; b[132] = 40;
        Guid.Parse("81212a96-09ed-4996-9471-8d729c8e69ed").TryWriteBytes(b.AsSpan(144));
        b[200] = b[201] = 2;
        Guid.Parse("8f87f311-c998-4d9e-a0c4-6065518c4f6d").TryWriteBytes(b.AsSpan(216));
        b[235] = 0x41; b[236] = 2;
        string Read() => Cper.Describe(Convert.ToHexString(b));
        Assert.Contains("Intel PMC", Read());
        b[235] = 0x16; Assert.Contains("Intel TCSS", Read());
        b[236] = 255; Assert.Contains("incomplete", Read());
        b[128] = 199; Assert.Contains("unavailable", Read());
        b[131] = 127; Assert.Contains("unavailable", Read());
        b[131] = 0; b[128] = 201; Assert.Contains("unavailable", Read());
        Assert.Contains("unavailable", Cper.Describe(Convert.ToHexString(b)[..^2] + "ZZ"));
    }
}
