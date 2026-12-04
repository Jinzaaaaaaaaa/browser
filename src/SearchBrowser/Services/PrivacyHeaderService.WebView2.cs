using Microsoft.Web.WebView2.Core;

namespace SearchBrowser.Services;

public static class WebView2PrivacyHeaderService
{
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
}
