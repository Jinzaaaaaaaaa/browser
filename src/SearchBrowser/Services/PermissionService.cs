using System.Text;
using Microsoft.Web.WebView2.Core;
using SearchBrowser.Models;

namespace SearchBrowser.Services;

public sealed record SitePermissionRule(string Host, string PermissionKind, string Decision, string? SpaceId = null, bool IsLegacy = false);

/// <summary>
/// Manages persistent per-origin, per-Space WebView2 permission rules (Allow / Deny).
/// </summary>
public static class PermissionService
{
    private const string ScopedPrefix = "origin:";

    public static bool CanRequestPermission(string? requestUri, string? topLevelUri,
        CoreWebView2PermissionKind kind, bool isUserInitiated, bool isForeground)
    {
        var origin = NormalizeOrigin(requestUri);
        return isForeground && origin != null &&
               string.Equals(origin, NormalizeOrigin(topLevelUri), StringComparison.OrdinalIgnoreCase) &&
               (isUserInitiated || kind is CoreWebView2PermissionKind.Microphone or
                   CoreWebView2PermissionKind.Camera or CoreWebView2PermissionKind.Autoplay);
    }

    public static bool CanRequestScreenCapture(
        string? sourceFrameUri,
        string? topLevelUri,
        bool isForeground,
        AppSettings? settings = null,
        string? spaceId = null)
    {
        if (!isForeground)
            return false;

        var topOrigin = NormalizeOrigin(topLevelUri);
        if (topOrigin == null)
            return false;

        if (!string.IsNullOrWhiteSpace(sourceFrameUri))
        {
            var frameOrigin = NormalizeOrigin(sourceFrameUri);
            if (frameOrigin == null || !string.Equals(frameOrigin, topOrigin, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        if (settings != null && !string.IsNullOrWhiteSpace(spaceId))
        {
            var saved = GetDecision(topOrigin, "ScreenCapture", settings, spaceId);
            if (string.Equals(saved, "Deny", StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return true;
    }

    public static string? NormalizeOrigin(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo))
            return null;

        return new UriBuilder(uri.Scheme, uri.IdnHost, uri.IsDefaultPort ? -1 : uri.Port)
            .Uri.GetLeftPart(UriPartial.Authority);
    }

    public static string? GetDecision(string? origin, string permissionKind, AppSettings settings, string? spaceId = null)
    {
        var normalized = NormalizeOrigin(origin);
        if (normalized == null || string.IsNullOrWhiteSpace(spaceId) || string.IsNullOrWhiteSpace(permissionKind))
            return null;

        if (settings.SitePermissions != null &&
            settings.SitePermissions.TryGetValue(BuildKey(spaceId, normalized), out var rules) &&
            rules.TryGetValue(permissionKind, out var decision) &&
            (decision == "Allow" || decision == "Deny"))
            return decision;

        return null;
    }

    public static void SetDecision(string host, string permissionKind, string? decision, AppSettings settings, string? spaceId = null)
    {
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(permissionKind))
            return;

        // Old host-only rules remain visible and removable, but cannot become grants.
        string key;
        if (string.IsNullOrWhiteSpace(spaceId))
        {
            if (!string.IsNullOrWhiteSpace(decision))
                return;
            key = host;
        }
        else
        {
            var origin = NormalizeOrigin(host);
            if (origin == null)
                return;
            key = BuildKey(spaceId, origin);
        }

        settings.SitePermissions ??= new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(decision))
        {
            if (settings.SitePermissions.TryGetValue(key, out var existing))
            {
                existing.Remove(permissionKind);
                if (existing.Count == 0)
                    settings.SitePermissions.Remove(key);
            }
            return;
        }

        if (decision != "Allow" && decision != "Deny")
            return;

        if (!settings.SitePermissions.TryGetValue(key, out var map))
        {
            map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            settings.SitePermissions[key] = map;
        }
        map[permissionKind] = decision;
    }

    public static List<SitePermissionRule> GetAllRules(AppSettings settings)
    {
        if (settings.SitePermissions == null)
            return [];

        return settings.SitePermissions
            .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .SelectMany(kv => kv.Value.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Select(p =>
            {
                var scoped = TryReadKey(kv.Key, out var spaceId, out var origin);
                return new SitePermissionRule(scoped ? origin : kv.Key, p.Key, p.Value, scoped ? spaceId : null, !scoped);
            }))
            .ToList();
    }

    private static string BuildKey(string spaceId, string origin) =>
        ScopedPrefix + Convert.ToHexString(Encoding.UTF8.GetBytes(spaceId)) + "|" + origin;

    private static bool TryReadKey(string key, out string spaceId, out string origin)
    {
        spaceId = origin = string.Empty;
        if (!key.StartsWith(ScopedPrefix, StringComparison.Ordinal))
            return false;
        var separator = key.IndexOf('|', ScopedPrefix.Length);
        if (separator <= ScopedPrefix.Length)
            return false;
        try
        {
            spaceId = Encoding.UTF8.GetString(Convert.FromHexString(key[ScopedPrefix.Length..separator]));
            origin = NormalizeOrigin(key[(separator + 1)..]) ?? string.Empty;
            return !string.IsNullOrWhiteSpace(spaceId) && !string.IsNullOrEmpty(origin);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static string GetFriendlyName(CoreWebView2PermissionKind kind) => kind switch
    {
        CoreWebView2PermissionKind.Camera => "Camera",
        CoreWebView2PermissionKind.Microphone => "Microphone",
        CoreWebView2PermissionKind.Geolocation => "Location",
        CoreWebView2PermissionKind.Notifications => "Notifications",
        CoreWebView2PermissionKind.OtherSensors => "Motion & Sensors",
        CoreWebView2PermissionKind.ClipboardRead => "Clipboard",
        CoreWebView2PermissionKind.MultipleAutomaticDownloads => "Automatic Downloads",
        CoreWebView2PermissionKind.FileReadWrite => "File Read/Write",
        CoreWebView2PermissionKind.Autoplay => "Media Autoplay",
        CoreWebView2PermissionKind.LocalFonts => "Local Fonts",
        CoreWebView2PermissionKind.MidiSystemExclusiveMessages => "MIDI Devices",
        CoreWebView2PermissionKind.WindowManagement => "Window Management",
        CoreWebView2PermissionKind.PersistentStorage => "Persistent Storage",
        _ => kind.ToString()
    };
}
