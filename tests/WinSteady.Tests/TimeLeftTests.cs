using WinSteady.App;
using WinSteady.Core;

namespace WinSteady.Tests;

public class TimeLeftTests
{
    static Result Ran(Job job, int seconds, int daysAgo = 1)
    {
        var start = DateTimeOffset.UtcNow.AddDays(-daysAgo);
        return new Result(new Request(job, "machine"), Outcome.Completed, Health.Healthy, "Done") { Started = start, Ended = start.AddSeconds(seconds) };
    }

    [Fact]
    public void UsesTheTypicalTimeOfEarlierRuns()
    {
        var history = new[] { Ran(Job.Sfc, 100, 3), Ran(Job.Sfc, 120, 2), Ran(Job.Sfc, 140, 1) };
        var left = Presentation.TimeLeft(history, Job.Sfc, 50, TimeSpan.FromSeconds(60));
        Assert.Equal(60, left!.Value.TotalSeconds, 1);
    }

    [Fact]
    public void WithoutPercentItSubtractsTheTimeSoFar()
    {
        var left = Presentation.TimeLeft([Ran(Job.RestoreHealth, 300)], Job.RestoreHealth, null, TimeSpan.FromSeconds(100));
        Assert.Equal(200, left!.Value.TotalSeconds, 1);
    }

    [Fact]
    public void WithoutHistoryItUsesThePaceOnlyOnceEnoughIsDone()
    {
        Assert.Null(Presentation.TimeLeft([], Job.Sfc, 5, TimeSpan.FromSeconds(10)));
        var left = Presentation.TimeLeft([], Job.Sfc, 25, TimeSpan.FromSeconds(30));
        Assert.Equal(90, left!.Value.TotalSeconds, 1);
    }

    [Fact]
    public void ShortStepsAndOtherJobsGiveNoEstimate()
    {
        Assert.Null(Presentation.TimeLeft([Ran(Job.Retrim, 8)], Job.Retrim, null, TimeSpan.FromSeconds(2)));
        Assert.Null(Presentation.TimeLeft([Ran(Job.Sfc, 120)], Job.Cleanup, null, TimeSpan.FromSeconds(60)));
        Assert.Null(Presentation.TimeLeft([Ran(Job.Sfc, 120)], Job.Sfc, 99, TimeSpan.FromSeconds(110)));
    }

    [Fact]
    public void Wording()
    {
        Assert.Equal("about 1 min left", Presentation.LeftText(TimeSpan.FromSeconds(40)));
        Assert.Equal("about 3 min left", Presentation.LeftText(TimeSpan.FromSeconds(170)));
    }
}
