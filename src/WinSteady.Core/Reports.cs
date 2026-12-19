using System.Net;
using System.Text;
namespace WinSteady.Core;

public record Summary(DateTimeOffset Created, List<Evidence> Checks, List<Result> History, DateTimeOffset? Next)
{
    public Settings? Preferences { get; init; }
    public List<Result>? Plan { get; init; }
    public DateTimeOffset? PlannedAt { get; init; }
    // A scan that found damage is settled once a later RestoreHealth repaired it. A summary published before
    // that rule existed still carries the old finding, so it is settled here too.
    public static Evidence Settled(Evidence x, IEnumerable<Evidence> records) =>
        x is { Module: "ScanHealth", Health: Health.Warning } && x.Detail.Contains(" · Repairable corruption · ", StringComparison.Ordinal) &&
        records.Any(y => y.Module == "RestoreHealth" && y.Health == Health.Healthy && y.Observed > x.Observed)
            ? x with { Health = Health.Healthy, Detail = x.Detail.Replace(" · Repairable corruption · ", " · Corruption was found, then repaired. · ", StringComparison.Ordinal) }
            : x;
    public Summary WithPublished(Summary? published)
    {
        var current = Checks.Where(x => x.Source != "Maintenance record").ToList();
        var records = (published ?? this).Checks.Where(x => x.Source == "Maintenance record").ToList();
        current.AddRange(records.Select(x => Settled(x, records)));
        // A normal window cannot read some things. What the last maintenance could read beats "unknown".
        // Only modules Windows refused to read: an "unknown" that was read stays, or old warnings would come back.
        // Some tools (REAgentC, the volume dirty flag, chkntfs, the System Restore volume list) only answer an administrator, without saying "access denied".
        static bool Refused(Evidence x) => x.Health == Health.Unknown &&
            (x.Detail.StartsWith("Access denied", StringComparison.Ordinal) || x.Module is "WinRE" or "Volume flags" or "Offline repair" or "System Protection");
        foreach (var module in current.GroupBy(x => x.Module).Where(g => g.All(x => x.Health == Health.Unknown) && g.Any(Refused)).Select(g => g.Key).ToArray())
            if (published?.Checks.Where(x => x.Module == module).ToArray() is { Length: > 0 } known && known.Any(x => x.Health != Health.Unknown))
            {
                current.RemoveAll(x => x.Module == module);
                current.AddRange(known);
            }
        // A refused query leaves its own entry beside the readings that did work.
        current.RemoveAll(x => x.Health == Health.Unknown && x.Detail.StartsWith("Access denied", StringComparison.Ordinal) &&
            current.Any(y => y.Module == x.Module && y.Health != Health.Unknown));
        if (published != null) current.AddRange(published.Checks.Where(x => x.Health == Health.Critical && x.Module == "Trend"));
        return this with
        {
            Checks = current,
            History = published?.History ?? History,
            Next = published?.Next,
            Preferences = published?.Preferences,
            Plan = published?.Plan,
            PlannedAt = published?.PlannedAt
        };
    }
    public string Overall(DateTimeOffset now)
    {
        if (Checks.Any(c => c.Health == Health.Critical)) return "Critical · back up important data";
        if (Checks.Any(c => c.Health == Health.Warning)) return "Attention recommended";
        if (Checks.Count == 0 || Created > now || now - Created > TimeSpan.FromHours(32) ||
            Checks.Any(c => c.Health is Health.Unknown or Health.Unsupported || c.Expired(now)))
            return "Incomplete or stale coverage";
        return Checks.Any(c => c.Health == Health.Healthy) ? "Healthy for observed checks" : "No current health evidence";
    }
    // The local dashboard needs volume-to-disk joins. Aliases live only in this report.
    // Exports still use Redacted(), without this topology.
    public Summary Published()
    {
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        string Alias(string target) => aliases.TryGetValue(target, out var value) ? value : aliases[target] = $"local-{aliases.Count + 1}";
        var safe = Redacted();
        return safe with { Checks = safe.Checks.Select((item, index) =>
        {
            var original = Checks[index];
            if (item.Module is not ("Free space" or "Disk" or "Mapping" or "SMART")) return item;
            var target = Alias(original.Target);
            return item with { Target = target, Detail = item.Module == "Mapping" &&
                original.Detail.StartsWith("Disk ", StringComparison.Ordinal) && original.Detail.Length > 5
                ? "Disk " + Alias(original.Detail[5..]) : item.Detail };
        }).ToList() };
    }

