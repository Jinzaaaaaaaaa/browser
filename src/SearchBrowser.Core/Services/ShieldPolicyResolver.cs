using SearchBrowser.Models;

namespace SearchBrowser.Services;

/// <summary>
/// Effective Shield policy resolved once per page or resource check.
/// </summary>
public sealed record EffectiveShieldPolicy(
    SiteShieldMode EffectiveMode,
    FingerprintProtectionMode FingerprintMode,
    bool EnableNetworkAdBlocking,
    bool EnableTrackerBlocking,
    bool EnableHeuristics,
    bool EnableCosmeticHiding,
    bool EnableDestructiveDomRemoval,
    bool EnableProceduralDomRules,
    bool EnableGenericCosmeticObserver,
    bool EnableCookieBannerHiding,
    bool EnableCspInterception,
    bool PreserveReferer,
    bool PreserveAuthCookies,
    bool AllowEssentialCompatibilityResource,
    string? CompatibilityRuleId,
    CompatibilityCategory CompatibilityCategory,
    bool CoreSecurityActive);

/// <summary>
/// Centralized policy resolver combining user settings, per-site Shield mode, and
/// context-aware website compatibility rules without weakening core browser security.
/// </summary>
public static class ShieldPolicyResolver
{
    public static EffectiveShieldPolicy ResolveForPage(AppSettings settings, string? pageUrlOrHost)
    {
        Uri.TryCreate(pageUrlOrHost, UriKind.Absolute, out var pageUri);
        var host = pageUri != null && !string.IsNullOrWhiteSpace(pageUri.Host)
            ? pageUri.Host
            : pageUrlOrHost;

        return Resolve(settings, host, pageUri, FilterResourceType.Document, isMainDocument: true);
    }

    public static EffectiveShieldPolicy Resolve(
        AppSettings settings,
        string? pageHost,
        Uri? requestUri,
        FilterResourceType resourceType,
        bool isMainDocument)
    {
        var mode = SiteShieldModeStore.GetMode(settings, pageHost);
        var compat = mode == SiteShieldMode.Off
            ? SiteCompatibilityDecision.None
            : SiteCompatibilityService.Evaluate(requestUri, pageHost, resourceType, isMainDocument);

        bool networkAds = settings.AdBlockEnabled && mode != SiteShieldMode.Off;
        bool networkTrackers = settings.TrackerBlockEnabled && mode != SiteShieldMode.Off;
        bool heuristics = (networkAds || networkTrackers) && mode is SiteShieldMode.Aggressive or SiteShieldMode.Standard;

        bool cosmetics = networkAds &&
                         mode is SiteShieldMode.Aggressive or SiteShieldMode.Standard &&
                         !compat.DisableCosmeticsInContext;

        bool proceduralDom = cosmetics && mode is SiteShieldMode.Aggressive or SiteShieldMode.Standard;
        bool destructiveDom = proceduralDom && settings.AllowDestructiveDomRemoval && mode == SiteShieldMode.Aggressive;
        bool genericObserver = cosmetics && mode is SiteShieldMode.Aggressive or SiteShieldMode.Standard;
        bool cookieBanners = cosmetics && SiteShieldModeStore.ShouldHideCookieBanners(settings, pageHost, mode);
        bool cspInterception = (networkAds || networkTrackers) && mode is SiteShieldMode.Aggressive or SiteShieldMode.Standard;

        // Core security remains active in ALL modes (including Off):
        // custom domain blocks, HTTPS-Only, certificate validation, and safe popup/navigation checks.
        bool allowEssentialCompat = compat.IsMatched && compat.AllowEssentialResource && mode != SiteShieldMode.Aggressive;
        bool preserveReferer = mode is SiteShieldMode.Off or SiteShieldMode.Compatible ||
                               (compat.IsMatched && compat.PreserveReferer);

        return new EffectiveShieldPolicy(
            EffectiveMode: mode,
            FingerprintMode: FingerprintProtectionModeStore.GetMode(settings, pageHost),
            EnableNetworkAdBlocking: networkAds,
            EnableTrackerBlocking: networkTrackers,
            EnableHeuristics: heuristics,
            EnableCosmeticHiding: cosmetics,
            EnableDestructiveDomRemoval: destructiveDom,
            EnableProceduralDomRules: proceduralDom,
            EnableGenericCosmeticObserver: genericObserver,
            EnableCookieBannerHiding: cookieBanners,
            EnableCspInterception: cspInterception,
            PreserveReferer: preserveReferer,
            PreserveAuthCookies: compat.IsMatched && compat.PreserveAuthCookies,
            AllowEssentialCompatibilityResource: allowEssentialCompat,
            CompatibilityRuleId: compat.IsMatched ? compat.RuleId : null,
            CompatibilityCategory: compat.Category,
            CoreSecurityActive: true);
    }
}
