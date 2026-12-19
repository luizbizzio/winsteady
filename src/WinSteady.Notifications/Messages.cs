using System.Runtime.InteropServices;
using WinSteady.Core;

namespace WinSteady.Notifications;

public static partial class Messages
{
    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSSendMessageW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int Send(nint server, int id, string title, int titleLength, string body, int bytes,
        uint style, int timeout, out int answer, int wait);
    public static bool Due(History h, string key, DateTimeOffset now, bool critical) =>
        !h.Notices.TryGetValue(key, out var last) || now - last >= TimeSpan.FromHours(critical ? 6 : 24);
    public static bool Warn(int session, bool critical)
    {
        string body = critical ? "Critical health alert. Back up your data now. Open WinSteady for details." :
            "WinSteady needs attention. View local maintenance history.";
        return session > 0 && Send(0, session, "WinSteady", 18, body, body.Length * 2, 0x30, 60, out _, 0) != 0;
    }
    public static bool ReportCompletion(int session)
    {
        const string body = "WinSteady recorded verified scheduled maintenance results. Open WinSteady to see completed and deferred work.";
        return session > 0 && Send(0, session, "WinSteady", 18, body, body.Length * 2, 0x40, 60, out _, 0) != 0;
    }
    public enum Answer { Cancel, Postpone, Approve, Unanswered }
    public static Answer Approve(int session, int minutes)
    {
        string body = $"Save your work. Restart Windows after {minutes} minutes? Select No to postpone or Cancel to stop for today. Any new activity after approval cancels the countdown.";
        if (session <= 0 || Send(0, session, "WinSteady", 18, body, body.Length * 2, 0x133, 60, out int response, 1) == 0) return Answer.Unanswered;
        return response switch { 6 => Answer.Approve, 7 => Answer.Postpone, 2 => Answer.Cancel, _ => Answer.Unanswered };
    }
}
