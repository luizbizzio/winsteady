using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Management;
using System.Text.RegularExpressions;
using WinSteady.Core;
using static WinSteady.Windows.Queries;
namespace WinSteady.Windows;

internal static partial class Protection
{
    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle Open(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int DeviceIoControl(SafeFileHandle h, uint control, byte[] input, int length,
        [Out] byte[] output, int size, out int returned, nint async);
    static byte[]? Property(string number, int id)
    {
        if (!uint.TryParse(number, out uint n)) return null;
        using var device = Open(@"\\.\PhysicalDrive" + n, 0, 3, 0, 3, 0, 0);
        if (device.IsInvalid) return null;
        var query = new byte[12]; BitConverter.TryWriteBytes(query, id);
        var data = new byte[64];
        if (DeviceIoControl(device, 0x002D1400, query, query.Length, data, data.Length, out int received, 0) == 0 ||
            !ValidProperty(data, received, id)) return null;
        return data;
    }
    internal static bool ValidProperty(byte[] data, int received, int id)
    {
        int minimum = id == 8 ? 9 : 27;
        if (received < minimum || received > data.Length) return false;
        uint version = BitConverter.ToUInt32(data), size = BitConverter.ToUInt32(data, 4);
        return version >= minimum && version <= size && size <= received;
    }
    internal static bool? Dirty(Volume v)
    {
        if (!v.Ntfs) return null;
        const uint genericRead = 0x80000000;
        using var disk = Open(v.Id.TrimEnd('\\'), genericRead, 3, 0, 3, 0, 0);
        byte[] data = new byte[4];
        if (disk.IsInvalid || DeviceIoControl(disk, 0x00090078, [], 0, data, 4, out int returned, 0) == 0) return null;
        return ReadDirtyFlag(data, returned);
    }
    internal static bool? ReadDirtyFlag(byte[] data, int returned) =>
        returned == sizeof(uint) && data.Length >= returned ? (BitConverter.ToUInt32(data) & 1) != 0 : null;
    internal static bool Device(Inventory i, string number, string id)
    {
        var cache = Property(number, 4);
        int policy = cache == null ? 0 : BitConverter.ToInt32(cache, 12);
        i.Add("Write cache", id, policy switch { 1 => Health.Warning, 2 => Health.Healthy, _ => Health.Unknown },
            "StorageDeviceWriteCacheProperty", policy switch { 1 => "Disabled", 2 => "Enabled", _ => "Not exposed" },
            "Verify controller support and power-loss safeguards before making any change.");
        if (cache != null) i.Add("Cache capabilities", id, Health.NotApplicable, "StorageDeviceWriteCacheProperty",
            $"Flush command support {cache[24] != 0} · power protection configurable {cache[25] != 0} · NV cache {cache[26] != 0}",
            "Controller properties alone cannot verify the Windows checkbox or hardware safeguards.");
        i.Add("Buffer flushing", id, Health.Unsupported, "Device policy",
            "Flush-command support cannot prove Windows buffer protection.",
            "Device Manager → Disk drives → Properties → Policies. Leave Turn off Windows write-cache buffer flushing unchecked.");
        return Property(number, 8)?[8] == 1;
    }
    internal static bool? Trim(Inventory i)
    {
        var response = Native.Run(Tool.Fsutil, "behavior", "query", "DisableDeleteNotify");
        bool? enabled = TrimState(response);
        i.Add("TRIM", "NTFS", enabled switch { true => Health.Healthy, false => Health.Warning, _ => Health.Unknown },
            "fsutil", enabled switch { true => "Delete notifications enabled", false => "Delete notifications disabled", _ => "Unable to verify policy" },
            "Policy does not prove a successful device ReTrim.");
        return enabled;
    }
    internal static bool? TrimState(Output response)
    {
        var matches = Regex.Matches(response.Text, @"(?im)^[ \t]*NTFS[ \t]+DisableDeleteNotify[ \t]*=[ \t]*([01])(?=[ \t\r\n(]|$)");
        return response.Exit == 0 && matches.Count == 1 ? matches[0].Groups[1].Value == "0" : null;
    }
    const string PowerKey = @"SYSTEM\CurrentControlSet\Control\Session Manager\Power";
    internal static bool? FastStartup()
    {
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(PowerKey);
        return key?.GetValue("HiberbootEnabled") is int value ? value != 0 : null;
    }
    internal static bool SetFastStartup(bool enabled)
    {
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(PowerKey, writable: true);
        if (key == null) return false;
        key.SetValue("HiberbootEnabled", enabled ? 1 : 0, Microsoft.Win32.RegistryValueKind.DWord);
        return true;
    }
    internal static string? HibernateType()
    {
        var caps = new byte[76];
        if (GetPwrCapabilities(caps) == 0 || caps[6] != 1 || caps[8] != 1) return null;
        return caps[22] switch { 1 => "reduced", 2 => "full", _ => null };
    }
    internal static Result Retrim(Request r, Volume v)
    {
        if (!v.CanTrim || !v.Ntfs || v.Id != r.Target)
            return new(r, Outcome.Deferred, Health.Unknown, "SSD identity or capability uncertain");
        using var query = new ManagementObjectSearcher(Storage, "SELECT * FROM MSFT_Volume");
        using var rows = query.Get();
        foreach (ManagementObject row in rows)
            using (row)
            {
                if ((string)row["Path"] != v.Id) continue;
                using var input = row.GetMethodParameters("Optimize");
                foreach (string k in new[] { "Analyze", "Defrag", "TierOptimize", "SlabConsolidate" }) input[k] = false;
                input["ReTrim"] = true;
                using var output = row.InvokeMethod("Optimize", input, null);
                if (output?["ReturnValue"] is not uint value) return new(r, Outcome.Failed, Health.Unknown, "No ReTrim result returned.");
                int code = unchecked((int)value);
                return new(r, code == 0 ? Outcome.Completed : Outcome.Failed, Health.Unknown, "Windows told the SSD which space is free.", code);
            }
        return new(r, Outcome.Deferred, Health.Unknown, "Disk identity changed");
    }
    internal static Result Defrag(Request r, Volume v)
    {
        if (!v.CanDefrag || !v.Ntfs || v.Id != r.Target)
            return new(r, Outcome.Deferred, Health.Unknown, "Hard drive identity or capability uncertain");
        using var query = new ManagementObjectSearcher(Storage, "SELECT * FROM MSFT_Volume");
        using var rows = query.Get();
        foreach (ManagementObject row in rows)
            using (row)
            {
                if ((string)row["Path"] != v.Id) continue;
                using var input = row.GetMethodParameters("Optimize");
                foreach (string k in new[] { "Analyze", "ReTrim", "TierOptimize", "SlabConsolidate" }) input[k] = false;
                input["Defrag"] = true;
                using var output = row.InvokeMethod("Optimize", input, null);
                if (output?["ReturnValue"] is not uint value) return new(r, Outcome.Failed, Health.Unknown, "No defragmentation result returned.");
                int code = unchecked((int)value);
                return new(r, code == 0 ? Outcome.Completed : Outcome.Failed, Health.Unknown, "Windows defragmentation of a hard drive.", code);
            }
        return new(r, Outcome.Deferred, Health.Unknown, "Disk identity changed");
    }
    [LibraryImport("powrprof.dll")]
    private static partial byte GetPwrCapabilities([Out] byte[] caps);
    internal static bool FullHibernate()
    {
        var caps = new byte[76];
        return GetPwrCapabilities(caps) != 0 && caps[6] == 1 && caps[8] == 1 && caps[22] == 2;
    }
    public static void InspectPower(Inventory i)
    {
        // SYSTEM_POWER_CAPABILITIES byte fields in winnt.h, Windows 10 and later.
        var caps = new byte[76];
        bool ok = GetPwrCapabilities(caps) != 0;
        var file = caps[22] switch { 0 => "absent", 1 => "reduced", 2 => "full", _ => "unknown" };
        string info = ok ? $"Modern Standby S0 {caps[20] == 1} · S3 {caps[5] == 1} · S4 {caps[6] == 1} · hibernation file {file}" : "Power capabilities unavailable";
        i.Add("Sleep", "machine", ok ? Health.NotApplicable : Health.Unknown, "GetPwrCapabilities", info,
            "Keep sleep timeouts. Review full hibernation and Fast Startup in Power Options. Modern Standby timing varies.");
        i.Add("Uptime", "machine", Health.Unknown, "Kernel counter",
            $"{TimeSpan.FromMilliseconds(Environment.TickCount64).TotalDays:F1} days including sleep. Full boot needs independent verification.");
    }
}
