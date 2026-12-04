namespace SearchBrowser.Models;

/// <summary>
/// Per-site protection levels for Adaptive Shield.
/// </summary>
public enum SiteShieldMode
{
    Aggressive = 0,
    Standard = 1,
    Compatible = 2,
    Off = 3
}

/// <summary>
/// Categories for context-aware website compatibility exceptions.
/// </summary>
public enum CompatibilityCategory
{
    None = 0,
    Payment = 1,
    Auth = 2,
    Captcha = 3,
    OAuth = 4
}

/// <summary>
/// Context-aware compatibility decision scoped to a specific origin, frame, and resource type.
/// </summary>
public sealed record SiteCompatibilityDecision(
    bool IsMatched,
    CompatibilityCategory Category,
    string RuleId,
    bool AllowEssentialResource,
    bool PreserveReferer,
    bool DisableCosmeticsInContext,
    bool PreserveAuthCookies)
{
    public static readonly SiteCompatibilityDecision None = new(
        IsMatched: false,
        Category: CompatibilityCategory.None,
        RuleId: string.Empty,
        AllowEssentialResource: false,
        PreserveReferer: false,
        DisableCosmeticsInContext: false,
        PreserveAuthCookies: false);
}
