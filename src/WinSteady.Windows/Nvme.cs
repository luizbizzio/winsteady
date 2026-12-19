using System.Buffers.Binary;
using System.Runtime.InteropServices;
using WinSteady.Core;

namespace WinSteady.Windows;

internal static partial class Protection
{
    // Windows SDK STORAGE_PROTOCOL_DATA_DESCRIPTOR and NVME_HEALTH_INFO_LOG.
    // Only the standard, read-only SMART log page is queried. No pass-through commands.
    const int Header = 48, Protocol = 40, Page = 512;
    internal static byte[] NvmeRequest()
    {
        byte[] b = new byte[Header + Page];
        void Put(int pos, int n) => BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(pos), n);
        Put(0, 49); // StorageAdapterProtocolSpecificProperty
        Put(8, 3);  // ProtocolTypeNvme
        Put(12, 2); // NVMeDataTypeLogPage
        Put(16, 2); // NVME_LOG_PAGE_HEALTH_INFO
        Put(24, Protocol); Put(28, Page);
        return b;
    }
    internal static Evidence DecodeNvme(byte[] b, int received, string key, DateTimeOffset time)
    {
        Evidence Missing() => new("SMART", key, Health.Unknown, "NVMe log 02", "Invalid or incomplete health descriptor", time);
        int Get(int pos) => BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(pos));
        if (received < Header + Page || received > b.Length || Get(0) != Header || Get(4) != Header ||
           Get(8) != 3 || Get(12) != 2 || Get(24) < Protocol || Get(24) > received - 8 - Page ||
           Get(28) < Page || Get(28) > received - 8 - Get(24)) return Missing();
        int start = 8 + Get(24);
        byte Byte(int p) => b[start + p];
        if (b.AsSpan(start, Page).IndexOfAnyExcept((byte)0) < 0 || b.AsSpan(start, Page).IndexOfAnyExcept((byte)255) < 0) return Missing();
        var values = new Dictionary<string, double> { { "CriticalWarning", Byte(0) } };
        int kelvin = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(start + 1));
        if (kelvin is > 0 and < 65535) values["Temperature"] = kelvin - 273;
        if (Byte(3) <= 100) values["AvailableSpare"] = Byte(3);
        if (Byte(4) <= 100) values["SpareThreshold"] = Byte(4);
        values["PercentageUsed"] = Byte(5);
        UInt128 Counter(int offset) => BinaryPrimitives.ReadUInt128LittleEndian(b.AsSpan(start + offset, 16));
        foreach (var (name, offset) in new[] { ("PowerOnHours", 128), ("UnsafeShutdowns", 144), ("MediaErrors", 160), ("ErrorLogEntries", 176) })
        {
            var n = Counter(offset);
            if (n <= 9007199254740991UL) values[name] = (double)n;
        }
        // The temperature bit (1) clears when the drive cools, and media errors are a lifetime count: an old error would
        // otherwise hold maintenance for the life of the drive. Both are warnings; new media errors are critical (see Trend).
        bool risk = (Byte(0) & ~0x02) != 0 || Byte(3) < Byte(4) && Byte(4) <= 100;
        bool past = (Byte(0) & 0x02) != 0 || Counter(160) > 0;
        var health = risk ? Health.Critical : kelvin is 0 or 65535 || Byte(3) > 100 || Byte(4) > 100 ? Health.Unknown : past || Byte(5) >= 100 ? Health.Warning : Health.Healthy;
        return new("SMART", key, health, "NVMe log 02",
            string.Join(" · ", values.Select(x => $"{x.Key} {x.Value}")), time, "Controller SMART log, temperature in °C, cumulative counters",
            risk ? "Back up immediately. Review NVMe warnings and cumulative media errors." :
            past ? "Check recent storage telemetry and back up important data." : "Vendor endurance is an estimate, not a health score.", values);
    }
    internal static void Nvme(Inventory i, string number, string key)
    {
        if (!uint.TryParse(number, out uint n)) return;
        using var disk = Open(@"\\.\PhysicalDrive" + n, 0, 3, 0, 3, 0, 0);
        var query = NvmeRequest();
        var data = new byte[query.Length];
        if (disk.IsInvalid || DeviceIoControl(disk, 0x002D1400, query, query.Length, data, data.Length, out int received, 0) == 0)
        {
            i.Add("SMART", key, Health.Unknown, "NVMe log 02", $"Health log unavailable (Windows {Marshal.GetLastPInvokeError()}).");
            return;
        }
        i.Checks.Add(DecodeNvme(data, received, key, i.Captured));
    }
}
