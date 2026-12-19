using System.Globalization;

namespace WinSteady.App;

// The languages Windows can be displayed in, each with its own file in Languages (en-GB uses the English texts).
static class Languages
{
    internal const string Automatic = "auto", Fallback = "en-US";

    const string Tags = "af-ZA am-ET ar-SA as-IN az-Latn-AZ be-BY bg-BG bn-IN bs-Latn-BA ca-ES ca-ES-valencia chr-Cher-US cs-CZ cy-GB da-DK de-DE " +
        "el-GR en-GB en-US es-ES es-MX et-EE eu-ES fa-IR fi-FI fil-PH fr-CA fr-FR ga-IE gd-GB gl-ES gu-IN ha-Latn-NG he-IL hi-IN hr-HR hu-HU hy-AM " +
        "id-ID ig-NG is-IS it-IT ja-JP ka-GE kk-KZ km-KH kn-IN ko-KR kok-IN ku-Arab-IQ ky-KG lb-LU lo-LA lt-LT lv-LV mi-NZ mk-MK ml-IN mn-MN mr-IN " +
        "ms-MY mt-MT nb-NO ne-NP nl-NL nn-NO nso-ZA or-IN pa-Arab-PK pa-IN pl-PL prs-AF pt-BR pt-PT quc-Latn-GT quz-PE ro-RO ru-RU rw-RW sd-Arab-PK " +
        "si-LK sk-SK sl-SI sq-AL sr-Cyrl-BA sr-Cyrl-RS sr-Latn-RS sv-SE sw-KE ta-IN te-IN tg-Cyrl-TJ th-TH ti-ET tk-TM tn-ZA tr-TR tt-RU ug-CN " +
        "uk-UA ur-PK uz-Latn-UZ vi-VN wo-SN xh-ZA yo-NG zh-CN zh-TW zu-ZA";

    // Each language under its own name, so people can find theirs.
    internal static readonly (string Tag, string Name)[] All = new[] { (Automatic, "Automatic") }
        .Concat(Tags.Split(' ').Select(tag => (tag, Name(tag))).OrderBy(x => x.Item2, StringComparer.InvariantCultureIgnoreCase)).ToArray();

    static string Name(string tag)
    {
        try
        {
            var culture = CultureInfo.GetCultureInfo(tag);
            var name = culture.NativeName;
            return name.Length == 0 ? tag : char.ToUpper(name[0], culture) + name[1..];
        }
        catch (CultureNotFoundException) { return tag; }
    }
}
