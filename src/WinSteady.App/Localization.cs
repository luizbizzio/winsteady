using System.Globalization;
using System.IO;
using System.Text.Json;

namespace WinSteady.App;

// Looks up the translation of an English text. A translation is one file per language in the Languages folder next to
// the program: {"English text": "Translated text"}. A text without a translation is shown in English, so a missing or
// half-finished file never breaks anything.
static class Loc
{
    static Dictionary<string, string> table = [];
    internal static string Folder => Path.Combine(AppContext.BaseDirectory, "Languages");
    internal static string Tag { get; private set; } = Languages.Fallback;

    // Picks the file for a language choice: the exact tag first (pt-BR), then the language alone (pt), else English.
    internal static void Use(string choice, string? folder = null)
    {
        string wanted = choice == Languages.Automatic ? CultureInfo.CurrentUICulture.Name : choice;
        table = [];
        Tag = Languages.Fallback;
        folder ??= Folder;
        if (wanted.Length is 0 or > 85 || !wanted.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) return;
        foreach (var name in new[] { wanted, wanted.Split('-')[0] })
        {
            string path = Path.Combine(folder, name + ".json");
            if (!File.Exists(path)) continue;
            try
            {
                var loaded = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path));
                if (loaded == null) continue;
                table = loaded.Where(x => !string.IsNullOrWhiteSpace(x.Value)).ToDictionary(x => x.Key, x => x.Value);
                Tag = name;
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        }
    }

    // Arabic, Hebrew, Persian, Urdu and the like read from right to left, so the window is mirrored for them.
    internal static bool RightToLeft
    {
        get
        {
            try { return CultureInfo.GetCultureInfo(Tag).TextInfo.IsRightToLeft; }
            catch (CultureNotFoundException) { return false; }
        }
    }

    internal static string T(string english) => table.Count != 0 && table.TryGetValue(english, out var translated) ? translated : english;

    // For a text with numbers or names in it: the translation keeps the same {0} {1} places.
    internal static string T(string english, params object[] values)
    {
        try { return string.Format(CultureInfo.CurrentCulture, T(english), values); }
        catch (FormatException) { return string.Format(CultureInfo.CurrentCulture, english, values); }
    }
}