    public Summary Redacted() => this with
    {
        Preferences = Preferences,
        Plan = Plan?.Select(x => x with { Action = x.Action with { Target = "local" } }).ToList(),
        Checks = Checks.Select(x => x with { Target = "local", Detail = x.Source == "IWSCProductList" ? "Review registered products in Windows Security." : x.Module is "Updates" or "Devices" or "Drivers" or "Disk" or "Mapping" ? "Device or update details omitted" : x.Detail }).ToList(),
        History = History.Select(x => x with { Action = x.Action with { Target = "local" }, BootCheckLetter = null }).ToList()
    };
    public string Html(DateTimeOffset now)
    {
        string E(string x) => WebUtility.HtmlEncode(x);
        var b = new StringBuilder("<!doctype html><html lang='en'><meta charset='utf-8'><meta http-equiv='Content-Security-Policy' content=\"default-src 'none';style-src 'unsafe-inline'\"><title>WinSteady health report</title><style>body{font:16px Segoe UI,sans-serif;max-width:1100px;margin:auto;padding:3em;color:#173044}h2{color:#006b66}table{border-collapse:collapse;width:100%}td,th{border-bottom:1px solid #ccd9de;text-align:left;padding:.75em;overflow-wrap:anywhere}small{color:#485868}</style><h1>WinSteady</h1>");
        b.Append($"<h2>{E(Overall(now))}</h2><p>{Created:u} · Local report · Coverage depends on available providers.</p>");
        b.Append("<table><tr><th>Check<th>Health<th>Evidence<th>Observed (UTC)");
        foreach (var x in Checks)
            b.Append($"<tr><td>{E(x.Module)}<td>{x.Health}<td>{E(x.Detail)}<br><small>{E(x.Recommendation ?? "")} · {E(x.Source)}</small><td>{x.Observed:u}");
        b.Append("</table><h2>Maintenance history</h2><table><tr><th>Operation<th>Result<th>Detail<th>Ended (UTC)");
        foreach (var x in History) b.Append($"<tr><td>{x.Action.Job}<td>{x.Status}<td>{E(x.Detail)}<td>{x.Ended:u}");
        b.Append("</table>");
        if (Plan != null)
        {
            b.Append($"<h2>Policy preview</h2><p>As of {PlannedAt:u}. No changes authorized.</p><ul>");
            foreach (var r in Plan) b.Append($"<li>{r.Action.Job} · {E(r.Detail)}</li>");
            b.Append("</ul>");
        }
        return b.Append("</html>").ToString();
    }
    public void Export(string path)
    {
        var full = Path.GetFullPath(path);
        if (full.StartsWith(@"\\", StringComparison.Ordinal) || full.AsSpan(2).Contains(':') ||
            new DriveInfo(Path.GetPathRoot(full)!).DriveType != DriveType.Fixed) throw new IOException("Local fixed drive required");
        SecureStore.CheckPath(Path.GetDirectoryName(full)!);
        var safe = Redacted();
        string text = Path.GetExtension(path).ToLowerInvariant() switch
        { ".html" => safe.Html(DateTimeOffset.UtcNow), ".json" => Wire.Json(safe), _ => throw new ArgumentException("HTML or JSON required") };
        using var file = new FileStream(full, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var w = new StreamWriter(file, new UTF8Encoding(false)); w.Write(text);
    }
}
