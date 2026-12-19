using WinSteady.Core;
using WinSteady.Windows;
namespace WinSteady.Tests;

public class AuthorizationReview
{
    [Fact]
    public void StreamBoundary()
    {
        byte[] buffer = new byte[40];
        buffer[4] = 14;
        System.Text.Encoding.Unicode.GetBytes("::$DATA").CopyTo(buffer, 24);
        Assert.True(Cleanup.SingleStream(buffer));
        buffer[0] = 40;
        Assert.False(Cleanup.SingleStream(buffer));
        buffer[0] = 0;
        buffer[26] = 64;
        Assert.False(Cleanup.SingleStream(buffer));
        Assert.False(Cleanup.SingleStream(buffer.AsSpan(0, 30)));
    }
    sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 1, 1, 1, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public override long TimestampFrequency => 1;
        long seconds;
        public override long GetTimestamp() => seconds += 61;
    }
    sealed class Machine(Clock clock, string transition) : IRestartSystem
    {
        readonly Session user = new(1, "a", true, false, TimeSpan.FromHours(2), 99);
        int reads;
        public int Calls;
        public RestartFacts Read()
        {
            reads++;
            return new(clock.GetUtcNow(), clock.GetLocalNow().DateTime, TimeSpan.FromDays(9), false,
                new(true, false, true, reads > 1 && transition == "servicing", false, true, false, false),
                [user], reads > 1 && transition == "boot" ? "other" : "current");
        }
        public Consent? Ask(Session s, Guid operation, string boot) => new(operation, s.Id, s.Identity,
            clock.GetUtcNow().AddSeconds(transition == "expired" ? -1 : 90), boot, s.InputStamp);
        public IReadOnlyList<Session>? Sample() => transition switch
        {
            "arrival" when reads > 1 => [user, user with { Id = 2 }],
            "input" when reads > 1 => [user with { InputStamp = 100 }],
            "locked" when reads > 1 => [user with { Locked = true }],
            "unknown" when reads > 1 => null,
            _ => [user]
        };
        public bool RequestNonForcedRestart() { Calls++; return true; }
    }
    [Theory]
    [InlineData("stable", 1)]
    [InlineData("arrival", 0)]
    [InlineData("locked", 0)]
    [InlineData("unknown", 0)]
    [InlineData("input", 0)]
    [InlineData("boot", 0)]
    [InlineData("servicing", 0)]
    [InlineData("expired", 0)]
    public async Task LastCheck(string transition, int expected)
    {
        Clock clock = new(); Machine machine = new(clock, transition);
        Settings cfg = new() { RestartDays = 7, WindowStart = new(23, 0), WindowEnd = new(3, 0), CountdownMinutes = 1 };
        var result = await Restarts.Run(cfg, machine, clock, CancellationToken.None);
        Assert.Equal(expected, machine.Calls);
        Assert.Equal(expected == 1 ? Permit.Allow : Permit.Defer, result.Permit);
    }
}
