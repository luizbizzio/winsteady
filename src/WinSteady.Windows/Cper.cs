namespace WinSteady.Windows;

internal static class Cper
{
    static readonly Guid Firmware = new("81212a96-09ed-4996-9471-8d729c8e69ed");
    static readonly Guid Intel = new("8f87f311-c998-4d9e-a0c4-6065518c4f6d");
    static readonly Guid Boot = new("3d61a466-ab40-409a-a698-f362d464b38f");
    // Section names describe the payload only. CPER severity is evaluated independently.
    internal static bool PowerTelemetry(string description)
    {
        if (!description.StartsWith("boot notification · ", StringComparison.Ordinal)) return false;
        var parts = description.Split(" · ");
        if (parts.Length != 3) return false;
        return parts[2].Split(", ").All(k => k.LastIndexOf(" ×", StringComparison.Ordinal) is > 0 and var split &&
            int.TryParse(k[(split + 2)..], out int count) && count > 0 &&
            k[..split] is "Intel PMC" or "Intel PMC reset" or "Intel PMC trace" or "Intel TCSS");
    }
    // UEFI Appendix N and Intel Crash Log version header. Never export raw sections or FRU data.
    internal static string Describe(string? hex)
    {
        const string unknown = "Section details unavailable";
        if (hex == null || hex.Length > 2 * 1024 * 1024 || StorageEvents.Severity(hex) == null) return unknown;
        byte[] raw;
        try { raw = Convert.FromHexString(hex); } catch (FormatException) { return unknown; }
        int count = BitConverter.ToUInt16(raw, 10);
        if (count > 256) return unknown;
        List<string> kinds = [];
        List<(int Start, int End)> ranges = [];
        for (int j = 0; j < count; j++)
        {
            int d = 128 + 72 * j;
            int start = BitConverter.ToInt32(raw, d), size = BitConverter.ToInt32(raw, d + 4);
            if (start < 128 + 72 * count || size <= 0 || start > raw.Length - size || ranges.Any(x => start < x.End && x.Start < start + size)) return unknown;
            ranges.Add((start, start + size));
            var id = new Guid(raw.AsSpan(d + 16, 16));
            if (id != Firmware)
            {
                kinds.Add(id.ToString() switch
                {
                    "9876ccad-47b4-4bdb-b65e-16f193c4f3db" => "processor",
                    "a5bc1114-6f64-4ede-b863-3e83ed7c83b1" => "memory",
                    "d995e954-bbc1-430f-ad91-b44dcb3c6f35" => "PCI Express",
                    _ => "other section"
                });
                continue;
            }
            if (size < 40 || raw[start] != 2 || raw[start + 1] != 2 || new Guid(raw.AsSpan(start + 16, 16)) != Intel)
            {
                kinds.Add("firmware reference"); continue;
            }
            int words = BitConverter.ToUInt16(raw, start + 36);
            if (words < 2 || words > (size - 32) / 4) { kinds.Add("Intel firmware (incomplete)"); continue; }
            string kind = (raw[start + 35] & 63) switch
            {
                1 => "PMC",
                3 => "P-unit",
                8 => "uncore",
                17 => "PMC trace",
                22 => "TCSS",
                23 => "PMC reset",
                62 => "MCA",
                _ => "other"
            };
            kinds.Add("Intel " + kind);
        }
        var notification = new Guid(raw.AsSpan(80, 16)) == Boot ? "boot notification" : "CPER";
        return $"{notification} · {count} sections · " + string.Join(", ", kinds.GroupBy(x => x).Select(g => $"{g.Key} ×{g.Count()}"));
    }
}
