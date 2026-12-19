namespace WinSteady.Core;

public record Session(int Id, string Identity, bool Active, bool Locked, TimeSpan? Idle, long InputStamp = 0);
public record RestartFacts(DateTimeOffset Now, DateTime Local, TimeSpan? Uptime, bool? PowerRequest,
    Safety Safety, IReadOnlyList<Session>? Users, string Boot);
public record Consent(Guid Operation, int SessionId, string Identity, DateTimeOffset Expires, string Boot, long InputStamp = 0);
public interface IRestartSystem
{
    RestartFacts Read();
    IReadOnlyList<Session>? Sample() => Read().Users;
    Consent? Ask(Session user, Guid id, string boot);
    string DeclinedReason => "Cancelled, postponed or unanswered";
    bool RequestNonForcedRestart();
}
public static class Restarts
{
    public static Decision Evaluate(Settings c, RestartFacts f, Guid operation, IReadOnlyList<Consent> permissions)
    {
        c.Validate();
        if (c.PausedUntil is { } paused && paused > DateTimeOffset.UtcNow) return new(Permit.Defer, "Paused");
        if (c.RestartDays == 0 || f.Uptime == null || f.Uptime < TimeSpan.FromDays(c.RestartDays) || f.Boot.Length == 0)
            return new(Permit.Defer, "Disabled, not due or full boot unconfirmed");
        if (!TimeOnly.FromDateTime(f.Local).IsBetween(c.WindowStart!.Value, c.WindowEnd!.Value))
            return new(Permit.Defer, "Outside preferred restart window");
        var s = f.Safety;
        if (!s.StorageKnown || s.CriticalDisk || s.HardwareRisk || s.OperationActive || s.Servicing != false || s.OnAc != true ||
           s.Reboot == null || s.OfflineRepair || s.SpaceOk != true || s.Managed || f.PowerRequest != false || s.LoadOk != true || f.Users == null)
            return new(Permit.Defer, "Unsafe or unknown machine or session state");
        if (operation == Guid.Empty || f.Users.Select(u => u.Id).Distinct().Count() != f.Users.Count ||
            permissions.Where(p => p.Operation == operation).GroupBy(p => p.SessionId).Any(g => g.Count() > 1))
            return new(Permit.Defer, "Invalid operation or duplicate session");
        bool missing = false;
        foreach (var user in f.Users)
        {
            var consent = permissions.FirstOrDefault(p => p.Operation == operation && p.SessionId == user.Id &&
                p.Identity == user.Identity && p.Boot == f.Boot && p.Expires > f.Now);
            if (user.Id <= 0 || string.IsNullOrWhiteSpace(user.Identity) || user.Locked || !user.Active ||
                user.Idle == null || user.Idle < TimeSpan.Zero || user.InputStamp < 0 ||
                (consent != null && user.InputStamp != consent.InputStamp) ||
                ((consent == null || consent.InputStamp == 0) && user.Idle < TimeSpan.FromMinutes(c.IdleMinutes)))
                return new(Permit.Defer, "A session is locked, disconnected, active or unverified");
            missing |= consent == null;
        }
        if (missing) return new(Permit.Approval, "Each session must approve this particular restart");
        return new(Permit.Allow, "Eligible under the selected policy");
    }
    public static async Task<Decision> Run(Settings c, IRestartSystem system, TimeProvider time, CancellationToken cancel)
    {
        Guid op = Guid.NewGuid();
        cancel.ThrowIfCancellationRequested();
        var initial = system.Read();
        bool SameUsers(IReadOnlyList<Session>? current) => current != null && initial.Users != null &&
            current.Count == initial.Users.Count && current.All(u => initial.Users.Any(x => x.Id == u.Id && x.Identity == u.Identity));
        List<Consent> approvals = [];
        var decision = Evaluate(c, initial, op, approvals);
        if (decision.Permit == Permit.Approval)
        {
            foreach (var user in initial.Users!)
            {
                cancel.ThrowIfCancellationRequested();
                var sample = system.Sample();
                if (sample == null || !SameUsers(sample) || Evaluate(c, initial with { Users = sample, Now = time.GetUtcNow(), Local = time.GetLocalNow().DateTime }, op, approvals).Permit != Permit.Approval ||
                   !sample.Any(x => x.Id == user.Id && x.Identity == user.Identity && x.InputStamp == user.InputStamp))
                    return new(Permit.Defer, "Session activity before authorization");
                var response = system.Ask(user, op, initial.Boot);
                if (response == null) return new(Permit.Defer, system.DeclinedReason);
                if (response.Operation != op || response.Boot != initial.Boot || response.SessionId != user.Id || response.Identity != user.Identity ||
                   response.Expires <= time.GetUtcNow() || response.Expires > time.GetUtcNow().AddMinutes(c.CountdownMinutes + 1))
                    return new(Permit.Defer, "Invalid restart authorization");
                approvals.Add(response);
            }
        }
        else if (decision.Permit != Permit.Allow) return decision;
        long start = time.GetTimestamp();
        while (time.GetElapsedTime(start) < TimeSpan.FromMinutes(c.CountdownMinutes))
        {
            cancel.ThrowIfCancellationRequested();
            var users = system.Sample();
            if (!SameUsers(users) ||
                Evaluate(c, initial with { Users = users, Now = time.GetUtcNow(), Local = time.GetLocalNow().DateTime }, op, approvals).Permit != Permit.Allow)
                return new(Permit.Defer, "Activity, changed session, expired authorization or closed window");
            await Task.Delay(TimeSpan.FromSeconds(2), time, cancel).ConfigureAwait(false);
        }
        {
            var next = system.Read();
            if (next.Boot != initial.Boot || !SameUsers(next.Users))
                return new(Permit.Defer, "Session or boot changed");
            decision = Evaluate(c, next, op, approvals);
            if (decision.Permit != Permit.Allow) return new(Permit.Defer, decision.Reason);
            var last = system.Sample();
            if (!SameUsers(last) || Evaluate(c, next with { Users = last, Now = time.GetUtcNow(), Local = time.GetLocalNow().DateTime }, op, approvals).Permit != Permit.Allow)
                return new(Permit.Defer, "Activity or session change during final check.");

        }
        cancel.ThrowIfCancellationRequested();
        return system.RequestNonForcedRestart() ? new(Permit.Allow, "Request accepted. Awaiting a verified full boot.")
            : new(Permit.Defer, "Windows declined the restart");
    }
}
public record SettingChange(string Name, string Identity, string Before, string Applied)
{
    // A choice made in WinSteady that something else has since changed, on the same target.
    public bool Drifted(string current, string target) => current != Applied && target == Identity && Before != Applied;
    public bool CanRestore(string current, string target) =>
        Name is "HibernateAC" or "HibernateDC" or "HibernateType" or "FastStartup" or "Trim" &&
        current == Applied && target == Identity && Before != Applied;
}
