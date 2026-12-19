using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace WinSteady.App;

internal static class WinGetUpdate
{
    internal const string Id = "luizbizzio.WinSteady";

    // Never resolve an elevated executable through the working directory or PATH.
    internal static string? Locate()
    {
#if WINSTEADY_DESIGN_PREVIEW
        return null;
#else
        try
        {
            foreach (var package in new PackageManager().FindPackagesForUser("", "Microsoft.DesktopAppInstaller_8wekyb3d8bbwe"))
            {
                if (package.SignatureKind is not (PackageSignatureKind.Store or PackageSignatureKind.System) ||
                    !package.Status.VerifyIsOK()) continue;
                var exe = Path.Combine(package.InstalledLocation.Path, "winget.exe");
                if (File.Exists(exe)) return exe;
            }
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or IOException or InvalidOperationException or ArgumentException) { }
        return null;
#endif
    }

    internal static string[] Arguments(string version, bool upgrade)
    {
        Updater.RequireNewer(version);
        string arch = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.Arm64 => "arm64", Architecture.X64 => "x64",
            _ => throw new InvalidOperationException("Unsupported architecture.")
        };
        return [upgrade ? "upgrade" : "show", "--id", Id, "--exact", "--source", "winget",
            "--version", version, "--architecture", arch, upgrade ? "--interactive" : "--disable-interactivity"];
    }

    // Use the installer URL and hash, not localized field names or the package description.
    internal static bool Matches(string output, string version, string digest)
    {
        if (!Updater.ValidHash(digest)) return false;
        string url = $"https://github.com/{Updater.Repository}/releases/download/v{version}/{Updater.PackageName}";
        var values = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(": ", 2)).Where(parts => parts.Length == 2).Select(parts => parts[1].Trim()).ToArray();
        return values.Count(v => v == url) == 1 && values.Count(Updater.ValidHash) == 1 &&
            values.Contains(digest, StringComparer.OrdinalIgnoreCase);
    }

    internal static async Task StartAsync(UpdateOffer offer, Func<bool> stillRequested, CancellationToken cancel)
    {
        string exe = Locate() ?? throw new InvalidOperationException("WinGet is unavailable.");
        ProcessStartInfo Command(bool upgrade)
        {
            var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = !upgrade,
                WorkingDirectory = Environment.SystemDirectory, RedirectStandardOutput = !upgrade, RedirectStandardError = !upgrade };
            foreach (var arg in Arguments(offer.Version, upgrade)) info.ArgumentList.Add(arg);
            return info;
        }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        var digest = await Updater.ExpectedHash(offer, limit.Token);
        using var query = Process.Start(Command(false)) ?? throw new InvalidOperationException();
        var output = query.StandardOutput.ReadToEndAsync(limit.Token);
        var errors = query.StandardError.ReadToEndAsync(limit.Token);
        try
        {
            await query.WaitForExitAsync(limit.Token);
            await Task.WhenAll(output, errors);
            if (query.ExitCode != 0 || !Matches(await output, offer.Version, digest))
                throw new InvalidOperationException("WinGet could not verify this version.");
        }
        catch (OperationCanceledException)
        {
            if (!query.HasExited) query.Kill();
            throw;
        }
        cancel.ThrowIfCancellationRequested();
        if (!stillRequested()) throw new OperationCanceledException();
        // WinGet independently enforces the catalog hash. Never override hashes or accept agreements.
        using var handoff = Process.Start(Command(true)) ?? throw new InvalidOperationException();
    }
}
