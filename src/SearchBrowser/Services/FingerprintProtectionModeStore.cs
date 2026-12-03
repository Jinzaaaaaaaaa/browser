using SearchBrowser.Models;

namespace SearchBrowser.Services;

/// <summary>
/// Stores fingerprint protection choices separately from network Shield modes.
/// </summary>
public static class FingerprintProtectionModeStore
{
    public static FingerprintProtectionMode? GetOverride(AppSettings settings, string? host)
    {
        if (settings?.SiteFingerprintProtectionModes == null)
            return null;

        var normalized = SiteShieldModeStore.NormalizeKey(host);
        return !string.IsNullOrEmpty(normalized) && settings.SiteFingerprintProtectionModes.TryGetValue(normalized, out var mode) && Enum.IsDefined(mode)
            ? mode
            : null;
    }

    public static FingerprintProtectionMode GetMode(AppSettings settings, string? host)
    {
        if (settings == null)
            return FingerprintProtectionMode.Disabled;

        var normalized = SiteShieldModeStore.NormalizeKey(host);
        if (!string.IsNullOrEmpty(normalized) &&
            settings.SiteFingerprintProtectionModes != null &&
            SiteShieldModeStore.TryMatchHost(settings.SiteFingerprintProtectionModes, normalized, out var configured) &&
            Enum.IsDefined(configured))
        {
            return configured;
        }

        return Enum.IsDefined(settings.FingerprintProtectionMode)
            ? settings.FingerprintProtectionMode
            : FingerprintProtectionMode.Disabled;
    }

    public static void SetOverride(AppSettings settings, string? host, FingerprintProtectionMode? mode)
    {
        if (settings == null)
            return;

        var normalized = SiteShieldModeStore.NormalizeKey(host);
        if (string.IsNullOrEmpty(normalized))
            return;

        settings.SiteFingerprintProtectionModes ??= new Dictionary<string, FingerprintProtectionMode>(StringComparer.OrdinalIgnoreCase);
        if (mode.HasValue && Enum.IsDefined(mode.Value))
            settings.SiteFingerprintProtectionModes[normalized] = mode.Value;
        else
            settings.SiteFingerprintProtectionModes.Remove(normalized);
    }

    public static void NormalizeSettings(AppSettings settings)
    {
        if (!Enum.IsDefined(settings.FingerprintProtectionMode))
            settings.FingerprintProtectionMode = FingerprintProtectionMode.Disabled;

        var normalized = new Dictionary<string, FingerprintProtectionMode>(StringComparer.OrdinalIgnoreCase);
        if (settings.SiteFingerprintProtectionModes != null)
        {
            foreach (var entry in settings.SiteFingerprintProtectionModes)
            {
                var key = SiteShieldModeStore.NormalizeKey(entry.Key);
                if (!string.IsNullOrEmpty(key) && Enum.IsDefined(entry.Value))
                    normalized[key] = entry.Value;
            }
        }

        settings.SiteFingerprintProtectionModes = normalized;
    }
}
