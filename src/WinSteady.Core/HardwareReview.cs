using System.Text.RegularExpressions;
namespace WinSteady.Core;

// A fatal hardware error keeps WinSteady red and holds heavy maintenance for 30 days. An administrator who has looked
// into it can mark those exact records as reviewed: they stay listed as history, stop counting as critical, and
// maintenance runs again. A record that was not reviewed, such as a new error, still counts.
public static class HardwareReview
{
    public const string File = "hardware-reviewed.json";
    public const string Note = "Reviewed by an administrator. A new hardware error shows again.";

    static readonly Regex Record = new(@"\brecord (\d+)\b", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public static bool Reviewable(Evidence e) => e.Module == "Hardware" && e.Health == Health.Critical && Record.IsMatch(e.Detail);

    // The event log, record number and time together name one event, even after the log wraps.
    public static string Key(Evidence e) => string.Join("|", e.Source, Record.Match(e.Detail).Groups[1].Value, e.Observed.UtcTicks);

    public static Evidence Apply(Evidence e, IReadOnlySet<string> reviewed) =>
        Reviewable(e) && reviewed.Contains(Key(e)) ? e with { Health = Health.NotApplicable, Recommendation = Note } : e;

    public static List<Evidence> Apply(IEnumerable<Evidence> checks, IReadOnlySet<string> reviewed) =>
        reviewed.Count == 0 ? [.. checks] : [.. checks.Select(e => Apply(e, reviewed))];
}
