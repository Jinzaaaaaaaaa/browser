using SearchBrowser.Models;

namespace SearchBrowser.Services;

/// <summary>
/// Manages persistent per-site Shield modes and cookie-banner overrides with backward-compatible allowlist sync.
/// </summary>
public static class SiteShieldModeStore
{
    public const int CurrentMigrationVersion = 1;

    public static SiteShieldMode GetMode(AppSettings settings, string? host)
    {
        if (settings == null)
            return SiteShieldMode.Standard;

        if (!settings.AdBlockEnabled && !settings.TrackerBlockEnabled)
            return SiteShieldMode.Off;

        var normalized = NormalizeKey(host);
        if (!string.IsNullOrEmpty(normalized))
        {
            if (settings.SiteShieldModes != null && TryMatchHost(settings.SiteShieldModes, normalized, out var configured))
                return configured;

            if (AdBlockService.IsAllowlisted(normalized, settings.AdBlockAllowlist))
                return SiteShieldMode.Off;
        }

        return Enum.IsDefined(settings.DefaultShieldMode)
            ? settings.DefaultShieldMode
            : SiteShieldMode.Standard;
    }

    public static void SetMode(AppSettings settings, string? host, SiteShieldMode mode)
    {
        if (settings == null)
            return;

        var normalized = NormalizeKey(host);
        if (string.IsNullOrEmpty(normalized))
            return;

        settings.SiteShieldModes ??= new Dictionary<string, SiteShieldMode>(StringComparer.OrdinalIgnoreCase);
        settings.AdBlockAllowlist ??= [];

        settings.SiteShieldModes[normalized] = mode;

        if (mode == SiteShieldMode.Off)
        {
            if (!settings.AdBlockAllowlist.Any(d => string.Equals(AdBlockService.NormalizeHost(d), normalized, StringComparison.OrdinalIgnoreCase)))
                settings.AdBlockAllowlist.Add(normalized);
        }
        else
        {
            settings.AdBlockAllowlist.RemoveAll(d => string.Equals(AdBlockService.NormalizeHost(d), normalized, StringComparison.OrdinalIgnoreCase));
        }
    }

    public static bool ShouldHideCookieBanners(AppSettings settings, string? host, SiteShieldMode effectiveMode)
    {
        if (settings == null || effectiveMode is SiteShieldMode.Off or SiteShieldMode.Compatible)
            return false;

        var normalized = NormalizeKey(host);
        if (!string.IsNullOrEmpty(normalized) &&
            settings.SiteCookieBannerOverrides != null &&
            TryMatchHost(settings.SiteCookieBannerOverrides, normalized, out var overrideValue))
        {
            return overrideValue;
        }

        return settings.BlockCookieBanners;
    }

    public static void SetCookieBannerOverride(AppSettings settings, string? host, bool? enabled)
    {
        if (settings == null)
            return;

        var normalized = NormalizeKey(host);
        if (string.IsNullOrEmpty(normalized))
            return;

        settings.SiteCookieBannerOverrides ??= new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        if (enabled.HasValue)
            settings.SiteCookieBannerOverrides[normalized] = enabled.Value;
        else
            settings.SiteCookieBannerOverrides.Remove(normalized);
    }

    /// <summary>
    /// Idempotently migrates legacy allowlist entries and normalizes per-site mode dictionaries
    /// without overwriting explicit or ambiguous legacy user settings.
    /// </summary>
    public static void MigrateLegacySettings(AppSettings settings)
    {
        if (settings == null)
            return;

        var normalizedModes = new Dictionary<string, SiteShieldMode>(StringComparer.OrdinalIgnoreCase);
        if (settings.SiteShieldModes != null)
        {
            foreach (var kv in settings.SiteShieldModes)
            {
                var key = NormalizeKey(kv.Key);
                if (!string.IsNullOrEmpty(key) && Enum.IsDefined(kv.Value))
                    normalizedModes[key] = kv.Value;
            }
        }

        if (settings.AdBlockAllowlist != null)
        {
            foreach (var entry in settings.AdBlockAllowlist)
            {
                var key = NormalizeKey(entry);
                if (!string.IsNullOrEmpty(key) && !normalizedModes.ContainsKey(key))
                    normalizedModes[key] = SiteShieldMode.Off;
            }
        }

        settings.SiteShieldModes = normalizedModes;

        var normalizedCookieOverrides = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        if (settings.SiteCookieBannerOverrides != null)
        {
            foreach (var kv in settings.SiteCookieBannerOverrides)
            {
                var key = NormalizeKey(kv.Key);
                if (!string.IsNullOrEmpty(key))
                    normalizedCookieOverrides[key] = kv.Value;
            }
        }
        settings.SiteCookieBannerOverrides = normalizedCookieOverrides;

        if (!Enum.IsDefined(settings.DefaultShieldMode))
            settings.DefaultShieldMode = SiteShieldMode.Standard;

        if (settings.ShieldPolicyVersion < CurrentMigrationVersion)
            settings.ShieldPolicyVersion = CurrentMigrationVersion;
    }

    internal static string NormalizeKey(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return string.Empty;

        if (Uri.TryCreate(host, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
            host = uri.Host;

        return AdBlockService.NormalizeHost(host);
    }

    internal static bool TryMatchHost<TValue>(Dictionary<string, TValue> map, string normalizedHost, out TValue value)
    {
        if (map.TryGetValue(normalizedHost, out value!))
            return true;

        int dot = normalizedHost.IndexOf('.');
        while (dot > 0 && dot < normalizedHost.Length - 1)
        {
            var parent = normalizedHost[(dot + 1)..];
            if (map.TryGetValue(parent, out value!))
                return true;
            dot = normalizedHost.IndexOf('.', dot + 1);
        }

        value = default!;
        return false;
    }
}
