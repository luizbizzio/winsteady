using System.Diagnostics.Eventing.Reader;
using System.Xml.Linq;
using WinSteady.Core;

namespace WinSteady.Windows;

internal static class DefenderScan
{
    internal record ScanEvent(int EventId, Guid ScanId);

    internal static Guid? ParseId(string xml)
    {
        var ids = XDocument.Parse(xml).Descendants().Where(e => e.Name.LocalName == "Data" &&
            (string?)e.Attribute("Name") == "Scan ID").ToArray();
        return ids.Length == 1 && Guid.TryParse(ids[0].Value, out var id) && id != Guid.Empty ? id : null;
    }

    // Start-MpScan returns no per-scan handle. Reject overlapping and incomplete records.
    internal static ScanEvent[] Read(DateTime start, DateTime end)
    {
        const string provider = "Microsoft-Windows-Windows Defender";
        try
        {
            using var reader = new EventLogReader(new EventLogQuery(provider + "/Operational", PathType.LogName,
                "*[System[Provider[@Name='" + provider + "'] and (EventID=1000 or EventID=1001 or EventID=1002)]]")
                { ReverseDirection = true });
            List<ScanEvent> events = [];
            while (events.Count <= 2)
            {
                using var record = reader.ReadEvent();
                if (record == null) break;
                if (record.TimeCreated?.ToUniversalTime() is not { } at || at > end) return [];
                if (at < start) break;
                if (ParseId(record.ToXml()) is not { } id) return [];
                events.Add(new(record.Id, id));
            }
            events.Reverse();
            return [.. events];
        }
        catch (Exception ex) when (Queries.Expected(ex)) { return []; }
    }

    internal record LogEntry(int EventId, Guid ScanId, int? Parameters, DateTime At);

    // The scan WinSteady may cancel: the only unfinished scan in the log, started after WinSteady
    // started its own and of the same kind (1 quick, 2 full). Anything ambiguous returns null.
    internal static Guid? Owned(DateTime since, int parameters, IReadOnlyCollection<LogEntry> events)
    {
        var finished = events.Where(e => e.EventId is 1001 or 1002 or 1005).Select(e => e.ScanId).ToHashSet();
        var open = events.Where(e => e.EventId == 1000 && !finished.Contains(e.ScanId)).ToArray();
        return open is [var only] && only.At >= since && only.Parameters == parameters ? only.ScanId : null;
    }

    static int? Field(System.Xml.Linq.XDocument xml, string name) =>
        xml.Descendants().FirstOrDefault(e => e.Name.LocalName == "Data" && (string?)e.Attribute("Name") == name) is { } d &&
        int.TryParse(d.Value, out int v) ? v : null;

    internal static LogEntry[]? Log(DateTime from)
    {
        const string provider = "Microsoft-Windows-Windows Defender";
        try
        {
            using var reader = new EventLogReader(new EventLogQuery(provider + "/Operational", PathType.LogName,
                "*[System[Provider[@Name='" + provider + "'] and (EventID=1000 or EventID=1001 or EventID=1002 or EventID=1005)]]")
                { ReverseDirection = true });
            List<LogEntry> events = [];
            while (events.Count < 500)
            {
                using var record = reader.ReadEvent();
                if (record == null) break;
                if (record.TimeCreated?.ToUniversalTime() is not { } at) return null;
                if (at < from) break;
                var xml = XDocument.Parse(record.ToXml());
                if (ParseId(record.ToXml()) is not { } id) return null;
                events.Add(new(record.Id, id, Field(xml, "Scan Parameters Index"), at));
            }
            return events.Count < 500 ? [.. events] : null;
        }
        catch (Exception ex) when (Queries.Expected(ex)) { return null; }
    }

    internal static Result Classify(Request request, int exit, ScanEvent[] events)
    {
        var terminal = events is [{ EventId: 1000 } first, var last] && first.ScanId != Guid.Empty && first.ScanId == last.ScanId
            ? last.EventId : 0;
        if (terminal == 1002)
            return new(request, Outcome.Cancelled, Health.Unknown, "Microsoft Defender stopped before completing the scan.", exit);
        // -1: the wait reached its limit. Defender's own scan may still be running, so this is unverified, not a failure.
        if (exit == -1)
            return new(request, Outcome.Inconclusive, Health.Unknown, "Scan completion could not be verified. Check Windows Security.", exit);
        if (exit is not (0 or 3))
            return new(request, Outcome.Failed, Health.Unknown, "Microsoft Defender could not run the scan.", exit);
        if (terminal != 1001)
            return new(request, Outcome.Inconclusive, Health.Unknown, "Scan completion could not be verified. Check Windows Security.", exit);
        return exit == 3
            ? new(request, Outcome.Completed, Health.Warning, "Microsoft Defender found a threat. Check Protection history in Windows Security.", exit)
            : new(request, Outcome.Completed, Health.Healthy, "Microsoft Defender finished the scan and reported no new threats.", exit);
    }
}
