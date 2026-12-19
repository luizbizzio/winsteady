using System.Xml.Linq;
using WinSteady.Core;
namespace WinSteady.Windows;

public static class Tasks
{
    public const string Folder = @"\WinSteady";
    public static string Definition(string exe, bool restart, TimeOnly time)
    {
        if (!Path.IsPathFullyQualified(exe) || !Path.GetFileName(exe).Equals("WinSteady.Cli.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        XElement E(string n, params object[] c) => new(ns + n, c);
        var task = E("Task", new XAttribute("version", "1.4"),
            E("RegistrationInfo", E("Author", "WinSteady"), E("Description", "WinSteady scheduled machine operation")),
            E("Triggers", E("CalendarTrigger", E("Repetition", E("Interval", "PT2H"), E("Duration", restart ? "PT8H" : "PT22H"), E("StopAtDurationEnd", false)),
                E("StartBoundary", "2024-01-01T" + time.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)),
                E("ScheduleByDay", E("DaysInterval", 1)))),
            E("Principals", E("Principal", new XAttribute("id", "System"), E("UserId", "S-1-5-18"), E("RunLevel", "HighestAvailable"))),
            E("Settings", E("MultipleInstancesPolicy", "IgnoreNew"), E("DisallowStartIfOnBatteries", false),
                E("StopIfGoingOnBatteries", false), E("AllowHardTerminate", false), E("StartWhenAvailable", true),
                E("WakeToRun", false), E("ExecutionTimeLimit", "PT0S"), E("Priority", 7)),
            E("Actions", new XAttribute("Context", "System"), E("Exec", E("Command", exe),
                E("Arguments", restart ? "worker restart" : "worker maintenance"), E("WorkingDirectory", Path.GetDirectoryName(exe)!))));
        return task.ToString();
    }
    // Maintenance tries every 2 hours all day, so a PC that is on only outside the chosen time, or that was blocked or on
    // battery when it started, still gets its run. The restart check keeps its 8-hour window.
    internal static bool Matches(string xml, TimeOnly expected, bool restart = false)
    {
        var task = XElement.Parse(xml);
        var ns = task.Name.Namespace;
        var triggers = task.Element(ns + "Triggers")?.Elements().ToArray();
        if (triggers is not [var trigger] || trigger.Name != ns + "CalendarTrigger" ||
            (bool?)trigger.Element(ns + "Enabled") == false || trigger.Element(ns + "EndBoundary") != null ||
            (int?)trigger.Element(ns + "ScheduleByDay")?.Element(ns + "DaysInterval") != 1) return false;
        var repeat = trigger.Element(ns + "Repetition");
        return (TimeSpan?)repeat?.Element(ns + "Interval") == TimeSpan.FromHours(2) &&
            (TimeSpan?)repeat?.Element(ns + "Duration") == TimeSpan.FromHours(restart ? 8 : 22) &&
            DateTime.TryParseExact((string?)trigger.Element(ns + "StartBoundary"), "yyyy-MM-dd'T'HH:mm:ss",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var start) &&
            TimeOnly.FromDateTime(start) == expected && start.Date <= DateTime.Today;
    }

    // Apply is started on demand and retried after transient failures.
    public static string ApplyDefinition(string exe)
    {
        var task = XElement.Parse(Definition(exe, false, new TimeOnly(6, 0)));
        var ns = task.Name.Namespace;
        task.Element(ns + "Triggers")!.RemoveNodes();
        task.Element(ns + "Actions")!.Element(ns + "Exec")!.Element(ns + "Arguments")!.Value = "worker apply";
        // Apply only makes quick changes. If it ever hangs, IgnoreNew would turn away every later switch, so Windows ends it.
        var settings = task.Element(ns + "Settings")!;
        settings.Element(ns + "AllowHardTerminate")!.Value = "true";
        settings.Element(ns + "ExecutionTimeLimit")!.Value = "PT10M";
        settings.Add(new XElement(ns + "RestartOnFailure", new XElement(ns + "Interval", "PT5M"), new XElement(ns + "Count", 3)));
        return task.ToString();
    }
}
