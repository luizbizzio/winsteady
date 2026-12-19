using System.Text;
using System.Text.Json;
using WinSteady.Core;
using WinSteady.Windows;

namespace WinSteady.Cli;

internal static class Program
{
    static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        bool json = args.Contains("--json"), dry = args.Contains("--dry-run");
        string[] a = args.Where(x => x != "--json" && x != "--dry-run").ToArray();
        int Print(object value, int code = 0)
        {
            if (json) Console.WriteLine(Wire.Json(new { Version = 1, Code = code, Data = value }));
            else if (value is string text) Console.WriteLine(text);
            else Console.WriteLine(JsonSerializer.Serialize(value, new JsonSerializerOptions(Wire.Options) { WriteIndented = true }));
            return code;
        }
        bool Confirm(string message)
        {
            if (json || Console.IsInputRedirected || Console.IsOutputRedirected) return false;
            Console.Error.WriteLine(message + " Type APPROVE to proceed.");
            return Console.ReadLine() == "APPROVE";
        }

        var result = MaintenanceCommands.Execute(a, dry, Confirm);
        return Print(result.Data, result.Code);
    }
}