using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SearchBrowser.Services;

public sealed record ReleaseCheckInfo(
    bool Success,
    bool UpdateAvailable,
    bool IsPlaceholderRepo,
    string Summary,
    string? LatestVersion = null,
    string? ReleasePageUrl = null,
    string? SetupDownloadUrl = null,
    string? PackageDownloadUrl = null,
    string? AndroidApkDownloadUrl = null)
{
    public string? PreferredAndroidUrl =>
        !string.IsNullOrWhiteSpace(AndroidApkDownloadUrl) ? AndroidApkDownloadUrl : ReleasePageUrl;
}

/// <summary>
/// Cross-platform GitHub Releases update checker shared by Xer Desktop and Xer Mobile.
/// </summary>
public static partial class ReleaseUpdateService
{
    public const string PlaceholderReleaseRepo = "YOUR_GITHUB_USERNAME/search-browser";
    private const int MaxReleaseResponseBytes = 2 * 1024 * 1024;

    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        UseCookies = false,
        Credentials = null
    })
    {
        Timeout = TimeSpan.FromSeconds(6)
    };

    [GeneratedRegex("^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$", RegexOptions.Compiled)]
    private static partial Regex RepoSlugRegex();

    public static string GetConfiguredReleaseRepository(Assembly? assembly = null)
    {
        var target = assembly ?? typeof(ReleaseUpdateService).Assembly;
        var attr = target
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => string.Equals(a.Key, "SearchBrowserReleaseRepo", StringComparison.OrdinalIgnoreCase));

        return string.IsNullOrWhiteSpace(attr?.Value)
            ? PlaceholderReleaseRepo
            : attr.Value.Trim();
    }

    public static bool IsPlaceholderReleaseRepository(string? repo) =>
        string.IsNullOrWhiteSpace(repo) ||
        string.Equals(repo.Trim(), PlaceholderReleaseRepo, StringComparison.OrdinalIgnoreCase);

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

    public static ReleaseCheckInfo ParseLatestReleaseJson(
        string json,
        string currentVersion = AppVersionInfo.CurrentVersion)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new ReleaseCheckInfo(false, false, false, "Empty response from GitHub Releases.");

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
            string? packageUrl = null;
            string? apkUrl = null;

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
                        setupUrl = url;
                    else if (string.Equals(name, "SearchBrowser-win-x64.zip", StringComparison.OrdinalIgnoreCase))
                        packageUrl = url;
                    else if (name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase) &&
                             (apkUrl == null || name.StartsWith("Xer-Android-", StringComparison.OrdinalIgnoreCase)))
                        apkUrl = url;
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

            return new ReleaseCheckInfo(
                true,
                updateAvailable,
                false,
                summary,
                label,
                htmlUrl,
                setupUrl,
                packageUrl,
                apkUrl);
        }
        catch (Exception ex)
        {
            return new ReleaseCheckInfo(false, false, false, $"Could not parse GitHub release response: {ex.Message}");
        }
    }

    public static async Task<ReleaseCheckInfo> CheckLatestReleaseAsync(
        string userAgentProduct = "Xer",
        Assembly? repoMetadataAssembly = null,
        CancellationToken ct = default)
    {
        var repo = GetConfiguredReleaseRepository(repoMetadataAssembly);
        if (IsPlaceholderReleaseRepository(repo))
        {
            return new ReleaseCheckInfo(
                false,
                false,
                true,
                $"Release repo placeholder ({repo}) is active — configure SearchBrowserReleaseRepo to enable release updates.");
        }

        if (!RepoSlugRegex().IsMatch(repo))
            return new ReleaseCheckInfo(false, false, false, $"Configured release repository '{repo}' is not valid.");

        try
        {
            using var req = new HttpRequestMessage(
                HttpMethod.Get,
                $"https://api.github.com/repos/{repo}/releases/latest");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            req.Headers.UserAgent.ParseAdd($"{userAgentProduct}/{AppVersionInfo.CurrentVersion}");

            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (resp.StatusCode == HttpStatusCode.NotFound)
                return new ReleaseCheckInfo(false, false, false, $"No GitHub releases published yet for '{repo}'.");

            if (!resp.IsSuccessStatusCode)
                return new ReleaseCheckInfo(false, false, false, $"GitHub Releases returned HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}).");

            if (resp.Content.Headers.ContentLength is long len && len > MaxReleaseResponseBytes)
                return new ReleaseCheckInfo(false, false, false, "GitHub Releases response exceeded maximum allowed size.");

            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            var bytes = await BoundedStreamReader.TryReadBytesAsync(stream, MaxReleaseResponseBytes, ct);
            if (bytes == null)
                return new ReleaseCheckInfo(false, false, false, "GitHub Releases response exceeded maximum allowed size.");

            return ParseLatestReleaseJson(Encoding.UTF8.GetString(bytes), AppVersionInfo.CurrentVersion);
        }
        catch (Exception ex)
        {
            return new ReleaseCheckInfo(false, false, false, $"Release check failed: {ex.Message}");
        }
    }
}
