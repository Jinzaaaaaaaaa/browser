using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xer.Mobile.Services;

public sealed record AndroidReleaseArtifact(Uri Url, long Size, string Sha256, string ReleaseNotes);

// GitHub HTTPS metadata authenticates the digest; installed APK signing identity is checked separately.
public static partial class AndroidReleaseCatalog
{
    public const long MaxApkBytes = 300L * 1024 * 1024;

    [GeneratedRegex("^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$")]
    private static partial Regex RepositoryPattern();

    public static bool IsRepository(string repository) => RepositoryPattern().IsMatch(repository) &&
        !repository.Contains("YOUR_GITHUB_USERNAME", StringComparison.OrdinalIgnoreCase);

    public static bool IsArtifactUrl(Uri uri, string repository) =>
        uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo) &&
        uri.Host == "github.com" && uri.AbsolutePath.StartsWith($"/{repository}/releases/download/", StringComparison.Ordinal) &&
        string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment);

    public static bool IsRedirectUrl(Uri uri) => uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort &&
        string.IsNullOrEmpty(uri.UserInfo) && uri.Host is "release-assets.githubusercontent.com" or "objects.githubusercontent.com";

    public static IReadOnlyList<AndroidReleaseArtifact> Parse(string json, string repository)
    {
        if (!IsRepository(repository)) throw new InvalidDataException("Update source not configured.");
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Invalid release metadata.");
        var results = new List<AndroidReleaseArtifact>();
        foreach (var release in document.RootElement.EnumerateArray())
        {
            if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()) continue;
            var notes = release.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.String
                ? body.GetString() ?? "" : "";
            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString() ?? "";
                if (!name.StartsWith("Xer-Android-", StringComparison.Ordinal) || !name.EndsWith(".apk", StringComparison.Ordinal)) continue;
                if (!Uri.TryCreate(asset.GetProperty("browser_download_url").GetString(), UriKind.Absolute, out var url) || !IsArtifactUrl(url, repository))
                    throw new InvalidDataException("Unexpected Android release download host or path.");
                long size = asset.GetProperty("size").GetInt64();
                var digest = asset.TryGetProperty("digest", out var digestValue) && digestValue.ValueKind == JsonValueKind.String
                    ? digestValue.GetString() ?? "" : "";
                if (size <= 0 || size > MaxApkBytes || !digest.StartsWith("sha256:", StringComparison.Ordinal) ||
                    digest.Length != 71 || !digest.AsSpan(7).ContainsOnlyHexDigits())
                    throw new InvalidDataException("Android release requires a valid size and authenticated SHA-256 digest from GitHub.");
                results.Add(new(url, size, digest[7..], notes));
            }
        }
        return results;
    }

    private static bool ContainsOnlyHexDigits(this ReadOnlySpan<char> value)
    {
        foreach (char c in value)
            if (!Uri.IsHexDigit(c)) return false;
        return true;
    }
}
