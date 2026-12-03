using SearchBrowser.Models;

namespace SearchBrowser.Services;

/// <summary>
/// Bundled, versioned local compatibility rules scoped to specific payment, authentication,
/// CAPTCHA, and OAuth contexts without weakening unrelated ad/malware protections.
/// </summary>
public static class SiteCompatibilityService
{
    public const int RulesVersion = 1;

    private sealed record ScopedCompatibilityRule(
        string RuleId,
        CompatibilityCategory Category,
        string Domain,
        bool MatchSubdomains,
        FilterResourceType AllowedResourceTypes,
        string? RequiredPathPrefix,
        bool DisableCosmetics,
        bool PreserveReferer,
        bool PreserveAuthCookies);

    private static readonly string[] DisallowedCompatibilityPathMarkers =
    [
        "/pagead/",
        "/ads/",
        "/adserver",
        "pixel.gif",
        "/gtag/",
        "/fbevents",
        "/analytics",
        "/telemetry",
        "/collect",
        "/tr?",
        "/tr/"
    ];

    private static readonly ScopedCompatibilityRule[] BundledRules =
    [
        // Payment & 3DS processors (scripts, frames, XHR/fetch only; never blanket-exempts unrelated ads or subdomains)
        new("compat-stripe-js", CompatibilityCategory.Payment, "js.stripe.com", MatchSubdomains: false,
            FilterResourceType.Subdocument | FilterResourceType.Script | FilterResourceType.Stylesheet | FilterResourceType.XmlHttpRequest | FilterResourceType.Fetch | FilterResourceType.Font | FilterResourceType.Image,
            null, DisableCosmetics: true, PreserveReferer: true, PreserveAuthCookies: true),
        new("compat-stripe-checkout", CompatibilityCategory.Payment, "checkout.stripe.com", MatchSubdomains: false,
            FilterResourceType.Document | FilterResourceType.Subdocument | FilterResourceType.Script | FilterResourceType.Stylesheet | FilterResourceType.XmlHttpRequest | FilterResourceType.Fetch | FilterResourceType.Font | FilterResourceType.Image,
            null, DisableCosmetics: true, PreserveReferer: true, PreserveAuthCookies: true),
        new("compat-stripe-hooks", CompatibilityCategory.Payment, "hooks.stripe.com", MatchSubdomains: false,
            FilterResourceType.Document | FilterResourceType.Subdocument | FilterResourceType.Script | FilterResourceType.XmlHttpRequest | FilterResourceType.Fetch,
            null, DisableCosmetics: true, PreserveReferer: true, PreserveAuthCookies: true),
        new("compat-stripe-api", CompatibilityCategory.Payment, "api.stripe.com", MatchSubdomains: false,
            FilterResourceType.XmlHttpRequest | FilterResourceType.Fetch,
            null, DisableCosmetics: true, PreserveReferer: true, PreserveAuthCookies: true),
        new("compat-stripe-net", CompatibilityCategory.Payment, "m.stripe.network", MatchSubdomains: false,
            FilterResourceType.Subdocument | FilterResourceType.Script | FilterResourceType.XmlHttpRequest | FilterResourceType.Fetch,
            null, DisableCosmetics: true, PreserveReferer: true, PreserveAuthCookies: true),
        new("compat-paypal", CompatibilityCategory.Payment, "paypal.com", MatchSubdomains: true,
            FilterResourceType.Document | FilterResourceType.Subdocument | FilterResourceType.Script | FilterResourceType.Stylesheet | FilterResourceType.XmlHttpRequest | FilterResourceType.Fetch | FilterResourceType.Image,
            null, DisableCosmetics: true, PreserveReferer: true, PreserveAuthCookies: true),
        new("compat-paypal-assets", CompatibilityCategory.Payment, "paypalobjects.com", MatchSubdomains: true,
            FilterResourceType.Script | FilterResourceType.Stylesheet | FilterResourceType.Image | FilterResourceType.Font,
            null, DisableCosmetics: true, PreserveReferer: true, PreserveAuthCookies: false),
        new("compat-adyen", CompatibilityCategory.Payment, "adyen.com", MatchSubdomains: true,
            FilterResourceType.Document | FilterResourceType.Subdocument | FilterResourceType.Script | FilterResourceType.Stylesheet | FilterResourceType.XmlHttpRequest | FilterResourceType.Fetch,
            null, DisableCosmetics: true, PreserveReferer: true, PreserveAuthCookies: true),
        new("compat-braintree", CompatibilityCategory.Payment, "braintreegateway.com", MatchSubdomains: true,
            FilterResourceType.Subdocument | FilterResourceType.Script | FilterResourceType.XmlHttpRequest | FilterResourceType.Fetch,
            null, DisableCosmetics: true, PreserveReferer: true, PreserveAuthCookies: true),
        new("compat-razorpay", CompatibilityCategory.Payment, "razorpay.com", MatchSubdomains: true,
            FilterResourceType.Document | FilterResourceType.Subdocument | FilterResourceType.Script | FilterResourceType.XmlHttpRequest | FilterResourceType.Fetch,
            null, DisableCosmetics: true, PreserveReferer: true, PreserveAuthCookies: true),
        new("compat-google-pay", CompatibilityCategory.Payment, "pay.google.com", MatchSubdomains: false,
            FilterResourceType.Document | FilterResourceType.Subdocument | FilterResourceType.Script | FilterResourceType.XmlHttpRequest | FilterResourceType.Fetch,
            null, DisableCosmetics: true, PreserveReferer: true, PreserveAuthCookies: true),
        new("compat-apple-pay", CompatibilityCategory.Payment, "applepay.cdn-apple.com", MatchSubdomains: false,
            FilterResourceType.Script | FilterResourceType.Stylesheet,
            null, DisableCosmetics: true, PreserveReferer: true, PreserveAuthCookies: false),
        new("compat-squareup", CompatibilityCategory.Payment, "squareup.com", MatchSubdomains: true,
            FilterResourceType.Document | FilterResourceType.Subdocument | FilterResourceType.Script | FilterResourceType.XmlHttpRequest | FilterResourceType.Fetch,
            null, DisableCosmetics: true, PreserveReferer: true, PreserveAuthCookies: true),
        new("compat-klarna", CompatibilityCategory.Payment, "klarna.com", MatchSubdomains: true,
            FilterResourceType.Document | FilterResourceType.Subdocument | FilterResourceType.Script | FilterResourceType.XmlHttpRequest | FilterResourceType.Fetch,
            null, DisableCosmetics: true, PreserveReferer: true, PreserveAuthCookies: true),
        new("compat-cardinal-3ds", CompatibilityCategory.Payment, "cardinalcommerce.com", MatchSubdomains: true,
            FilterResourceType.Document | FilterResourceType.Subdocument | FilterResourceType.Script | FilterResourceType.XmlHttpRequest | FilterResourceType.Fetch,
            null, DisableCosmetics: true, PreserveReferer: true, PreserveAuthCookies: true),

        // CAPTCHA & Bot Verification
        new("compat-cf-turnstile", CompatibilityCategory.Captcha, "challenges.cloudflare.com", MatchSubdomains: false,
            FilterResourceType.Document | FilterResourceType.Subdocument | FilterResourceType.Script | FilterResourceType.Stylesheet | FilterResourceType.XmlHttpRequest | FilterResourceType.Fetch | FilterResourceType.Image,
            null, DisableCosmetics: true, PreserveReferer: true, PreserveAuthCookies: true),
        new("compat-hcaptcha", CompatibilityCategory.Captcha, "hcaptcha.com", MatchSubdomains: true,
            FilterResourceType.Document | FilterResourceType.Subdocument | FilterResourceType.Script | FilterResourceType.Stylesheet | FilterResourceType.XmlHttpRequest | FilterResourceType.Fetch | FilterResourceType.Image,
            null, DisableCosmetics: true, PreserveReferer: true, PreserveAuthCookies: true),
        new("compat-recaptcha", CompatibilityCategory.Captcha, "recaptcha.net", MatchSubdomains: true,
            FilterResourceType.Document | FilterResourceType.Subdocument | FilterResourceType.Script | FilterResourceType.Stylesheet | FilterResourceType.XmlHttpRequest | FilterResourceType.Fetch | FilterResourceType.Image,
            null, DisableCosmetics: true, PreserveReferer: true, PreserveAuthCookies: true),
        new("compat-gstatic-recaptcha", CompatibilityCategory.Captcha, "www.gstatic.com", MatchSubdomains: false,
            FilterResourceType.Script | FilterResourceType.Stylesheet | FilterResourceType.Image,
            "/recaptcha/", DisableCosmetics: true, PreserveReferer: true, PreserveAuthCookies: false),

        // Authentication / OAuth / MFA
        new("compat-google-oauth", CompatibilityCategory.OAuth, "accounts.google.com", MatchSubdomains: false,
            FilterResourceType.Document | FilterResourceType.Subdocument | FilterResourceType.Script | FilterResourceType.Stylesheet | FilterResourceType.XmlHttpRequest | FilterResourceType.Fetch,
            null, DisableCosmetics: true, PreserveReferer: true, PreserveAuthCookies: true),
        new("compat-ms-oauth", CompatibilityCategory.OAuth, "login.microsoftonline.com", MatchSubdomains: false,
            FilterResourceType.Document | FilterResourceType.Subdocument | FilterResourceType.Script | FilterResourceType.Stylesheet | FilterResourceType.XmlHttpRequest | FilterResourceType.Fetch,
            null, DisableCosmetics: true, PreserveReferer: true, PreserveAuthCookies: true),
        new("compat-apple-auth", CompatibilityCategory.OAuth, "appleid.apple.com", MatchSubdomains: false,
            FilterResourceType.Document | FilterResourceType.Subdocument | FilterResourceType.Script | FilterResourceType.XmlHttpRequest | FilterResourceType.Fetch,
            null, DisableCosmetics: true, PreserveReferer: true, PreserveAuthCookies: true),
        new("compat-auth0", CompatibilityCategory.Auth, "auth0.com", MatchSubdomains: true,
            FilterResourceType.Document | FilterResourceType.Subdocument | FilterResourceType.Script | FilterResourceType.XmlHttpRequest | FilterResourceType.Fetch,
            null, DisableCosmetics: true, PreserveReferer: true, PreserveAuthCookies: true),
        new("compat-okta", CompatibilityCategory.Auth, "okta.com", MatchSubdomains: true,
            FilterResourceType.Document | FilterResourceType.Subdocument | FilterResourceType.Script | FilterResourceType.XmlHttpRequest | FilterResourceType.Fetch,
            null, DisableCosmetics: true, PreserveReferer: true, PreserveAuthCookies: true),
        new("compat-duo", CompatibilityCategory.Auth, "duosecurity.com", MatchSubdomains: true,
            FilterResourceType.Document | FilterResourceType.Subdocument | FilterResourceType.Script | FilterResourceType.XmlHttpRequest | FilterResourceType.Fetch,
            null, DisableCosmetics: true, PreserveReferer: true, PreserveAuthCookies: true)
    ];

