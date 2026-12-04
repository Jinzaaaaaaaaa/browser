using System.IO;
using System.Net;
using System.Net.Sockets;
using SearchBrowser.Models;

namespace SearchBrowser.Services;

/// <summary>
/// Strips known URL tracking query parameters and upgrades plain HTTP URLs to HTTPS when enabled.
/// </summary>
public static class UrlPrivacyService
{
    private static readonly HashSet<string> ExactTrackingParams = new(StringComparer.OrdinalIgnoreCase)
    {
        "fbclid", "gclid", "dclid", "gbraid", "wbraid", "msclkid", "yclid",
        "mc_cid", "mc_eid", "igshid", "igsh", "si", "ref_src", "ref_url",
        "spm", "vero_id", "_hsenc", "_hsmi", "mkt_tok", "oly_enc_id",
        "oly_anon_id", "wickedid", "twclid", "ttclid", "s_cid", "rb_clickid",
        "guccounter", "guce_referrer", "guce_referrer_sig", "icid", "ncid"
    };

    private static readonly string[] TrackingParamPrefixes =
    [
        "utm_", "ga_", "hsa_"
    ];

    public static string CleanUrl(
        string url,
        AppSettings settings,
        out bool wasModified,
        out bool upgradedToHttps)
    {
        wasModified = false;
        upgradedToHttps = false;

        if (string.IsNullOrWhiteSpace(url))
            return url;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return url;

        if (!uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) &&
            !uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
        {
            return url;
        }

        string targetScheme = uri.Scheme.ToLowerInvariant();
        int targetPort = uri.Port;

        if (settings.HttpsOnlyMode &&
            uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) &&
            !IsLocalOrPrivateHost(uri.Host) &&
            !AdBlockService.IsAllowlisted(uri.Host, settings.HttpAllowlist))
        {
            targetScheme = "https";
            if (uri.IsDefaultPort || uri.Port == 80)
                targetPort = -1;
            upgradedToHttps = true;
            wasModified = true;
        }

        var rawQuery = uri.Query;
        string nextQuery = rawQuery;

        if (settings.StripTrackingParams && rawQuery.Length > 1)
        {
            nextQuery = StripTrackingQuerySegments(rawQuery, out bool strippedAny);
            if (strippedAny)
                wasModified = true;
        }

        if (!wasModified)
            return url;

        var builder = new UriBuilder(uri)
        {
            Scheme = targetScheme,
            Port = targetPort
        };

        // Preserve exact remaining query parameters and fragment without double-escaping
        var baseUriPart = builder.Uri.GetLeftPart(UriPartial.Path);
        return $"{baseUriPart}{nextQuery}{uri.Fragment}";
    }

    public static string StripTrackingQuerySegments(string rawQuery, out bool strippedAny)
    {
        strippedAny = false;
        if (string.IsNullOrEmpty(rawQuery) || rawQuery.Length <= 1)
            return rawQuery;

        var segments = rawQuery[1..].Split('&', StringSplitOptions.RemoveEmptyEntries);
        var kept = new List<string>(segments.Length);
        foreach (var segment in segments)
        {
            int eq = segment.IndexOf('=');
            var rawKey = eq >= 0 ? segment[..eq] : segment;
            var decodedKey = Uri.UnescapeDataString(rawKey.Replace('+', ' '));
            if (IsTrackingParam(decodedKey))
            {
                strippedAny = true;
                continue;
            }
            kept.Add(segment);
        }

        return strippedAny
            ? (kept.Count > 0 ? "?" + string.Join("&", kept) : string.Empty)
            : rawQuery;
    }

    public static bool IsTrackingParam(string key)
    {
        if (string.IsNullOrEmpty(key))
            return false;

        if (ExactTrackingParams.Contains(key))
            return true;

        foreach (var prefix in TrackingParamPrefixes)
        {
            if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static readonly HashSet<string> DownloadOnlyExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".rar", ".7z", ".tar", ".gz", ".tgz", ".bz2", ".tbz2", ".xz", ".txz", ".zst", ".lzma",
        ".cab", ".iso", ".img", ".dmg", ".vhd", ".vhdx", ".wim",
        ".exe", ".msi", ".msp", ".msix", ".msixbundle", ".appx", ".appxbundle",
        ".pkg", ".deb", ".rpm", ".apk", ".apkm", ".xapk", ".aab", ".ipa", ".appimage", ".run",
        ".jar", ".war", ".nupkg", ".whl", ".vsix", ".crx", ".xpi", ".bin", ".torrent"
    };

    public static bool IsLikelyDownloadUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;

        if (!uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var ext = Path.GetExtension(uri.AbsolutePath);
        if (!string.IsNullOrEmpty(ext) && DownloadOnlyExtensions.Contains(ext))
            return true;

        var query = uri.Query;
        if (query.Length <= 1)
            return false;

        foreach (var segment in query[1..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = segment.IndexOf('=');
            var rawKey = eq >= 0 ? segment[..eq] : segment;
            var key = Uri.UnescapeDataString(rawKey.Replace('+', ' '));
            var val = eq >= 0 ? Uri.UnescapeDataString(segment[(eq + 1)..].Replace('+', ' ')) : string.Empty;

            if ((key.Equals("response-content-disposition", StringComparison.OrdinalIgnoreCase) ||
                 key.Equals("content-disposition", StringComparison.OrdinalIgnoreCase) ||
                 key.Equals("rscd", StringComparison.OrdinalIgnoreCase)) &&
                val.TrimStart().StartsWith("attachment", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (key.Equals("download", StringComparison.OrdinalIgnoreCase) &&
                (val == "1" || val.Equals("true", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsLocalOrPrivateHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return true;

        var trimmed = host.Trim().Trim('[', ']');
        if (trimmed.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            trimmed.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            trimmed.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (IPAddress.TryParse(trimmed, out var ip))
        {
            if (IPAddress.IsLoopback(ip))
                return true;

            if (ip.AddressFamily == AddressFamily.InterNetwork)
            {
                var b = ip.GetAddressBytes();
                if (b[0] == 10 || b[0] == 127)
                    return true;
                if (b[0] == 192 && b[1] == 168)
                    return true;
                if (b[0] == 172 && b[1] is >= 16 and <= 31)
                    return true;
                if (b[0] == 169 && b[1] == 254)
                    return true;
            }
            else if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal)
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsSafeHttpUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
        !string.IsNullOrEmpty(uri.Host) &&
        string.IsNullOrEmpty(uri.UserInfo);

    public static bool IsSafePopupUrl(string? value) =>
        value != null && value.Length <= 8192 &&
        (value.Length == 0 || value.Equals("about:blank", StringComparison.OrdinalIgnoreCase) || IsSafeHttpUrl(value));

    public static bool IsSafeTopLevelNavigationUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 8192)
            return false;

        var url = value.Trim();
        if (url.Equals("search://newtab", StringComparison.OrdinalIgnoreCase))
            return true;
        if (url.StartsWith("search://", StringComparison.OrdinalIgnoreCase))
            return false;
        if (url.StartsWith("view-source:", StringComparison.OrdinalIgnoreCase))
            return IsSafeTopLevelNavigationUrl(url["view-source:".Length..]);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;

        if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            return !string.IsNullOrEmpty(uri.Host) && string.IsNullOrEmpty(uri.UserInfo);
        if (uri.Scheme == Uri.UriSchemeFile)
            return string.IsNullOrEmpty(uri.UserInfo);
        return uri.Scheme.Equals("about", StringComparison.OrdinalIgnoreCase) &&
               url.Equals("about:blank", StringComparison.OrdinalIgnoreCase);
    }
}
