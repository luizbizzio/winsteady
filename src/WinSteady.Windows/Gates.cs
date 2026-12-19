namespace WinSteady.Windows;

internal static class Gates
{
    static string? Value(string key) => System.Reflection.CustomAttributeExtensions
        .GetCustomAttributes<System.Reflection.AssemblyMetadataAttribute>(typeof(Gates).Assembly)
        .SingleOrDefault(a => a.Key == key)?.Value;
    internal static string Profile => Value("WinSteadyProfile") ?? throw new InvalidDataException("Missing profile");
    internal static void RequireTarget()
    {
        string[] active = new[]
        {
            (Automation, "Automation"), (Cleanup, "Cleanup"), (Restart, "Restart"),
            (Offline.Available, "Offline"), (SettingsChange.Available, "Settings")
        }.Where(x => x.Item1).Select(x => x.Item2).ToArray();
        // A preview changes nothing; a release has every feature. Anything else is a broken build.
        if (Profile == "Preview" && active.Length == 0 || Profile == "Release" && active.Length == 5) return;
        throw new UnauthorizedAccessException("Invalid build profile");
    }
#if WINSTEADY_VALIDATED_AUTOMATION
    internal const bool Automation=true;
#else
    internal const bool Automation = false;
#endif
#if WINSTEADY_VALIDATED_RESTART
    internal const bool Restart=true;
#else
    internal const bool Restart = false;
#endif
#if WINSTEADY_VALIDATED_CLEANUP
    internal const bool Cleanup=true;
#else
    internal const bool Cleanup = false;
#endif
}
