using WinSteady.Core;
using WinSteady.Windows;
namespace WinSteady.Tests;

public class RestartTests
{
    static readonly Settings Cfg = new() { RestartDays = 7, WindowStart = new(23, 0), WindowEnd = new(2, 0), IdleMinutes = 30, CountdownMinutes = 5 };
    static readonly RestartFacts F = new(DateTimeOffset.UtcNow, DateTime.Today, TimeSpan.FromDays(9), false,
        new(true, false, true, false, false, true, false, false), [], "boot");
    static Permit Decide(RestartFacts f) => Restarts.Evaluate(Cfg, f, Guid.NewGuid(), []).Permit;
    [Fact]
    public void Guards()
    {
        Assert.Equal(Permit.Allow, Decide(F));
        Assert.Equal(Permit.Defer, Decide(F with { Users = null }));
        Assert.Equal(Permit.Defer, Decide(F with { PowerRequest = true }));
        Assert.Equal(Permit.Defer, Decide(F with { Uptime = null }));
        Assert.Equal(Permit.Defer, Restarts.Evaluate(new(), F, Guid.NewGuid(), []).Permit);
    }
    [Theory]
    [InlineData(true, false, 0)]
    [InlineData(false, false, 90)]
    [InlineData(true, true, 90)]
    public void UnsafeSession(bool active, bool locked, int minutes) =>
        Assert.Equal(Permit.Defer, Decide(F with { Users = [new(3, "remote", active, locked, TimeSpan.FromMinutes(minutes))] }));
    [Fact]
    public void ReplayAndMultiUser()
    {
        var op = Guid.NewGuid();
        Session user = new(3, "a", true, false, TimeSpan.FromHours(1));
        var one = F with { Users = [user] };
        Consent ok = new(op, 3, "a", F.Now.AddMinutes(10), F.Boot);
        Assert.Equal(Permit.Allow, Restarts.Evaluate(Cfg, one, op, [ok]).Permit);
        Assert.Equal(Permit.Approval, Restarts.Evaluate(Cfg, one, Guid.NewGuid(), [ok]).Permit);
        Assert.Equal(Permit.Approval, Restarts.Evaluate(Cfg, one with { Users = [user, user with { Id = 6 }] }, op, [ok]).Permit);
    }
    [Fact]
    public void AnyUnsafeSessionOrChangedInputDefersBeforeRequest()
    {
        var op = Guid.NewGuid();
        Session user = new(4, "identity", true, false, TimeSpan.FromHours(2), 12);
        Consent approval = new(op, 4, user.Identity, F.Now.AddMinutes(2), F.Boot, 12);
        var f = F with { Users = [user] };
        Assert.Equal(Permit.Allow, Restarts.Evaluate(Cfg, f, op, [approval]).Permit);
        Assert.Equal(Permit.Defer, Restarts.Evaluate(Cfg, f with { Users = [user with { InputStamp = 13 }] }, op, [approval]).Permit);
        Assert.Equal(Permit.Defer, Decide(f with { Users = [user, user] }));
        Assert.Equal(Permit.Defer, Decide(f with { Users = [user, user with { Id = 5, Locked = true }] }));
        Assert.Equal(Permit.Defer, Decide(f with { Safety = F.Safety with { HardwareRisk = true } }));
        Assert.Equal(Permit.Defer, Decide(f with { Safety = F.Safety with { Reboot = null } }));
    }
    [Fact]
    public void FlushingCannotBeDisabled()
    {
        Assert.False(new SettingChange("BufferFlushing", "disk", "off", "on").CanRestore("on", "disk"));
        Assert.False(new SettingChange("HibernateAC", "plan", "30", "45").CanRestore("60", "plan"));
    }

    [Fact]
    public void UnknownSessionAndUncorroboratedBootStayBlocked()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.True(Sessions.IsEmptySession(true, 0, true));
        Assert.False(Sessions.IsEmptySession(true, 0, false));
        Assert.False(Sessions.IsEmptySession(true, 1, true));
        Assert.False(Sessions.IsEmptySession(false, 0, true));
        Assert.Null(Sessions.CorroborateBoot(now, now.AddMinutes(1), TimeSpan.Zero));
        Assert.Null(Sessions.CorroborateBoot(now, now.AddHours(-2), TimeSpan.FromMinutes(30)));
        Assert.Equal(TimeSpan.FromHours(2), Sessions.CorroborateBoot(now, now.AddHours(-2), TimeSpan.FromHours(2)));
    }

    [Fact]
    public void RestartRecoveryRequiresMatchingRequestAndLaterFullBoot()
    {
        var now = DateTimeOffset.UtcNow;
        var receipt = new Sessions.RestartReceipt(now, new(Permit.Allow, "requested"), "previous", "request-id");
        Assert.True(Sessions.MatchesRestartReceipt(receipt, "new", now.AddMinutes(2), now.AddSeconds(1), ["request-id"]));
        Assert.False(Sessions.MatchesRestartReceipt(receipt, "previous", now.AddMinutes(2), now.AddSeconds(1), ["request-id"]));
        Assert.False(Sessions.MatchesRestartReceipt(receipt, "new", now.AddMinutes(2), now.AddSeconds(1), ["unrelated"]));
        Assert.False(Sessions.MatchesRestartReceipt(receipt, "new", now.AddMinutes(2), now.AddSeconds(-1), ["request-id"]));
        Assert.False(Sessions.MatchesRestartReceipt(receipt, "new", now.AddMinutes(2), now.AddMinutes(3), ["request-id"]));
    }
}
