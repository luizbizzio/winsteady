using System.IO;
using WinSteady.Core;

namespace WinSteady.App;

// Warnings this account chose not to be told about again. Only what is displayed changes, and never for critical findings.
internal static class Dismissals
{
    static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinSteady", "dismissed.txt");

    static HashSet<string> Load()
    {
        try { return File.Exists(FilePath) ? File.ReadAllLines(FilePath).ToHashSet() : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    static void Save(IEnumerable<string> modules)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllLines(FilePath, modules);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // The same issue keeps its key across checks: when it was seen and the numbers in its text do not count.
    // A different module, drive, source, message or recommendation is a different warning and shows again.
    // "machine" and the published summary's "local" name no particular device, so they count as no target.
    internal static string Key(Evidence e) => Key(e, e.Target is "machine" or "local" ? "" : e.Target);

    static string Key(Evidence e, string target) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new[] { e.Module, target, e.Source, Shape(Issue(e)), Shape(e.Recommendation ?? "") }, Wire.Options)));

    // Defender's text ends with how old its definitions are, which changes every day. Only whether they are
    // out of date (more than 3 days) is part of the issue, so a dismissed "real-time protection is off" stays dismissed.
    static string Issue(Evidence e)
    {
        if (e.Module != "Defender") return e.Detail;
        int end = e.Detail.IndexOfAny(['.', '。', '։', '።', '۔']);
        if (end < 0) return e.Detail;
        var age = System.Text.RegularExpressions.Regex.Match(e.Detail[(end + 1)..], @"\d+", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        return e.Detail[..(end + 1)] + (age.Success && int.Parse(age.Value, System.Globalization.CultureInfo.InvariantCulture) > 3 ? " stale" : "");
    }

    internal const string Mark = "Dismissed";

    // A dismissed warning stays listed on its page but no longer counts: no amber headline, dot or tray badge.
    internal static Summary Quiet(Summary summary)
    {
        var hidden = Load();
        if (hidden.Count == 0) return summary;
        return summary with { Checks = summary.Checks.Select(e => Hidden(e, hidden)
            ? e with { Health = Health.NotApplicable, Recommendation = null, Metrics = new(e.Metrics ?? []) { [Mark] = 1 } } : e).ToList() };
    }

    static string Shape(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\d+(?:[.,]\d+)*", "#",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    internal static bool Hidden(Evidence e, HashSet<string> hidden) =>
        e.Health == Health.Warning && hidden.Contains(Key(e));

    internal static IEnumerable<Evidence> Visible(IEnumerable<Evidence> checks)
    {
        var hidden = Load();
        return checks.Where(e => !Hidden(e, hidden));
    }

    // The device-specific key, and the one the published summary (where every target reads "local") will show.
    internal static IEnumerable<string> Keys(Evidence e) => new[] { Key(e), Key(e, "") }.Distinct();

    internal static void Add(Evidence e)
    {
        if (e.Health == Health.Warning) Save(Load().Where(k => k.Length == 64).Concat(Keys(e)).Distinct().TakeLast(512));
    }

    internal static int Count(Summary? summary)
    {
        return summary?.Checks.Count(e => e.Metrics?.ContainsKey(Mark) == true) ?? 0;
    }

    internal static void Restore() => Save([]);
}
