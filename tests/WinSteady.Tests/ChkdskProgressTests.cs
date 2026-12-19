using WinSteady.Windows;
namespace WinSteady.Tests;

public class ChkdskProgressTests
{
    [Fact]
    public void StagesCountEqually()
    {
        using (Running.Start(WinSteady.Core.Job.CheckDisk)) { }
        Assert.Equal(10, Running.Parse("Progress: 935223 of 3050752 done; Stage: 30%; Total:  4%; ETA:   0:07:18 .."));
        Assert.Equal(33 + 7, Running.Parse("Progress: 935223 of 4089830 done; Stage: 22%; Total:  4%; ETA:   0:07:18 .."));
        Assert.Equal(58, Running.Parse("Progress: 3533594 of 4089830 done; Stage: 74%; Total:  9%; ETA:   0:13:15 ."));
        Assert.Equal(66 + 5, Running.Parse("Progress: 1 of 99 done; Stage: 15%; Total: 60%; ETA: 0:00:10"));
    }

    [Fact]
    public void LocalizedLinesWork()
    {
        using (Running.Start(WinSteady.Core.Job.CheckDisk)) { }
        Assert.Equal(20, Running.Parse("Progresso: 5 de 100 concluído; Estágio: 60%; Total: 12%; ETA: 0:01:00"));
    }
}
