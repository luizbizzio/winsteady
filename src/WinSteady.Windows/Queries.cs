using System.Management;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using WinSteady.Core;
namespace WinSteady.Windows;

internal static class Queries
{
    internal const string Storage = @"root\Microsoft\Windows\Storage";
    internal static List<Dictionary<string, string>> Rows(string query, string scope = @"root\cimv2")
    {
        using var search = new ManagementObjectSearcher(scope, query);
        search.Options.Timeout = TimeSpan.FromSeconds(20);
        using var results = search.Get();
        var list = new List<Dictionary<string, string>>();
        foreach (ManagementObject item in results)
            using (item)
            {
                var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (PropertyData p in item.Properties)
                    row[p.Name] = p.Value is Array a ? string.Join("|", a.Cast<object>()) :
                        Convert.ToString(p.Value, System.Globalization.CultureInfo.InvariantCulture) ?? "";
                list.Add(row);
            }
        return list;
    }
    internal static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..20];
    internal static bool Expected(Exception e) => e is ManagementException or COMException or UnauthorizedAccessException
        or IOException or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception
        or System.Diagnostics.Eventing.Reader.EventLogException or System.Xml.XmlException or NotSupportedException
        or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or KeyNotFoundException or TimeoutException or System.Security.SecurityException;
    internal static void Try(Inventory i, string module, Action action)
    {
        try { action(); }
        catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.AccessDenied)
        { i.Add(module, "machine", Health.Unknown, "CIM", "Access denied by Windows. No permission changes attempted."); }
        catch (Exception ex) when (Expected(ex))
        { i.Add(module, "machine", Health.Unknown, "Windows", $"Unavailable (0x{ex.HResult:X8}).", "Check permissions or provider availability."); }
    }
    // Runs a call that may never return on its own thread. Past the limit it is left behind (it ends with the process)
    // and a TimeoutException is thrown. The call must only build its own result, never touch shared state.
    internal static T Within<T>(TimeSpan limit, Func<T> call)
    {
        T? result = default;
        Exception? failure = null;
        var thread = new Thread(() => { try { result = call(); } catch (Exception e) { failure = e; } }) { IsBackground = true };
        thread.Start();
        if (!thread.Join(limit)) throw new TimeoutException("Windows did not answer in time.");
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        return result!;
    }
    internal static void Com(string progId, Action<dynamic> action)
    {
        var obj = Activator.CreateInstance(Type.GetTypeFromProgID(progId, true)!)!;
        try { action(obj); } finally { Marshal.FinalReleaseComObject(obj); }
    }
}
internal static partial class Power
{
    [LibraryImport("kernel32.dll", SetLastError = true)]
    internal static partial int GetSystemPowerStatus(out Status status);
    [StructLayout(LayoutKind.Sequential)]
    internal struct Status { public byte Line, Battery, Percent, Saver; public int Seconds, Full; }
    // Some desktops and virtual machines report the power line as unknown (255). With no battery at all (flag 128),
    // the PC can only be running on mains, so it is not held as if it might be on battery.
    internal static bool? OnMains(Status s) => s.Line switch { 0 => false, 1 => true, _ => s.Battery == 128 ? true : null };
}
