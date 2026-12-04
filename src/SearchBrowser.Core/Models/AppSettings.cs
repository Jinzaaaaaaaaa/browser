namespace SearchBrowser.Models;

public enum BrowserLayoutMode
{
    Sidebar,
    TopBar
}

/// <summary>
/// Persistent user preferences for Search Browser.
/// </summary>
public sealed class AppSettings
{
    public DesktopToolbarPreferences? DesktopToolbar { get; set; }
    public BrowserLayoutMode LayoutMode { get; set; } = BrowserLayoutMode.TopBar;
    public bool SidebarCollapsed { get; set; }
    public double SidebarWidth { get; set; } = 248;
    public bool CenterAddressBar { get; set; } = true;
    public bool RoundedContentFrame { get; set; } = false;
    public bool ShowNewTabClock { get; set; } = true;
    public bool ShowBookmarksBar { get; set; } = true;
    public string Theme { get; set; } = "Dark";
    public bool EnableAnimations { get; set; } = true;
    public string SearchEngine { get; set; } = "DuckDuckGo";
    public string CustomSearchUrlTemplate { get; set; } = "https://duckduckgo.com/?q={query}";
    public bool AdBlockEnabled { get; set; } = true;
    public bool TrackerBlockEnabled { get; set; } = true;
    public List<string> AdBlockAllowlist { get; set; } = [];
    public List<string> CustomBlockedDomains { get; set; } = [];
    public bool RestoreSessionOnStart { get; set; } = true;
    public bool EnableSearchSuggestions { get; set; } = false;
    public int SearchSuggestionConsentVersion { get; set; } = 0;
    public bool EnableRemoteFavicons { get; set; } = false;
    public bool SpellCheckingEnabled { get; set; } = false;
    public int SpellCheckDefaultVersion { get; set; } = 0;
    public string DefaultNewTabUrl { get; set; } = "search://newtab";
    public string PeekModifier { get; set; } = "Shift";
    public Dictionary<string, string> CustomShortcuts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<SiteSearchBang> SiteSearchBangs { get; set; } = [];
    public Dictionary<string, List<string>> HiddenSelectorsByHost { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<FilterListSubscription> FilterListSubscriptions { get; set; } = [];
    public int FilterListCatalogVersion { get; set; }
    public bool AutoUpdateFilterLists { get; set; } = true;
    public bool SiteDiagnosticsEnabled { get; set; }
    public bool PasswordAutosaveEnabled { get; set; } = false;
    public bool GeneralAutofillEnabled { get; set; } = false;
    public bool StripTrackingParams { get; set; } = true;
    public bool HttpsOnlyMode { get; set; } = true;
    public List<string> HttpAllowlist { get; set; } = [];
    public bool BlockCookieBanners { get; set; } = false;
    public bool AdaptiveShieldEnabled { get; set; } = true;
    public SiteShieldMode DefaultShieldMode { get; set; } = SiteShieldMode.Standard;
    public bool AllowDestructiveDomRemoval { get; set; } = false;
    public Dictionary<string, SiteShieldMode> SiteShieldModes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public FingerprintProtectionMode FingerprintProtectionMode { get; set; } = FingerprintProtectionMode.Disabled;
    public Dictionary<string, FingerprintProtectionMode> SiteFingerprintProtectionModes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, bool> SiteCookieBannerOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public int ShieldPolicyVersion { get; set; } = 0;
    public Dictionary<string, Dictionary<string, string>> SitePermissions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool MemorySaverEnabled { get; set; } = true;
    public int TabSleepMinutes { get; set; } = 10;

    // Network & Tracking Hardening
    public string TrackingPreventionLevel { get; set; } = "Balanced";
    public bool SendGlobalPrivacyControl { get; set; } = true;
    public bool SendDoNotTrack { get; set; } = true;
    public bool StripCrossSiteReferer { get; set; } = true;
    public bool WebRtcIpLeakProtection { get; set; } = true;
    public bool HardenChromiumFlags { get; set; } = true;
    public bool StreamFriendlyVideoCapture { get; set; } = false;
    public string CustomDohTemplate { get; set; } = string.Empty;
    public bool ClearCookiesOnExit { get; set; } = false;
    public bool ClearCacheOnExit { get; set; } = false;
    public bool ClearHistoryOnExit { get; set; } = false;
}

