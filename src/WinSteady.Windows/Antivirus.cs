using System.Runtime.InteropServices;
using WinSteady.Core;

namespace WinSteady.Windows;

internal static class Antivirus
{
    // IWSCProductList and IWscProduct are dual interfaces. Read only the first SDK methods.
    [ComImport, Guid("722A338C-6E8E-4E72-AC27-1417FB0C81C2"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface Products
    {
        void Initialize(int provider);
        int Count { get; }
        [return: MarshalAs(UnmanagedType.Interface)] Product Item(int index);
    }
    [ComImport, Guid("8C38232E-3A45-4A27-92B0-1A16A975F669"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface Product
    {
        string ProductName { get; }
        int ProductState { get; }
    }
    internal static void Collect(Inventory i)
    {
        var type = Type.GetTypeFromCLSID(new("17072F7B-9ABE-4A74-A261-1EB76B55107A"), true)!;
        var list = (Products)Activator.CreateInstance(type)!;
        try
        {
            list.Initialize(4);
            var count = list.Count;
            if (count is < 0 or > 128) throw new InvalidDataException();
            int active = 0, unknown = 0;
            List<string> names = [];
            for (int index = 0; index < count; index++)
            {
                var item = list.Item(index);
                try
                {
                    int state = item.ProductState;
                    if (state == 0) active++;
                    if (state is < 0 or > 3) unknown++;
                    var name = new string((item.ProductName ?? "").Where(c => !char.IsControl(c)).Take(128).ToArray());
                    names.Add($"{name} · {state switch { 0 => "On", 1 => "Off", 2 => "Snoozed", 3 => "Expired", _ => "Unknown" }}");
                }
                finally { Marshal.FinalReleaseComObject(item); }
            }
            i.Add("Antivirus", "machine", unknown > 0 ? Health.Unknown : active == 0 ? Health.Warning : Health.NotApplicable,
                "IWSCProductList", $"{count} registered, {active} reporting On. {string.Join(" / ", names)}",
                "Registration is separate from real-time protection. Check Windows Security → Settings → Manage providers.");
        }
        finally { Marshal.FinalReleaseComObject(list); }
    }
    internal static Health Classify(string mode, string enabled, string age)
    {
        if (mode is "Passive" or "Passive Mode" or "SxS Passive Mode" or "EDR Block Mode") return Health.NotApplicable;
        if (mode != "Normal") return Health.Unknown;
        // Turning real-time protection off is the user's choice, so only the antivirus itself and its definitions count.
        if (enabled == "False") return Health.Warning;
        if (enabled != "True" || !int.TryParse(age, out var days) || days < 0) return Health.Unknown;
        return days > 3 ? Health.Warning : Health.Healthy;
    }
}
