using WinSteady.Core;
namespace WinSteady.Tests;

public class Foundation
{
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"Version\":2}")]
    [InlineData("{\"Version\":1,\"Version\":1}")]
    [InlineData("{\"Command\":\"anything\"}")]
    [InlineData("{\"TempDays\":1}")]
    [InlineData("{\"RestartDays\":7,\"WindowStart\":null}")]
    public void Rejects(string json) => Assert.ThrowsAny<Exception>(() => Wire.Read<Settings>(json).Validate());
    [Fact] public void ConfigRoundTrip() => Assert.Equal(new Settings(), Wire.Read<Settings>(Wire.Json(new Settings())));
    [Fact]
    public void JournalAndLock()
    {
        var dir = Directory.CreateTempSubdirectory("WinSteady-Test-");
        try
        {
            var store = new SecureStore(dir.FullName);
            using var guard = store.Acquire();
            Assert.Throws<IOException>(() => store.Acquire());
            store.Put("history.json", new History());
            Assert.Equal(1, store.Load().Version);
            store.Begin(new(new(Job.Sfc), Outcome.Running, Health.Unknown, ""));
            Assert.Throws<InvalidDataException>(() => store.Load());
            store.Commit(new History());
            Assert.Equal(1, store.Load().Version);
            Assert.Throws<InvalidDataException>(() => store.Put("../test.json", new History()));
            File.WriteAllText(Path.Combine(dir.FullName, "history.json"), "{");
            Assert.Throws<System.Text.Json.JsonException>(() => store.Load());
        }
        finally { dir.Delete(true); }
    }
    [Fact]
    public void CriticalOverridesApproval() =>
        Assert.Equal(Permit.Block, Policy.Decide(new(Job.Fix, "os", true, true), new(true, true, true, false, false, true, false, false)).Permit);
}
