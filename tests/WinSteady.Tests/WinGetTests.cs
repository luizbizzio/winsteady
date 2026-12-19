using WinSteady.App;

namespace WinSteady.Tests;

public class WinGetTests
{
    const string Next = "9999.1.2";
    static readonly string Hash = new('a', 64);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyExactCatalogVersionAndNativeArchitecture(bool upgrade)
    {
        var args = WinGetUpdate.Arguments(Next, upgrade);
        Assert.Equal([upgrade ? "upgrade" : "show", "--id", "luizbizzio.WinSteady", "--exact", "--source", "winget",
            "--version", Next, "--architecture", System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(),
            upgrade ? "--interactive" : "--disable-interactivity"], args);
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("0.0.1")]
    [InlineData("9999.1.2 --force")]
    [InlineData("9999.1.2\n")]
    public void RejectsInvalidAndOlderVersions(string invalid) =>
        Assert.Throws<InvalidOperationException>(() => WinGetUpdate.Arguments(invalid, true));

    [Fact]
    public void RejectsEqualVersionAndDuplicateChecksums()
    {
        Assert.Throws<InvalidOperationException>(() => WinGetUpdate.Arguments(Updater.CurrentVersion(), true));
        Assert.Null(Updater.ParseChecksum($"{Hash}  test.exe\n{Hash}  test.exe", "test.exe"));
    }

    [Fact]
    public void ManualUpdateOpensOnlyTheOfficialReleasePage()
    {
        Assert.Equal("https://github.com/luizbizzio/winsteady/releases/tag/v" + Next, Updater.ReleasePage(Next));
        Assert.Throws<InvalidOperationException>(() => Updater.ReleasePage("1.0.49/../../evil"));
        Assert.Throws<InvalidOperationException>(() => Updater.ReleasePage("1.0.49?x=y"));
    }

    [Fact]
    public void CatalogMustMatchBothReleaseUrlAndDigest()
    {
        string show = $"URL do instalador: https://github.com/{Updater.Repository}/releases/download/v{Next}/{Updater.PackageName}\r\nSHA256: {Hash}";
        Assert.True(WinGetUpdate.Matches(show, Next, Hash.ToUpperInvariant()));
        Assert.False(WinGetUpdate.Matches(show, Next, new string('b', 64)));
        Assert.False(WinGetUpdate.Matches(show, "9999.1.3", Hash));
        Assert.False(WinGetUpdate.Matches(show.Replace("github.com", "example.com"), Next, Hash));
        Assert.False(WinGetUpdate.Matches(show + "\nOther: " + Hash, Next, Hash));
        Assert.False(WinGetUpdate.Matches(show.Replace(Updater.PackageName,"other.exe"), Next, Hash));
    }

    [Fact]
    public async Task ForeignDownloadUrlIsRejectedBeforeNetworkAccess()
    {
        var offer = new UpdateOffer(Next, new("https://example.com/setup.exe"), new("https://example.com/SHA256SUMS.txt"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Updater.ExpectedHash(offer, CancellationToken.None));
    }
}