    public static SiteCompatibilityDecision Evaluate(
        Uri? requestUri,
        string? pageHost,
        FilterResourceType resourceType,
        bool isMainDocument)
    {
        if (requestUri == null ||
            (!requestUri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
             !requestUri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) ||
            !string.IsNullOrEmpty(requestUri.UserInfo))
        {
            return SiteCompatibilityDecision.None;
        }

        var reqHost = requestUri.Host;
        var path = requestUri.AbsolutePath;
        if (string.IsNullOrWhiteSpace(reqHost) || ContainsDisallowedCompatibilityMarker(requestUri.PathAndQuery))
            return SiteCompatibilityDecision.None;

        foreach (var rule in BundledRules)
        {
            bool hostMatch = rule.MatchSubdomains
                ? HostMatchesDomain(reqHost, rule.Domain)
                : reqHost.Equals(rule.Domain, StringComparison.OrdinalIgnoreCase);
            if (!hostMatch)
                continue;

            if (rule.RequiredPathPrefix != null &&
                !path.StartsWith(rule.RequiredPathPrefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (resourceType != FilterResourceType.None &&
                resourceType != FilterResourceType.All &&
                (rule.AllowedResourceTypes & resourceType) == 0 &&
                !isMainDocument)
            {
                continue;
            }

            return new SiteCompatibilityDecision(
                IsMatched: true,
                Category: rule.Category,
                RuleId: rule.RuleId,
                AllowEssentialResource: true,
                PreserveReferer: rule.PreserveReferer,
                DisableCosmeticsInContext: rule.DisableCosmetics,
                PreserveAuthCookies: rule.PreserveAuthCookies);
        }

        return SiteCompatibilityDecision.None;
    }

    private static bool ContainsDisallowedCompatibilityMarker(string pathAndQuery)
    {
        if (string.IsNullOrEmpty(pathAndQuery))
            return false;

        if (pathAndQuery.Contains("..", StringComparison.Ordinal))
            return true;

        foreach (var marker in DisallowedCompatibilityPathMarkers)
        {
            if (pathAndQuery.Contains(marker, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static bool IsCheckoutOrAuthPageContext(string? host, string? path)
    {
        if (!string.IsNullOrWhiteSpace(host))
        {
            var norm = AdBlockService.NormalizeHost(host);
            if (norm.StartsWith("checkout.", StringComparison.OrdinalIgnoreCase) ||
                norm.StartsWith("pay.", StringComparison.OrdinalIgnoreCase) ||
                norm.StartsWith("payments.", StringComparison.OrdinalIgnoreCase) ||
                norm.StartsWith("billing.", StringComparison.OrdinalIgnoreCase) ||
                norm.StartsWith("auth.", StringComparison.OrdinalIgnoreCase) ||
                norm.StartsWith("login.", StringComparison.OrdinalIgnoreCase) ||
                norm.StartsWith("sso.", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (!string.IsNullOrWhiteSpace(path))
        {
            return path.Contains("/checkout", StringComparison.OrdinalIgnoreCase) ||
                   path.Contains("/payment", StringComparison.OrdinalIgnoreCase) ||
                   path.Contains("/billing", StringComparison.OrdinalIgnoreCase) ||
                   path.Contains("/3ds", StringComparison.OrdinalIgnoreCase) ||
                   path.Contains("/oauth", StringComparison.OrdinalIgnoreCase) ||
                   path.Contains("/authorize", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static bool HostMatchesDomain(string host, string domain) =>
        host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);
}
