using System.Net;
using System.Net.Http;
using WinSteady.App;
using WinSteady.Core;

namespace WinSteady.Tests;

public class UpdateChecks
{
    sealed class Answers(Func<Uri, HttpResponseMessage> answer) : HttpMessageHandler
    {
        internal List<string> Asked { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            Asked.Add(request.RequestUri!.Host);
            return Task.FromResult(answer(request.RequestUri));
        }
    }
    static HttpResponseMessage Redirect(string to)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new(to);
        return response;
    }
    const string Releases = "https://github.com/luizbizzio/winsteady/releases/";

    // The list is refused (its hourly limit is used up): the latest release still answers.
    [Theory]
    [InlineData("1.0.0", "9999.1.2")]
    [InlineData("9999.1.2", null)]
    public async Task LatestReleaseStandsInForARefusedList(string current, string? offered)
    {
        var web = new Answers(uri => uri.Host == "api.github.com" ? new(HttpStatusCode.Forbidden) : Redirect(Releases + "tag/v9999.1.2"));
        var offer = await Updater.CheckAsync(new HttpClient(web), current, CancellationToken.None);
        Assert.Equal(offered, offer?.Version);
        Assert.Equal(["api.github.com", "github.com"], web.Asked);
        if (offer == null) return;
        Assert.Equal(Releases + "download/v9999.1.2/" + Updater.PackageName, offer.Package.AbsoluteUri);
        Assert.Equal(Releases + "download/v9999.1.2/SHA256SUMS.txt", offer.Checksum.AbsoluteUri);
    }

    [Fact]
    public async Task AWorkingListIsEnough()
    {
        var web = new Answers(_ => new(HttpStatusCode.OK) { Content = new StringContent("[]") });
        Assert.Null(await Updater.CheckAsync(new HttpClient(web), "1.0.0", CancellationToken.None));
        Assert.Equal(["api.github.com"], web.Asked);
    }

    // The code GitHub answered with reaches the window, which shows it.
    [Fact]
    public async Task ARefusalKeepsItsCode()
    {
        var web = new Answers(_ => new(HttpStatusCode.ServiceUnavailable));
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => Updater.CheckAsync(new HttpClient(web), "1.0.0", CancellationToken.None));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, error.StatusCode);
    }

    [Theory]
    [InlineData(Releases + "tag/v1.2.3", "1.2.3")]
    [InlineData(Releases + "tag/v1.2.3-preview.1", null)]
    [InlineData(Releases + "tag/v1.2.3/../../evil", null)]
    [InlineData(Releases + "tag/v1.2.3?x=y", null)]
    [InlineData(Releases, null)]
    [InlineData("https://example.com/luizbizzio/winsteady/releases/tag/v1.2.3", null)]
    [InlineData("http://github.com/luizbizzio/winsteady/releases/tag/v1.2.3", null)]
    public void OnlyThisRepositorysReleaseCounts(string location, string? version) => Assert.Equal(version, Updater.LatestVersion(new(location)));

    [Fact]
    public void ChecksDailyAndSoonerAfterAFailure()
    {
        Assert.Equal(TimeSpan.FromDays(1), Updater.NextCheck(0));
        Assert.Equal(TimeSpan.FromMinutes(10), Updater.NextCheck(1));
        Assert.True(Updater.NextCheck(2) > Updater.NextCheck(1) && Updater.NextCheck(50) < Updater.NextCheck(0));
    }

    [Theory]
    [InlineData("https://github.com/luizbizzio/winsteady", true)]
    [InlineData("https://github.com/luizbizzio/winsteady/releases/tag/v1.0.3", true)]
    [InlineData("https://github.com/luizbizzio/winsteady#license", true)]
    [InlineData("https://github.com/luizbizzio/winsteady-evil", false)]
    [InlineData("https://github.com/luizbizzio/winsteady/../other", false)]
    [InlineData("https://example.com/luizbizzio/winsteady", false)]
    [InlineData("file:///C:/Windows/System32/cmd.exe", false)]
    [InlineData(@"C:\Windows\System32\cmd.exe", false)]
    public void TheDesktopOnlyOpensPagesOfTheProject(string page, bool allowed) => Assert.Equal(allowed, UserMode.ProjectPage(page));

    [Theory]
    [InlineData(unchecked((int)0x800F0915), "0x800F0915")]
    [InlineData(0, "0")]
    [InlineData(1058, "1058")]
    public void WindowsErrorsReadInHexadecimal(int code, string shown) => Assert.Equal(shown, Presentation.ExitCode(code));

    // The codes DISM gives when it has no copy of the files to put back.
    [Theory]
    [InlineData(0x800F0915, true)]
    [InlineData(0x800F081F, true)]
    [InlineData(0x80073712, false)]
    public void MissingRepairFilesAreRecognised(uint code, bool missing) => Assert.Equal(missing, WinSteady.Windows.Dism.SourceMissing(unchecked((int)code)));

    // A restart Windows accepted but nobody can verify (its event was cleared) does not end scheduled restarts for good.
    [Theory]
    [InlineData(-1, true)]
    [InlineData(-8, false)]
    [InlineData(900, false)]
    public void AnUnverifiedRestartIsAwaitedForAWeek(int days, bool awaited)
    {
        var now = DateTimeOffset.UtcNow;
        Assert.Equal(awaited, WinSteady.Windows.Sessions.Awaited(new(now.AddDays(days), new(Permit.Defer, "")), now));
    }

    [Fact]
    public void OnlyTheLatestRunOfAJobAsksForAReview()
    {
        var now = DateTimeOffset.UtcNow;
        Result Run(Job job, Outcome status, int hoursAgo) => new(new(job), status, Health.Unknown, "") { Started = now.AddHours(-hoursAgo), Ended = now.AddHours(-hoursAgo) };
        Assert.False(Presentation.NeedsReview([]));
        Assert.False(Presentation.NeedsReview([Run(Job.RestoreHealth, Outcome.Failed, 1)]));
        Assert.False(Presentation.NeedsReview([Run(Job.Sfc, Outcome.Interrupted, 2), Run(Job.Sfc, Outcome.Completed, 1)]));
        Assert.True(Presentation.NeedsReview([Run(Job.Sfc, Outcome.Interrupted, 2), Run(Job.Cleanup, Outcome.Completed, 1)]));
    }
}
