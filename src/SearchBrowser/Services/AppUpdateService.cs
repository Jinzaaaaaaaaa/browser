using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using SearchBrowser.Views;

namespace SearchBrowser.Services;

/// <summary>
/// Runtime version/packaging diagnostics, manual GitHub Releases check, and upstream Search check.
/// </summary>
public static class AppUpdateService
{
    public const string CurrentVersion = AppVersionInfo.CurrentVersion;
    public const string PlaceholderReleaseRepo = "YOUR_GITHUB_USERNAME/search-browser";

    private static readonly Regex RepoSlugRegex = new(
        "^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$",
        RegexOptions.Compiled);

    public sealed record UpstreamCheckResult(
        bool Success,
        string Summary,
        string? CommitSha = null,
        DateTime? CommitDateUtc = null);

    public sealed record ReleaseCheckResult(
        bool Success,
        bool UpdateAvailable,
        bool IsPlaceholderRepo,
        string Summary,
        string? LatestVersion = null,
        string? ReleasePageUrl = null,
        string? SetupDownloadUrl = null,
        string? PackageDownloadUrl = null,
        string? SetupSha256 = null);

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };

    public static string GetWebView2RuntimeVersion()
    {
        try
        {
            return CoreWebView2Environment.GetAvailableBrowserVersionString() ?? "Unknown";
        }
        catch
        {
            return "Unknown";
        }
    }

    public static bool IsSlimBuild()
    {
        return !File.Exists(Path.Combine(AppContext.BaseDirectory, "coreclr.dll"));
    }

    public static string? FindBuildScriptPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 6 && dir != null; i++)
        {
            var candidate = Path.Combine(dir.FullName, "build.ps1");
            if (File.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        return null;
    }

    public static UpstreamCheckResult ParseLatestCommitJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new UpstreamCheckResult(false, "Empty response from GitHub.");

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
                return new UpstreamCheckResult(false, "No commits returned from upstream repository.");

            var first = doc.RootElement[0];
            var fullSha = first.TryGetProperty("sha", out var shaProp) ? shaProp.GetString() : null;
            var shortSha = !string.IsNullOrWhiteSpace(fullSha) && fullSha.Length >= 7 ? fullSha[..7] : fullSha ?? "unknown";

            string msg = "Commit";
            DateTime? dateUtc = null;
            if (first.TryGetProperty("commit", out var commitObj))
            {
                if (commitObj.TryGetProperty("message", out var msgProp) && msgProp.GetString() is { } rawMsg)
                {
                    int nl = rawMsg.IndexOfAny(['\r', '\n']);
                    msg = (nl >= 0 ? rawMsg[..nl] : rawMsg).Trim();
                }

                if (commitObj.TryGetProperty("committer", out var committer) &&
                    committer.TryGetProperty("date", out var dateProp) &&
                    dateProp.TryGetDateTime(out var parsed))
                {
                    dateUtc = parsed.ToUniversalTime();
                }
            }

            var dateLabel = dateUtc?.ToString("yyyy-MM-dd") ?? "recent";
            return new UpstreamCheckResult(
                true,
                $"Upstream driceroland/Search latest ({dateLabel} · {shortSha}): {msg}",
                shortSha,
                dateUtc);
        }
        catch (Exception ex)
        {
            return new UpstreamCheckResult(false, $"Could not parse GitHub response: {ex.Message}");
        }
    }

    public static async Task<UpstreamCheckResult> CheckUpstreamSearchRepoAsync(CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(
                HttpMethod.Get,
                "https://api.github.com/repos/driceroland/Search/commits?per_page=1");
            req.Headers.UserAgent.ParseAdd($"SearchBrowser-Windows/{CurrentVersion}");

            using var resp = await Http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
                return new UpstreamCheckResult(false, $"GitHub returned HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}).");

            var json = await resp.Content.ReadAsStringAsync(ct);
            return ParseLatestCommitJson(json);
        }
        catch (Exception ex)
        {
            return new UpstreamCheckResult(false, $"Update check failed: {ex.Message}");
        }
    }

    public static string GetConfiguredReleaseRepository()
    {
        var attr = typeof(AppUpdateService).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => string.Equals(a.Key, "SearchBrowserReleaseRepo", StringComparison.OrdinalIgnoreCase));

        return string.IsNullOrWhiteSpace(attr?.Value)
            ? PlaceholderReleaseRepo
            : attr.Value.Trim();
    }

    public static bool IsPlaceholderReleaseRepository(string? repo) =>
        string.IsNullOrWhiteSpace(repo) ||
        string.Equals(repo.Trim(), PlaceholderReleaseRepo, StringComparison.OrdinalIgnoreCase);

    public static string? FindInstalledSetupPath()
    {
        foreach (var adjacent in new[] { Path.Combine(AppContext.BaseDirectory, "SearchBrowserSetup.exe"), Path.Combine(AppContext.BaseDirectory, "release", "SearchBrowserSetup.exe") })
            if (SupportsInPlaceUpdate(adjacent)) return adjacent;
        var setupPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SearchBrowser",
            "SearchBrowserSetup.exe");
        return SupportsInPlaceUpdate(setupPath) ? setupPath : null;
    }

    private static bool SupportsInPlaceUpdate(string path)
    {
        try { return File.Exists(path) && TryParseVersionTag(FileVersionInfo.GetVersionInfo(path).ProductVersion, out var version) && version >= new Version(1, 4, 10); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception) { return false; }
    }

    public static bool TryParseVersionTag(string? raw, out Version version)
    {
        version = new Version(0, 0);
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var cleaned = raw.Trim().TrimStart('v', 'V');
        var dashIdx = cleaned.IndexOfAny(['-', '+']);
        if (dashIdx >= 0)
            cleaned = cleaned[..dashIdx];

        return Version.TryParse(cleaned, out version!);
    }

    public static ReleaseCheckResult ParseLatestReleaseJson(string json, string currentVersion = CurrentVersion)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new ReleaseCheckResult(false, false, false, "Empty response from GitHub Releases.");

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tagName = root.TryGetProperty("tag_name", out var tagProp)
                ? tagProp.GetString()?.Trim() ?? string.Empty
                : string.Empty;
            var htmlUrl = root.TryGetProperty("html_url", out var htmlProp)
                ? htmlProp.GetString()?.Trim()
                : null;

            string? setupUrl = null;
            string? setupSha256 = null;
            string? packageUrl = null;

            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : null;
                    var url = asset.TryGetProperty("browser_download_url", out var urlProp) ? urlProp.GetString() : null;
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
                        continue;

                    if (!Uri.TryCreate(url, UriKind.Absolute, out var parsedUrl) ||
                        !string.Equals(parsedUrl.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (string.Equals(name, "SearchBrowserSetup.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        setupUrl = url;
                        var digest = asset.TryGetProperty("digest", out var digestProp) && digestProp.ValueKind == JsonValueKind.String ? digestProp.GetString() : null;
                        if (digest?.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) == true)
                            setupSha256 = digest[7..];
                    }
                    else if (string.Equals(name, "SearchBrowser-win-x64.zip", StringComparison.OrdinalIgnoreCase))
                        packageUrl = url;
                }
            }

            if (string.IsNullOrWhiteSpace(htmlUrl) ||
                !Uri.TryCreate(htmlUrl, UriKind.Absolute, out var parsedHtml) ||
                !string.Equals(parsedHtml.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                htmlUrl = null;
            }

            bool updateAvailable = TryParseVersionTag(tagName, out var latestVer) &&
                                   TryParseVersionTag(currentVersion, out var currentVer) &&
                                   latestVer > currentVer;

            var label = string.IsNullOrWhiteSpace(tagName) ? "latest release" : tagName;
            var summary = updateAvailable
                ? $"Update available: {label} (current v{currentVersion})."
                : $"You are up to date (v{currentVersion}, latest release {label}).";

            return new ReleaseCheckResult(
                true,
                updateAvailable,
                false,
                summary,
                label,
                htmlUrl,
                setupUrl,
                packageUrl,
                setupSha256);
        }
        catch (Exception ex)
        {
            return new ReleaseCheckResult(false, false, false, $"Could not parse GitHub release response: {ex.Message}");
        }
    }

    public static async Task<ReleaseCheckResult> CheckLatestReleaseAsync(CancellationToken ct = default)
    {
        var repo = GetConfiguredReleaseRepository();
        if (IsPlaceholderReleaseRepository(repo))
        {
            return new ReleaseCheckResult(
                false,
                false,
                true,
                $"Release repo placeholder ({repo}) is active — build with -GitHubRepo \"owner/repo\" to enable friend/in-app release updates.");
        }

        if (!RepoSlugRegex.IsMatch(repo))
            return new ReleaseCheckResult(false, false, false, $"Configured release repository '{repo}' is not valid.");

        try
        {
            using var req = new HttpRequestMessage(
                HttpMethod.Get,
                $"https://api.github.com/repos/{repo}/releases/latest");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            req.Headers.UserAgent.ParseAdd($"SearchBrowser-Windows/{CurrentVersion}");

            using var resp = await Http.SendAsync(req, ct);
            if (resp.StatusCode == HttpStatusCode.NotFound)
                return new ReleaseCheckResult(false, false, false, $"No GitHub releases published yet for '{repo}'.");

            if (!resp.IsSuccessStatusCode)
                return new ReleaseCheckResult(false, false, false, $"GitHub Releases returned HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}).");

            var json = await resp.Content.ReadAsStringAsync(ct);
            return ParseLatestReleaseJson(json, CurrentVersion);
        }
        catch (Exception ex)
        {
            return new ReleaseCheckResult(false, false, false, $"Release check failed: {ex.Message}");
        }
    }

    private static bool _updateInProgress;
    private static readonly HttpClient SetupHttp = new(new SocketsHttpHandler { UseCookies = false, Credentials = null }) { Timeout = TimeSpan.FromMinutes(5) };

    public static bool CanDownloadSetup(ReleaseCheckResult release)
    {
        if (!release.Success || !release.UpdateAvailable || !TryParseVersionTag(release.LatestVersion, out _) ||
            release.SetupSha256 is not { Length: 64 } digest || !digest.All(Uri.IsHexDigit) ||
            !Uri.TryCreate(release.SetupDownloadUrl, UriKind.Absolute, out var url)) return false;
        var expected = $"https://github.com/{GetConfiguredReleaseRepository()}/releases/download/{Uri.EscapeDataString(release.LatestVersion!)}/SearchBrowserSetup.exe";
        return string.Equals(url.AbsoluteUri, expected, StringComparison.Ordinal);
    }

    internal static async Task DownloadVerifiedSetupAsync(HttpClient client, Uri url, string digest, string path, CancellationToken token)
    {
        const long limit = 256L * 1024 * 1024;
        bool created = false, verified = false;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd($"Xer-Windows/{CurrentVersion}");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            var destination = response.RequestMessage?.RequestUri ?? url;
            if (destination.Scheme != "https" || (destination.Host != "github.com" && destination.Host != "release-assets.githubusercontent.com" && destination.Host != "objects.githubusercontent.com"))
                throw new InvalidDataException("The update download redirected outside the official release host.");
            if (response.Content.Headers.ContentLength is > limit or 0) throw new InvalidDataException("The update installer has an invalid size.");
            await using var input = await response.Content.ReadAsStreamAsync(token);
            await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                created = true;
                byte[] buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, token)) > 0)
                {
                    total += read;
                    if (total > limit) throw new InvalidDataException("The update installer exceeds the supported size.");
                    await output.WriteAsync(buffer.AsMemory(0, read), token);
                }
                if (total == 0) throw new InvalidDataException("The update installer is empty.");
            }
            await using var file = File.OpenRead(path);
            var actual = await SHA256.HashDataAsync(file, token);
            if (!CryptographicOperations.FixedTimeEquals(actual, Convert.FromHexString(digest)))
                throw new InvalidDataException("The update installer failed SHA-256 verification.");
            verified = true;
        }
        finally { if (created && !verified) File.Delete(path); }
    }

    public static async Task LaunchReleaseUpdateAsync(
        Window owner,
        App app,
        ReleaseCheckResult release,
        Action<string>? reportStatus = null)
    {
        if (_updateInProgress || !release.Success || !release.UpdateAvailable) return;
        _updateInProgress = true;
        try
        {
            var setupPath = FindInstalledSetupPath();
            if (setupPath == null && !CanDownloadSetup(release))
                throw new InvalidDataException("This release has no verifiable Windows installer. The publisher must attach SearchBrowserSetup.exe with its GitHub SHA-256 digest.");
            var versionLabel = release.LatestVersion ?? "latest release";
            if (!SearchDialogWindow.Confirm(
                    owner,
                    "Install Update",
                    $"Download and install {versionLabel}? Xer will close after the installer is ready. Your browser data will be kept.",
                    confirmLabel: "Update",
                    cancelLabel: "Cancel",
                    eyebrow: "UPDATE"))
                return;
            if (setupPath == null)
            {
                reportStatus?.Invoke("Downloading update…");
                var directory = Path.Combine(app.Storage.DataDirectory, "UpdateCache", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(directory);
                setupPath = Path.Combine(directory, "SearchBrowserSetup.exe");
                await DownloadVerifiedSetupAsync(SetupHttp, new Uri(release.SetupDownloadUrl!), release.SetupSha256!, setupPath, CancellationToken.None);
                if (!SupportsInPlaceUpdate(setupPath)) throw new InvalidDataException("This installer does not support preserving an in-place Xer installation. Installer v1.4.10 or newer is required.");
            }
            else
            {
                // Run outside application binaries so an adjacent installer can also be updated.
                var directory = Path.Combine(app.Storage.DataDirectory, "UpdateCache", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(directory);
                var stagedSetup = Path.Combine(directory, "SearchBrowserSetup.exe");
                File.Copy(setupPath, stagedSetup);
                setupPath = stagedSetup;
            }
            reportStatus?.Invoke("Starting installer…");
            app.FlushPendingStorageWrites();
            app.Storage.SaveSession(app.Session);
            if (!app.Storage.SaveSettings(app.Settings)) throw new IOException("Settings could not be saved. Xer has not closed.");
            var start = new ProcessStartInfo(setupPath) { UseShellExecute = true };
            start.ArgumentList.Add("--update");
            start.ArgumentList.Add("--update-directory");
            start.ArgumentList.Add(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
            start.ArgumentList.Add("--data-directory");
            start.ArgumentList.Add(app.Storage.DataDirectory);
            if (Process.Start(start) == null)
                throw new IOException("The update installer could not be started.");
            Application.Current.Shutdown();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            SearchDialogWindow.ShowNotice(owner, "Update could not start", ex.Message);
        }
        finally { _updateInProgress = false; reportStatus?.Invoke("Update"); }
    }
}
