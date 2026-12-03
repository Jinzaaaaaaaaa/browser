using Microsoft.Web.WebView2.Core;

namespace SearchBrowser.Services;

/// <summary>
/// Helpers for request-header privacy controls, tracking prevention levels, and sanitized proxy/DoH config.
/// </summary>
public static class PrivacyHeaderService
{
    public const string Quad9DohTemplate = "https://dns.quad9.net/dns-query";
    public const string CloudflareDohTemplate = "https://cloudflare-dns.com/dns-query";
    public const string MullvadDohTemplate = "https://dns.mullvad.net/dns-query";

    public static CoreWebView2TrackingPreventionLevel ParseTrackingPreventionLevel(string? level)
    {
        return level?.Trim() switch
        {
            var l when string.Equals(l, "None", StringComparison.OrdinalIgnoreCase) => CoreWebView2TrackingPreventionLevel.None,
            var l when string.Equals(l, "Basic", StringComparison.OrdinalIgnoreCase) => CoreWebView2TrackingPreventionLevel.Basic,
            var l when string.Equals(l, "Strict", StringComparison.OrdinalIgnoreCase) => CoreWebView2TrackingPreventionLevel.Strict,
            _ => CoreWebView2TrackingPreventionLevel.Balanced
        };
    }

    public static bool ShouldStripReferer(string? requestUri, string? refererUri, string? pageHost = null)
    {
        if (string.IsNullOrWhiteSpace(requestUri) || string.IsNullOrWhiteSpace(refererUri))
            return false;

        if (!TryParseHttpUri(requestUri, out var reqUri))
            return false;

        return ShouldStripReferer(reqUri, refererUri, pageHost);
    }

    internal static bool ShouldStripReferer(Uri reqUri, string? refererUri, string? pageHost = null)
    {
        if (string.IsNullOrWhiteSpace(refererUri) ||
            (!reqUri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
             !reqUri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) ||
            !TryParseHttpUri(refererUri, out var refUri))
        {
            return false;
        }

        var reqHost = reqUri.Host;
        var refHost = !string.IsNullOrWhiteSpace(refUri.Host) ? refUri.Host : pageHost;
        if (string.IsNullOrWhiteSpace(reqHost) || string.IsNullOrWhiteSpace(refHost))
            return false;

        if (IsYouTubeVideoPlaybackRequest(reqUri, refHost))
            return false;

        return !AdBlockService.IsSameSiteOrSubdomain(reqHost, refHost);
    }

    /// <summary>
    /// For cross-site requests (excluding YouTube media playback), returns an origin-only
    /// Referer ("scheme://host[:port]/") instead of the full URL path so third-party video
    /// embed servers and CDN hotlink checks succeed without leaking path or query state.
    /// </summary>
    public static string? TrimCrossSiteRefererToOrigin(string? requestUri, string? refererUri, string? pageHost = null)
    {
        if (string.IsNullOrWhiteSpace(requestUri) || !TryParseHttpUri(requestUri, out var reqUri))
            return null;

        return TrimCrossSiteRefererToOrigin(reqUri, refererUri, pageHost);
    }

    internal static string? TrimCrossSiteRefererToOrigin(Uri reqUri, string? refererUri, string? pageHost = null)
    {
        if (!ShouldStripReferer(reqUri, refererUri, pageHost))
            return null;

        if (string.IsNullOrWhiteSpace(refererUri) || !TryParseHttpUri(refererUri, out var refUri))
            return null;

        return refUri.GetLeftPart(UriPartial.Authority) + "/";
    }

    private static bool IsYouTubeVideoPlaybackRequest(Uri requestUri, string referrerHost) =>
        requestUri.AbsolutePath.StartsWith("/videoplayback", StringComparison.OrdinalIgnoreCase) &&
        AdBlockService.IsSameSiteOrSubdomain(requestUri.Host, "googlevideo.com") &&
        (AdBlockService.IsSameSiteOrSubdomain(referrerHost, "youtube.com") ||
         AdBlockService.IsSameSiteOrSubdomain(referrerHost, "youtube-nocookie.com"));

    public static string SanitizeProxyServer(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var trimmed = raw.Trim();
        if (ContainsUnsafeCliChars(trimmed) || trimmed.Contains(';'))
            return string.Empty;

        if (trimmed.Contains("://", StringComparison.Ordinal))
        {
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
                return string.Empty;

            if (!string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(uri.Scheme, "socks4", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(uri.Scheme, "socks5", StringComparison.OrdinalIgnoreCase))
            {
                return string.Empty;
            }

            return string.IsNullOrWhiteSpace(uri.Host) ? string.Empty : trimmed;
        }

        // Bare host:port
        int colonIdx = trimmed.LastIndexOf(':');
        if (colonIdx <= 0 || colonIdx == trimmed.Length - 1)
            return string.Empty;

        var host = trimmed[..colonIdx];
        var portStr = trimmed[(colonIdx + 1)..];
        if (!int.TryParse(portStr, out int port) || port < 1 || port > 65535)
            return string.Empty;

        if (host.IndexOfAny(['/', '\\', '?', '#', '=', '@']) >= 0)
            return string.Empty;

        if (host.StartsWith('[') && host.EndsWith(']') && host.Length > 2)
            return trimmed;

        return Uri.CheckHostName(host) != UriHostNameType.Unknown ? trimmed : string.Empty;
    }

    public static string SanitizeDohTemplate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var trimmed = raw.Trim();
        if (ContainsUnsafeCliChars(trimmed) || trimmed.Contains(';'))
            return string.Empty;

        int templateBrace = trimmed.IndexOf('{');
        var basePart = templateBrace >= 0 ? trimmed[..templateBrace] : trimmed;
        if (!Uri.TryCreate(basePart, UriKind.Absolute, out var uri))
            return string.Empty;

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(uri.Host))
        {
            return string.Empty;
        }

        return trimmed;
    }

    public static string BuildGpcScript(bool enabled)
    {
        var flag = enabled ? "true" : "false";
        return $$"""
            (() => {
                window.__searchGpcEnabled = {{flag}};
                try {
                    Object.defineProperty(Navigator.prototype, 'globalPrivacyControl', {
                        get: () => !!window.__searchGpcEnabled,
                        configurable: true
                    });
                } catch {}
            })();
            """;
    }

    private static bool TryParseHttpUri(string value, out Uri uri)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out uri!))
            return false;

        return string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
    }

    private static bool ContainsUnsafeCliChars(string value)
    {
        foreach (char ch in value)
        {
            if (char.IsWhiteSpace(ch) || char.IsControl(ch) || ch is '"' or '\'')
                return true;
        }
        return false;
    }
}
