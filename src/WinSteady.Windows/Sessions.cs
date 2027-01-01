using System.Runtime.InteropServices;
using System.Diagnostics.Eventing.Reader;
using System.Xml.Linq;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using WinSteady.Core;
using WinSteady.Notifications;

namespace WinSteady.Windows;

internal sealed partial class Sessions(Settings config, History? state = null, SecureStore? restartStore = null) : IRestartSystem
{
    internal sealed record RestartReceipt(DateTimeOffset Time,
        [property: System.Text.Json.Serialization.JsonPropertyName("result")] Decision Decision,
        string? PriorBoot = null, string? Marker = null, string? ObservedBoot = null);
    internal const string ReceiptFile = "restart-request.json";
    internal const string VerifiedReceiptFile = "restart-verified.json";
    [StructLayout(LayoutKind.Sequential)] struct Entry { internal int Id; internal nint Name; internal int State; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    unsafe struct Details
    {
        internal uint Id, State, Lock;
        internal fixed char Station[33];
        internal fixed char User[21];
        internal fixed char Domain[18];
        internal long Logon, Connect, Disconnect, LastInput, Current;
        internal fixed uint Counts[6];
    }
    [StructLayout(LayoutKind.Sequential)] struct Extended { internal uint Level; internal Details Data; }
    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSEnumerateSessionsW")]
    private static partial int Enumerate(nint server, int reserved, int version, out nint items, out int count);
    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW")]
    private static partial int Query(nint server, int id, int type, out nint data, out int size);
    [LibraryImport("wtsapi32.dll")]
    private static partial void WTSFreeMemory(nint address);
    [LibraryImport("advapi32.dll", EntryPoint = "InitiateSystemShutdownExW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial int Restart(nint machine, string message, uint timeout, int force, int reboot, uint reason);
    [StructLayout(LayoutKind.Sequential)] struct PrivilegeId { internal uint Low; internal int High; }
    [StructLayout(LayoutKind.Sequential)] struct Privilege { internal uint Count; internal PrivilegeId Id; internal uint Attributes; }
    [LibraryImport("advapi32.dll", EntryPoint = "LookupPrivilegeValueW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial int LookupPrivilege(nint system, string name, out PrivilegeId id);
    [LibraryImport("advapi32.dll", EntryPoint = "AdjustTokenPrivileges", SetLastError = true)]
    private static unsafe partial int AdjustPrivilege(SafeAccessTokenHandle token, int disableAll, in Privilege change,
        uint capacity, Privilege* previous, uint* returned);

    internal static bool IsEmptySession(bool extendedNameEmpty, long logon, bool nameQueryVerifiedEmpty) =>
        extendedNameEmpty && logon == 0 && nameQueryVerifiedEmpty;

    static bool ConfirmNoUser(int id)
    {
        const int WtsUserName = 5;
        if (Query(0, id, WtsUserName, out var name, out var bytes) == 0) return false;
        try { return bytes >= sizeof(char) && name != 0 && Marshal.ReadInt16(name) == 0; }
        finally { WTSFreeMemory(name); }
    }
    internal static unsafe IReadOnlyList<Session>? Users()
    {
        if (Enumerate(0, 0, 1, out var items, out var count) == 0) return null;
        List<Session> users = [];
        try
        {
            if (count is < 1 or > 1024) return null;
            for (int j = 0; j < count; j++)
            {
                var e = Marshal.PtrToStructure<Entry>(items + Marshal.SizeOf<Entry>() * j);
                if (e.Id == 0 || e.State == 6) continue; // services or listener
                const int WtsSessionInfoEx = 25;
                if (Query(0, e.Id, WtsSessionInfoEx, out var buf, out var size) == 0) return null;
                try
                {
                    if (size < Marshal.SizeOf<Extended>()) return null;
                    var ex = Marshal.PtrToStructure<Extended>(buf);
                    var d = ex.Data;
                    if (ex.Level != 1 || d.Id != e.Id) return null;
                    if (d.User[0] == '\0' && d.Logon == 0 && IsEmptySession(true, d.Logon, ConfirmNoUser(e.Id))) continue;
                    if (d.Lock > 1 || d.Logon <= 0 || d.User[0] == '\0') return null;
                    TimeSpan? idle = d.LastInput <= 0 || d.Current < d.LastInput ? null : TimeSpan.FromTicks(d.Current - d.LastInput);
                    users.Add(new(e.Id, Queries.Hash($"{d.Id}-{d.Logon}"), e.State == 0 && d.State == 0, d.Lock == 0, idle, d.LastInput));
                }
                finally { WTSFreeMemory(buf); }
            }
            return users;
        }
        finally { WTSFreeMemory(items); }
    }
    internal static bool ShouldNotifyCompletion(Settings cfg, IReadOnlyList<Result> results) => cfg.NotifySuccess &&
        results.Any(r => r.Success && !r.Reboot) &&
        !results.Any(r => r.Reboot || r.Status is Outcome.Failed or Outcome.Interrupted or Outcome.PendingRestart or Outcome.Inconclusive or Outcome.Running or Outcome.Cancelled);

    internal static void Notify(Inventory i, History h, Settings cfg, IReadOnlyList<Result> results)
    {
        var safety = i.For(new(Job.Cleanup), cfg, i.Captured);
        var kind = NoticeKind(safety.CriticalDisk || safety.HardwareRisk, i.Checks, cfg, results);
        if (kind == null) return;
        foreach (var user in Users() ?? [])
        {
            if (user.Locked || !user.Active) continue;
            string key = kind + user.Identity;
            bool critical = kind == "storage-";
            if (Messages.Due(h, key, i.Captured, critical) && (critical ? Messages.Warn(user.Id) : Messages.ReportCompletion(user.Id)))
                h.Notices[key] = i.Captured;
        }
    }
    // The message is a window that can take focus from a full-screen game and says to back up now, so only a finding that
    // risks data opens it: a failing disk Windows runs from, or a fatal hardware error near a crash. Low free space, a full
    // USB stick or a worn battery show on the tray icon and in the window instead.
    internal static string? NoticeKind(bool dataRisk, IEnumerable<Evidence> checks, Settings cfg, IReadOnlyList<Result> results) =>
        dataRisk ? "storage-" :
        !checks.Any(e => e.Health is Health.Warning or Health.Critical) && ShouldNotifyCompletion(cfg, results) ? "completion-" : null;
    internal static (string Id, TimeSpan? Elapsed) Boot(DateTimeOffset now)
    {
        using var r = new EventLogReader(new EventLogQuery("System", PathType.LogName,
            "*[System[Provider[@Name='Microsoft-Windows-Kernel-Boot'] and EventID=27]]")
        { ReverseDirection = true });
        for (int j = 0; j < 256; j++)
        {
            using var e = r.ReadEvent();
            if (e == null) break;
            var t = XDocument.Parse(e.ToXml()).Descendants().FirstOrDefault(n => n.Attribute("Name")?.Value == "BootType")?.Value;
            if (t is "1" or "2") continue;
            if (t != "0" || e.TimeCreated == null) break;
            var elapsed = CorroborateBoot(now, e.TimeCreated.Value.ToUniversalTime(), TimeSpan.FromMilliseconds(Environment.TickCount64));
            if (elapsed == null || e.RecordId == null) break;
            return ($"{e.RecordId}/{e.TimeCreated.Value.ToUniversalTime().Ticks}", elapsed);
        }
        return ("", null);
    }
    internal static TimeSpan? CorroborateBoot(DateTimeOffset now, DateTimeOffset eventTime, TimeSpan uptime)
    {
        var elapsed = now - eventTime;
        if (elapsed < TimeSpan.Zero || uptime < TimeSpan.Zero || (elapsed - uptime).Duration() > TimeSpan.FromMinutes(10)) return null;
        return elapsed;
    }
    internal static bool? PowerRequest(Output response)
    {
        if (response.Exit != 0 || !response.Complete) return null;
        var lines = response.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        // Windows writes this list in its own language ("None." can be "Nenhum."), so it is read by its shape: six
        // headings in a fixed order, each followed by one line saying there is nothing, or by requests that each start
        // with their kind in brackets.
        string[] fields = ["DISPLAY:", "SYSTEM:", "AWAYMODE:", "EXECUTION:", "PERFBOOST:", "ACTIVELOCKSCREEN:"];
        bool Heading(string line) => !line.StartsWith('[') && (line.EndsWith(':') || line.EndsWith('\uFF1A'));
        int at = 0, sections = 0;
        bool busy = false;
        while (at < lines.Length)
        {
            if (!Heading(lines[at])) return null;
            // A known English heading must be in its place, so a list out of order is not trusted.
            if (fields.Contains(lines[at], StringComparer.OrdinalIgnoreCase) &&
                (sections >= fields.Length || !lines[at].Equals(fields[sections], StringComparison.OrdinalIgnoreCase)))
                return null;
            at++; sections++;
            int start = at;
            while (at < lines.Length && !Heading(lines[at])) at++;
            var content = lines[start..at];
            if (content.Length == 0) return null;
            if (!content[0].StartsWith('['))
            {
                if (content.Length != 1) return null;
                continue;
            }
            // A driver request (an audio stream held open by a voice or game app, a legacy kernel caller) can stay
            // open all day, so it would hold an automatic restart for good. Requests from programs and services count.
            busy |= content.Any(l => l.StartsWith('[') && !l.StartsWith("[DRIVER]", StringComparison.OrdinalIgnoreCase));
        }
        return sections == fields.Length ? busy : null;
    }

    public RestartFacts Read()
    {
        var now = DateTimeOffset.UtcNow;
        var boot = Boot(now);
        var requests = Native.Run(Tool.Powercfg, "/requests");
        bool? busy = PowerRequest(requests);
        var inventory = new Probe(config).Capture();
        if (state != null)
        {
            inventory.Compare(state);
            inventory.HasOfflineEvidence |= state.Offline.Count > 0;
            inventory.ExternalWork |= state.Jobs.Values.Any(x => x.Last?.Status == Outcome.Interrupted);
        }
        var safety = inventory.For(new(Job.Restart), config, DateTimeOffset.UtcNow);
        now = DateTimeOffset.UtcNow;
        var uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
        var elapsed = boot.Elapsed > uptime ? uptime : boot.Elapsed;
        return new(now, now.LocalDateTime, elapsed, busy, safety, Users(), boot.Id);
    }
    public IReadOnlyList<Session>? Sample() => Users();
    public string DeclinedReason { get; private set; } = "Unanswered or session changed";
    public bool CancelToday { get; private set; }
#if WINSTEADY_VALIDATED_RESTART
    RestartReceipt? submitted;
#endif
    public Consent? Ask(Session user, Guid id, string boot)
    {
        var answer = Messages.Approve(user.Id, config.CountdownMinutes);
        if (answer != Messages.Answer.Approve)
        {
            CancelToday = answer == Messages.Answer.Cancel;
            DeclinedReason = answer.ToString();
            return null;
        }
        var current = Users()?.SingleOrDefault(x => x.Id == user.Id && x.Identity == user.Identity);
        if (current is not { Active: true, Locked: false, InputStamp: > 0 } || current.InputStamp <= user.InputStamp ||
            current.Idle == null || current.Idle > TimeSpan.FromSeconds(2)) return null;
        return new(id, user.Id, user.Identity, DateTimeOffset.UtcNow.AddMinutes(config.CountdownMinutes + 1), boot, current.InputStamp);
    }
    public bool RequestNonForcedRestart()
    {
        if (restartStore == null) return false;
#if WINSTEADY_VALIDATED_RESTART
        // The scheduled dispatcher has already verified the full payload and acquired the lock.
        var now = DateTimeOffset.UtcNow;
        var boot = Boot(now);
        if (!Install.Installed || boot.Elapsed == null) return false;
        var marker = $"WinSteady authorized restart {Guid.NewGuid():D}";
        var intent = new RestartReceipt(now, new(Permit.Defer, "Authorized restart awaiting Windows confirmation"), boot.Id, marker);
        return WithShutdownPrivilege(() =>
        {
            restartStore.Put(ReceiptFile, intent);
            if (Restart(0, marker, 0, 0, 1, 0x80020001) == 0) return false;
            submitted = intent;
            return true;
        });
#else
        return false;
#endif
    }

    // The person asked for it, so no schedule or idle rules apply. Programs are never forced to close.
    internal static bool RestartByRequest()
    {
#if WINSTEADY_VALIDATED_RESTART
        Install.Check();
        return WithShutdownPrivilege(() => Restart(0, "WinSteady restart requested by the user", 0, 0, 1, 0x80000000) != 0, requireSystem: false);
#else
        return false;
#endif
    }

    internal static bool VerifyShutdownPrivilege()
    {
#if WINSTEADY_VALIDATED_RESTART
        Install.Check(system: true);
        return WithShutdownPrivilege(() => true);
#else
        return false;
#endif
    }

    static unsafe bool WithShutdownPrivilege(Func<bool> operation, bool requireSystem = true)
    {
        using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query | TokenAccessLevels.AdjustPrivileges);
        if (requireSystem && !identity.IsSystem || LookupPrivilege(0, "SeShutdownPrivilege", out var privilegeId) == 0) return false;
        var enabled = new Privilege { Count = 1, Id = privilegeId, Attributes = 2 };
        Privilege previous;
        uint returned;
        var token = identity.AccessToken;
        int adjusted = AdjustPrivilege(token, 0, enabled, (uint)sizeof(Privilege), &previous, &returned);
        if (adjusted == 0 || Marshal.GetLastPInvokeError() != 0) return false;
        try { return operation(); }
        finally
        {
            if (previous.Count != 0 && (AdjustPrivilege(token, 0, previous, 0, null, null) == 0 || Marshal.GetLastPInvokeError() != 0))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    internal static bool MatchesRestartReceipt(RestartReceipt receipt, string boot, DateTimeOffset bootAt,
        DateTimeOffset eventAt, IEnumerable<string> values) => receipt.PriorBoot is { Length: > 0 } &&
        receipt.Marker is { Length: > 0 } && boot.Length > 0 && boot != receipt.PriorBoot &&
        eventAt >= receipt.Time && eventAt < bootAt && values.Contains(receipt.Marker, StringComparer.Ordinal);

    // A requested restart is waited for a week. Its event can be gone (a cleaner that empties the Windows logs) or the person
    // kept the PC on, and scheduled restarts would otherwise never come back. Every other rule still applies.
    internal static bool Awaited(RestartReceipt receipt, DateTimeOffset now) => (now - receipt.Time).Duration() < TimeSpan.FromDays(7);

    static string? VerifiedRestartBoot(RestartReceipt receipt, DateTimeOffset now)
    {
        var boot = Boot(now);
        if (boot.Elapsed is not { } elapsed || boot.Id == receipt.PriorBoot || now - elapsed <= receipt.Time) return null;
        using var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName,
            "*[System[Provider[@Name='User32'] and EventID=1074]]") { ReverseDirection = true });
        for (int i = 0; i < 32; i++)
        {
            using var item = reader.ReadEvent();
            if (item?.TimeCreated is not { } time || time.ToUniversalTime() < receipt.Time) return null;
            var data = XDocument.Parse(item.ToXml()).Descendants().Where(n => n.Name.LocalName == "Data").Select(n => n.Value);
            if (MatchesRestartReceipt(receipt, boot.Id, now - elapsed, time.ToUniversalTime(), data)) return boot.Id;
        }
        return null;
    }

    public static Decision EvaluateScheduled()
    {
        var store = Install.OpenStore(system: true);
        using var guard = store.Acquire();
        var c = store.Read<Settings>("settings.json");
        c.Validate(); var history = store.Load();
        if (!Install.Synchronized(store, c))
        {
            Install.StartApply();
            return new(Permit.Defer, "Schedule verification pending.");
        }
#if WINSTEADY_VALIDATED_RESTART
        var now=DateTimeOffset.UtcNow;
        if (File.Exists(Path.Combine(Install.Private, ReceiptFile)))
        {
            var receipt = store.Read<RestartReceipt>(ReceiptFile);
            if (receipt.PriorBoot != null && receipt.ObservedBoot == null)
            {
                var observed = VerifiedRestartBoot(receipt, now);
                if (observed == null && Awaited(receipt, now)) return new(Permit.Defer, "Previous restart requires a verified full boot and matching Windows request event.");
                if (observed != null)
                {
                    var recovered = new Decision(Permit.Defer, "Verified Windows restart and full boot. A new restart is not due.");
                    var verified = receipt with { Decision = recovered, ObservedBoot = observed };
                    store.Put(VerifiedReceiptFile, verified);
                    store.Put(ReceiptFile, verified);
                    return recovered;
                }
            }
        }
        if(history.Notices.TryGetValue("restart-cancel",out var prior) && Calendar.Day(prior,TimeZoneInfo.Local)>=Calendar.Day(now,TimeZoneInfo.Local))
            return new(Permit.Defer,"Cancelled for today.");
        if(history.Notices.TryGetValue("restart-postpone",out prior) && now-prior<TimeSpan.FromHours(2))
            return new(Permit.Defer,"Postponed.");
        var sessions=new Sessions(c,history,store);
        var result=Restarts.Run(c,sessions,TimeProvider.System,CancellationToken.None).GetAwaiter().GetResult();
        if(sessions.CancelToday || result.Reason==Messages.Answer.Postpone.ToString()){
            history.Notices[sessions.CancelToday?"restart-cancel":"restart-postpone"]=DateTimeOffset.UtcNow;
            store.Put("history.json",history);
        }
        if (sessions.submitted is { } submission) store.Put(ReceiptFile, submission with { Decision = result });
        else store.Put(ReceiptFile, new RestartReceipt(DateTimeOffset.UtcNow, result));
        return result;
#else
        return new(Permit.Defer, "Restart disabled pending live authorization, blocker and session validation.");
#endif
    }
}
