using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace WinSteady.App;

internal sealed record UpdateOffer(string Version, Uri Package, Uri Checksum);
internal sealed record PreparedUpdate(string Setup, string Sha256, string Version);

// Updates come from the GitHub releases of the project: the same installer winget uses, checked against the published SHA256SUMS.txt.
internal static class Updater
{
    internal const string Repository = "luizbizzio/winsteady";
    internal const string ChecksumName = "SHA256SUMS.txt";
    internal static readonly string PackageName =
        $"WinSteady-Setup-{(System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "arm64" : "x64")}.exe";
    const long MaximumBytes = 200L * 1024 * 1024;
    static readonly string[] Hosts = ["api.github.com", "github.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com"];

    internal static string CurrentVersion() =>
        typeof(Updater).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    static bool Allowed(Uri uri) => uri.Scheme == Uri.UriSchemeHttps && Hosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase);

    // Semantic version order: 1.2.0 > 1.2.0-preview.9, and preview numbers compare as numbers.
    internal static bool IsNewer(string current, string candidate)
    {
        static (Version Core, string[] Pre) Split(string text)
        {
            text = text.Trim().TrimStart('v', 'V').Split('+')[0];
            var parts = text.Split('-', 2);
            return (Version.TryParse(parts[0], out var v) ? v : new Version(0, 0), parts.Length > 1 ? parts[1].Split('.') : []);
        }
        var (a, pa) = Split(current);
        var (b, pb) = Split(candidate);
        if (a != b) return b > a;
        if (pa.Length == 0) return false;
        if (pb.Length == 0) return true;
        for (int i = 0; i < Math.Min(pa.Length, pb.Length); i++)
        {
            bool na = int.TryParse(pa[i], NumberStyles.None, CultureInfo.InvariantCulture, out int x), nb = int.TryParse(pb[i], NumberStyles.None, CultureInfo.InvariantCulture, out int y);
            int order = na && nb ? x.CompareTo(y) : string.CompareOrdinal(pa[i], pb[i]);
            if (order != 0) return order < 0;
        }
        return pb.Length > pa.Length;
    }

    // Lines are "<hex>  <file name>", one per published file.
    internal static string? ParseChecksum(string text, string name)
    {
        string? found = null;
        foreach (var line in text.Split('\n'))
        {
            var parts = line.Split([' ', '\t', '\r', '*'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 || parts[1] != name) continue;
            if (found != null || !ValidHash(parts[0])) return null;
            found = parts[0].ToUpperInvariant();
        }
        return found;
    }

    static HttpClient Client()
    {
        // Redirects are followed by hand so every hop is checked against the host allowlist, not just the first URL.
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(5) };
        // Only the program name goes out, never anything about this PC or its user.
        client.DefaultRequestHeaders.UserAgent.ParseAdd("WinSteady-updater");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    // A GET that refuses any address, redirects included, outside the GitHub allowlist.
    static async Task<HttpResponseMessage> GetAsync(HttpClient client, Uri uri, HttpCompletionOption completion, CancellationToken cancel)
    {
        for (int hop = 0; hop < 5; hop++)
        {
            if (!Allowed(uri)) throw new InvalidOperationException("The update comes from an unexpected address.");
            var response = await client.GetAsync(uri, completion, cancel);
            if ((int)response.StatusCode is < 300 or >= 400) return response;
            var location = response.Headers.Location;
            response.Dispose();
            if (location == null) throw new InvalidOperationException("The update server returned an invalid redirect.");
            uri = location.IsAbsoluteUri ? location : new Uri(uri, location);
        }
        throw new InvalidOperationException("The update server redirected too many times.");
    }

    internal static async Task<UpdateOffer?> CheckAsync(string current, CancellationToken cancel)
    {
        using var client = Client();
        return await CheckAsync(client, current, cancel);
    }

    // GitHub limits the release list for everyone behind the same address (60 requests an hour), and some networks block it.
    // The address of the latest release has no such limit, so it stands in when the list does not answer.
    internal static async Task<UpdateOffer?> CheckAsync(HttpClient client, string current, CancellationToken cancel)
    {
        async Task<UpdateOffer?> Within(Func<CancellationToken, Task<UpdateOffer?>> look)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            return await look(limit.Token);
        }
        try { return await Within(token => FromList(client, current, token)); }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or KeyNotFoundException ||
            ex is OperationCanceledException && !cancel.IsCancellationRequested)
        { return await Within(token => FromLatest(client, current, token)); }
    }

    static async Task<UpdateOffer?> FromLatest(HttpClient client, string current, CancellationToken cancel)
    {
        // The redirect itself is the answer. It is read, never followed.
        using var response = await client.GetAsync(new Uri($"https://github.com/{Repository}/releases/latest"), HttpCompletionOption.ResponseHeadersRead, cancel);
        string version = LatestVersion(response.Headers.Location) ?? throw new HttpRequestException("The update server returned an invalid redirect.", null, response.StatusCode);
        if (!IsNewer(current, version)) return null;
        string files = $"https://github.com/{Repository}/releases/download/v{version}/";
        return new(version, new(files + PackageName), new(files + ChecksumName));
    }

    // Only this repository's own release page, for a plain version.
    internal static string? LatestVersion(Uri? location)
    {
        string prefix = $"https://github.com/{Repository}/releases/tag/v";
        if (location is not { IsAbsoluteUri: true } || !location.AbsoluteUri.StartsWith(prefix, StringComparison.Ordinal)) return null;
        string version = location.AbsoluteUri[prefix.Length..];
        return ValidVersion(version) && !version.Contains('-') ? version : null;
    }

    // Once a day. A try that failed, as right after signing in with no network yet, is repeated sooner.
    internal static TimeSpan NextCheck(int failures) => failures switch
    {
        <= 0 => TimeSpan.FromDays(1), 1 => TimeSpan.FromMinutes(10), 2 => TimeSpan.FromHours(1), _ => TimeSpan.FromHours(4)
    };

    static async Task<UpdateOffer?> FromList(HttpClient client, string current, CancellationToken cancel)
    {
        // Not /releases/latest: that one hides preview releases, which preview users need.
        using var response = await GetAsync(client, new Uri($"https://api.github.com/repos/{Repository}/releases?per_page=20"), HttpCompletionOption.ResponseContentRead, cancel);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel));
        bool preview = current.Contains('-');
        UpdateOffer? best = null;
        foreach (var release in json.RootElement.EnumerateArray())
        {
            if (release.GetProperty("draft").GetBoolean() || (!preview && release.GetProperty("prerelease").GetBoolean())) continue;
            string tag = release.GetProperty("tag_name").GetString() ?? "";
            if (!ValidVersion(tag.TrimStart('v', 'V')) || (!preview && tag.Contains('-')) || !IsNewer(best?.Version ?? current, tag)) continue;
            Uri? package = null, checksum = null;
            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                string name = asset.GetProperty("name").GetString() ?? "";
                if (!Uri.TryCreate(asset.GetProperty("browser_download_url").GetString(), UriKind.Absolute, out var url) || !Allowed(url)) continue;
                if (name == PackageName) package = url;
                else if (name == ChecksumName) checksum = url;
            }
            // A release without a published hash is never installed.
            if (package != null && checksum != null) best = new(tag.TrimStart('v', 'V'), package, checksum);
        }
        return best;
    }

    // Only ever this repository's page for a validated version.
    internal static string ReleasePage(string version)
    {
        if (!ValidVersion(version)) throw new InvalidOperationException("Unexpected update version.");
        return $"https://github.com/{Repository}/releases/tag/v{version}";
    }

    internal static async Task<string> ExpectedHash(UpdateOffer offer, CancellationToken cancel)
    {
        RequireNewer(offer.Version);
        string prefix = $"https://github.com/{Repository}/releases/download/v{offer.Version}/";
        if (offer.Package.AbsoluteUri != prefix + PackageName || offer.Checksum.AbsoluteUri != prefix + ChecksumName)
            throw new InvalidOperationException("The update comes from an unexpected address.");
        using var client = Client();
        using var response = await GetAsync(client, offer.Checksum, HttpCompletionOption.ResponseContentRead, cancel);
        response.EnsureSuccessStatusCode();
        return ParseChecksum(await response.Content.ReadAsStringAsync(cancel), PackageName)
            ?? throw new InvalidOperationException("The release has no valid SHA-256.");
    }

    internal static async Task<PreparedUpdate> PrepareAsync(UpdateOffer offer, IProgress<string>? progress, CancellationToken cancel)
    {
        RequirePublisher(offer.Version);
        progress?.Report("Reading the published checksum…");
        string expected = await ExpectedHash(offer, cancel);
        string work = Path.Combine(Path.GetTempPath(), "WinSteady-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        using var client = Client();
        string setup = Path.Combine(work, PackageName);
        progress?.Report("Downloading the update…");
        using (var response = await GetAsync(client, offer.Package, HttpCompletionOption.ResponseHeadersRead, cancel))
        {
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is > MaximumBytes) throw new InvalidOperationException("The update is larger than expected.");
            await using var source = await response.Content.ReadAsStreamAsync(cancel);
            await using var target = new FileStream(setup, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cancel)) > 0)
            {
                total += read;
                if (total > MaximumBytes) throw new InvalidOperationException("The update is larger than expected.");
                await target.WriteAsync(buffer.AsMemory(0, read), cancel);
            }
        }
        progress?.Report("Verifying the update…");
        var update = new PreparedUpdate(setup, expected, offer.Version);
        using var verifier = Verify(update, null);
        await verifier.WaitForExitAsync(cancel);
        if (verifier.ExitCode != 0)
            throw new InvalidOperationException("Could not verify the checksum, signed version or trusted publisher. The update was blocked.");
        return update;
    }

    static readonly string DeclinedFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinSteady", "update-declined.txt");

    // A version the installer could not apply (or the user refused) is not retried automatically, so it never asks on every start.
    internal static bool Declined(string version)
    {
        try { return File.Exists(DeclinedFile) && File.ReadAllText(DeclinedFile).Trim() == version; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    static readonly string? Publisher = typeof(Updater).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .SingleOrDefault(a => a.Key == "WinSteadyPublisherSha256")?.Value;

    internal static bool ValidHash(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
    internal static bool PublisherConfigured => ValidHash(Publisher);

    static void RequirePublisher(string version)
    {
        if (!PublisherConfigured) throw new InvalidOperationException("No trusted publisher is configured for this build.");
        RequireNewer(version);
    }

    static bool ValidVersion(string version) => version.Length <= 80 &&
        System.Text.RegularExpressions.Regex.IsMatch(version, @"\A[0-9]+\.[0-9]+\.[0-9]+(?:-[a-zA-Z0-9.-]+)?\z");

    internal static void RequireNewer(string version)
    {
        if (!ValidVersion(version) || !IsNewer(CurrentVersion(), version))
            throw new InvalidOperationException("Unexpected update version.");
    }

    // Both checks run in Windows PowerShell 5.1. The certificate hash comes only from this
    // assembly. Keep the setup open without write/delete sharing through the UAC launch.
    internal static string VerificationScript(PreparedUpdate update, string publisher, string? reopen)
    {
        if (!ValidHash(publisher) || !ValidHash(update.Sha256)) throw new InvalidOperationException("Invalid update identity.");
        static string Quote(string value) =>
            "([Text.Encoding]::Unicode.GetString([Convert]::FromBase64String('" +
            Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(value)) + "')))";
        string wait = reopen == null ? "" : $"Wait-Process -Id {Environment.ProcessId} -ErrorAction SilentlyContinue";
        string run = reopen == null ? "$code = 0" :
            "$code = (Start-Process -FilePath $setup -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART' -Verb RunAs -Wait -PassThru).ExitCode";
        string finish = reopen == null ? "" : $$"""
            if ($code -ne 0) {
                try {
                    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName({{Quote(DeclinedFile)}}))
                    [IO.File]::WriteAllText({{Quote(DeclinedFile)}}, {{Quote(update.Version)}})
                } catch {}
            }
            Start-Process -FilePath {{Quote(reopen)}}
            """;
        return $$"""
            $ErrorActionPreference = 'Stop'
            $env:PSModulePath = "$PSHOME\Modules"
            {{wait}}
            $code = 1
            $lock = $sha = $chain = $null
            try {
                $setup = {{Quote(update.Setup)}}
                $lock = [IO.File]::Open($setup, 'Open', 'Read', 'Read')
                $sha = [Security.Cryptography.SHA256]::Create()
                if ([BitConverter]::ToString($sha.ComputeHash($lock)).Replace('-', '') -ne '{{update.Sha256}}') { throw 'Checksum' }
                $sig = Microsoft.PowerShell.Security\Get-AuthenticodeSignature -LiteralPath $setup
                if ($sig.Status -ne 'Valid' -or $sig.SignatureType -ne 'Authenticode') { throw 'Signature' }
                $cert = $sig.SignerCertificate
                if ([BitConverter]::ToString($sha.ComputeHash($cert.RawData)).Replace('-', '') -ne '{{publisher}}') { throw 'Publisher' }
                $chain = [Security.Cryptography.X509Certificates.X509Chain]::new()
                $chain.ChainPolicy.RevocationMode = 'Online'
                $chain.ChainPolicy.RevocationFlag = 'ExcludeRoot'
                [void]$chain.ChainPolicy.ApplicationPolicy.Add([Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.3'))
                if (!$chain.Build($cert)) { throw 'Chain' }
                $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($setup)
                if ($info.ProductName -cne 'WinSteady' -or $info.ProductVersion -cne {{Quote(update.Version)}}) { throw 'Version' }
                {{run}}
            } catch { $code = 1 } finally {
                if ($chain) { $chain.Dispose() }
                if ($sha) { $sha.Dispose() }
                if ($lock) { $lock.Dispose() }
            }
            {{finish}}
            exit $code
            """;
    }

    static System.Diagnostics.Process Verify(PreparedUpdate update, string? reopen)
    {
        RequirePublisher(update.Version);
        WinSteady.Core.SecureStore.CheckPath(update.Setup);
        var script = VerificationScript(update, Publisher!, reopen);
        var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
            { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-EncodedCommand",
            Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script)) }) start.ArgumentList.Add(argument);
        start.Environment.Remove("PSModulePath");
        try { return System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("Publisher verification unavailable."); }
        catch (System.ComponentModel.Win32Exception ex) { throw new InvalidOperationException("Publisher verification unavailable.", ex); }
    }

    internal static void Restart(PreparedUpdate update)
    {
        using var launched = Verify(update, Environment.ProcessPath ?? throw new InvalidOperationException("The app path is unknown."));
    }
}
