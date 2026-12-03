using SearchBrowser.Models;

namespace SearchBrowser.Services;

public enum FilterBlockKind
{
    None = 0,
    Ad = 1,
    Tracker = 2,
    Security = 3
}

/// <summary>
/// Built-in network-layer ad and tracker blocker with allowlist and cosmetic element hiding.
/// </summary>
public sealed class AdBlockService
{
    private static readonly HashSet<string> AdDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "doubleclick.net",
        "g.doubleclick.net",
        "googlesyndication.com",
        "pagead2.googlesyndication.com",
        "tpc.googlesyndication.com",
        "googleadservices.com",
        "adservice.google.com",
        "ads.google.com",
        "afs.googlesyndication.com",
        "amazon-adsystem.com",
        "aax.amazon-adsystem.com",
        "criteo.com",
        "criteo.net",
        "taboola.com",
        "outbrain.com",
        "pubmatic.com",
        "rubiconproject.com",
        "openx.net",
        "adnxs.com",
        "casalemedia.com",
        "3lift.com",
        "indexexchange.com",
        "adroll.com",
        "bidswitch.net",
        "smartadserver.com",
        "advertising.com",
        "adform.net",
        "adcolony.com",
        "applovin.com",
        "unityads.unity3d.com",
        "vungle.com",
        "inmobi.com",
        "chartboost.com",
        "ironsrc.com",
        "mopub.com",
        "media.net",
        "yieldmo.com",
        "triplelift.com",
        "sharethrough.com",
        "sovrn.com",
        "lijit.com",
        "contextweb.com",
        "spotxchange.com",
        "spotx.tv",
        "teads.tv",
        "gumgum.com",
        "kargo.com",
        "mgid.com",
        "revcontent.com",
        "zedo.com",
        "popads.net",
        "popcash.net",
        "propellerads.com",
        "adsterra.com",
        "exoclick.com",
        "juicyads.com",
        "trafficjunky.net",
        "ads.twitter.com",
        "ads-api.twitter.com",
        "ads.linkedin.com",
        "ads.pinterest.com",
        "ads.tiktok.com",
        "ads.reddit.com",
        "alb.reddit.com",
        "ads.yahoo.com",
        "gemini.yahoo.com",
        "adserver.adtechus.com",
        "buysellads.com",
        "srv.buysellads.com",
        "carbonads.com",
        "cdn.carbonads.com",
        "ethicalads.io",
        "flashtalking.com",
        "serving-sys.com",
        "sizmek.com",
        "turn.com",
        "mathtag.com",
        "rlcdn.com",
        "bluekai.com",
        "demdex.net",
        "krxd.net",
        "exelator.com",
        "eyeota.net",
        "lotame.com",
        "crwdcntrl.net",
        "tapad.com",
        "adsafeprotected.com",
        "doubleverify.com",
        "moatads.com",
        "iasds01.com"
    };

    private static readonly HashSet<string> TrackerDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "google-analytics.com",
        "ssl.google-analytics.com",
        "googletagmanager.com",
        "googletagservices.com",
        "connect.facebook.net",
        "pixel.facebook.com",
        "analytics.tiktok.com",
        "analytics.twitter.com",
        "static.ads-twitter.com",
        "snap.licdn.com",
        "px.ads.linkedin.com",
        "bat.bing.com",
        "clarity.ms",
        "scorecardresearch.com",
        "sb.scorecardresearch.com",
        "quantserve.com",
        "pixel.quantserve.com",
        "hotjar.com",
        "static.hotjar.com",
        "fullstory.com",
        "rs.fullstory.com",
        "mixpanel.com",
        "api.mixpanel.com",
        "segment.io",
        "api.segment.io",
        "cdn.segment.com",
        "amplitude.com",
        "api.amplitude.com",
        "sentry.io",
        "browser.sentry-cdn.com",
        "chartbeat.com",
        "static.chartbeat.com",
        "newrelic.com",
        "js-agent.newrelic.com",
        "nr-data.net",
        "bam.nr-data.net",
        "optimizely.com",
        "cdn.optimizely.com",
        "branch.io",
        "app.link",
        "appsflyer.com",
        "adjust.com",
        "kochava.com",
        "omtrdc.net",
        "2o7.net",
        "everesttech.net",
        "tiqcdn.com",
        "ensighten.com",
        "mouseflow.com",
        "crazyegg.com",
        "luckyorange.com",
        "logrocket.com",
        "cdn.lr-ingest.io",
        "heap.io",
        "heapanalytics.com",
        "posthog.com",
        "us.i.posthog.com",
        "eu.i.posthog.com",
        "kissmetrics.com",
        "intercom.io",
        "pendo.io",
        "bugsnag.com",
        "rollbar.com",
        "datadoghq-browser-agent.com",
        "rum.browser-intake-datadoghq.com"
    };

    private static readonly string[] ThirdPartyAdPathHints =
    [
        "/pagead/",
        "/ads/js",
        "/adserver",
        "pixel.gif",
        "/gtag/js",
        "/fbevents.js"
    ];

    private static readonly Dictionary<string, string[]> FirstPartyAdDomainPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        ["youtube.com"] = ["/pagead/", "/api/stats/ads", "/ptracking", "/get_midroll_info", "/pcs/activeview", "/youtubei/v1/player/ad_break", "/youtubei/v1/log_event"],
        ["facebook.com"] = ["/tr/", "/tr?", "/ajax/bz", "/ajax/bnzai", "/logging_client_events"],
        ["reddit.com"] = ["/svc/shreddit/events", "/api/v1/send_events"],
        ["x.com"] = ["/i/api/1.1/jot/", "/i/jot"],
        ["twitter.com"] = ["/i/api/1.1/jot/", "/i/jot"]
    };

    public static readonly byte[] TransparentGifBytes =
    [
        0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 0x01, 0x00, 0x01, 0x00, 0x80, 0x00, 0x00,
        0xFF, 0xFF, 0xFF, 0x00, 0x00, 0x00, 0x21, 0xF9, 0x04, 0x01, 0x00, 0x00, 0x00, 0x00,
        0x2C, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x02, 0x02, 0x44, 0x01, 0x00, 0x3B
    ];

    public static string GetBlockedScriptBody(string? requestUri)
    {
        if (!string.IsNullOrEmpty(requestUri) && Uri.TryCreate(requestUri, UriKind.Absolute, out var uri))
        {
            var host = uri.Host;
            var path = uri.AbsolutePath;
            if (path.Contains("adsbygoogle", StringComparison.OrdinalIgnoreCase) ||
                MatchesDomainOrSubdomain(host, "googlesyndication.com"))
            {
                return "(window.adsbygoogle=window.adsbygoogle||[]).loaded=true;window.adsbygoogle.push=function(){return 0;};";
            }

            if ((MatchesDomainOrSubdomain(host, "googletagmanager.com") && path.StartsWith("/gtag/js", StringComparison.OrdinalIgnoreCase)) ||
                path.Equals("/gtag/js", StringComparison.OrdinalIgnoreCase))
            {
                return "window.dataLayer=window.dataLayer||[];window.gtag=window.gtag||function(){window.dataLayer.push(arguments);var o=arguments[2];if(o&&typeof o.event_callback==='function'){try{setTimeout(o.event_callback,0);}catch{}}};";
            }

            if (MatchesDomainOrSubdomain(host, "google-analytics.com") && path.StartsWith("/analytics.js", StringComparison.OrdinalIgnoreCase))
            {
                return "window.ga=window.ga||function(){var a=arguments;if(typeof a[0]==='function'){try{setTimeout(a[0],0);}catch{}}else{for(var i=1;i<a.length;i++){if(a[i]&&typeof a[i].hitCallback==='function'){try{setTimeout(a[i].hitCallback,0);}catch{}}}}(window.ga.q=window.ga.q||[]).push(a);};window.ga.l=+new Date();window.ga.getAll=window.ga.getAll||function(){return[];};window.ga.create=window.ga.create||function(){};";
            }

            if (MatchesDomainOrSubdomain(host, "connect.facebook.net") && path.Contains("fbevents.js", StringComparison.OrdinalIgnoreCase))
            {
                return "if(!window.fbq){var f=window.fbq=function(){f.callMethod?f.callMethod.apply(f,arguments):f.queue.push(arguments);};f.push=f;f.loaded=!0;f.version='2.0';f.queue=[];}";
            }
        }
        return "/* blocked */";
    }

    public const string CosmeticHideScript = """
        (() => {
            if (document.getElementById('__search_cosmetic_adblock')) return;
            const style = document.createElement('style');
            style.id = '__search_cosmetic_adblock';
            style.textContent = `
                ins.adsbygoogle,
                [id^="google_ads_iframe"],
                [id^="div-gpt-ad"],
                [data-ad-slot],
                [data-ad-client],
                .ad-banner,
                .sponsored-ad,
                .taboola-container,
                #taboola-below-article-thumbnails,
                .OUTBRAIN {
                    display: none !important;
                }
            `;
            (document.head || document.documentElement).appendChild(style);
        })();
        """;

    public const string CosmeticRemoveScript = """
        (() => {
            const el = document.getElementById('__search_cosmetic_adblock');
            if (el) el.remove();
            const listEl = document.getElementById('__search_easylist_cosmetic');
            if (listEl) listEl.remove();
            const nativeEl = document.getElementById('__search_native_cosmetic');
            if (nativeEl) nativeEl.remove();
        })();
        """;

    public const string CookieBannerHideScript = """
        (() => {
            if (document.getElementById('__search_cookie_hide')) return;
            const selectorList = '#onetrust-banner-sdk, #onetrust-consent-sdk, .qc-cmp2-container, #CybotCookiebotDialog, #cookie-law-info-bar, .cc-window, .fc-consent-root, #didomi-host, .osano-cm-window';
            const style = document.createElement('style');
            style.id = '__search_cookie_hide';
            style.textContent = selectorList + ' { display: none !important; }';
            (document.head || document.documentElement).appendChild(style);

            const unlockIfBannerLockedScroll = () => {
                if (!document.getElementById('__search_cookie_hide')) return;
                if (!document.querySelector(selectorList)) return;
                const dialogs = document.querySelectorAll('dialog[open], [role="dialog"], [aria-modal="true"]');
                for (const d of dialogs) {
                    if (d.matches(selectorList) || d.closest(selectorList)) continue;
                    const cs = getComputedStyle(d);
                    if (cs.display !== 'none' && cs.visibility !== 'hidden' && d.getBoundingClientRect().height > 0) {
                        return;
                    }
                }
                const html = document.documentElement;
                const body = document.body;
                if (html && getComputedStyle(html).overflow === 'hidden') html.style.overflow = 'auto';
                if (body && getComputedStyle(body).overflow === 'hidden') body.style.overflow = 'auto';
            };
            setTimeout(unlockIfBannerLockedScroll, 500);
        })();
        """;

    public const string CookieBannerRemoveScript = """
        (() => {
            const el = document.getElementById('__search_cookie_hide');
            if (el) el.remove();
        })();
        """;

    private readonly FilterListService? _filterLists;

    public AdBlockService(FilterListService? filterLists = null)
    {
        _filterLists = filterLists;
    }

    public string BuildCosmeticHideScript(string? pageUrlOrHost) =>
        BuildCosmeticHideScript(pageUrlOrHost, includeCookieBanners: true);

    public string BuildCosmeticHideScript(string? pageUrlOrHost, bool includeCookieBanners)
    {
        var script = CosmeticHideScript;
        if (_filterLists != null && !string.IsNullOrWhiteSpace(pageUrlOrHost))
        {
            var url = pageUrlOrHost.Contains("://", StringComparison.Ordinal)
                ? pageUrlOrHost
                : $"https://{pageUrlOrHost}/";
            if (WebViewPrivacyPolicyService.IsSafeHttpUrl(url))
            {
                var resources = _filterLists.GetCosmeticResources(url);
                if (resources != null)
                    script = AdBlockPageScriptService.BuildCosmeticStyleScript(url, resources.HideSelectors);
            }
        }

        if (includeCookieBanners)
            script += "\n" + CookieBannerHideScript;
        return script;
    }

    public bool ShouldBlock(string? requestUri, string? pageHost, bool isMainDocument, AppSettings settings) =>
        ShouldBlock(requestUri, pageHost, isMainDocument, settings, FilterResourceType.All);

    public bool ShouldBlock(
        string? requestUri,
        string? pageHost,
        bool isMainDocument,
        AppSettings settings,
        FilterResourceType resourceType) =>
        ShouldBlock(requestUri, pageHost, isMainDocument, settings, resourceType, out _);

    public bool ShouldBlock(
        string? requestUri,
        string? pageHost,
        bool isMainDocument,
        AppSettings settings,
        FilterResourceType resourceType,
        out string blockSource) =>
        ShouldBlock(requestUri, pageHost, isMainDocument, settings, resourceType, null, "GET", out blockSource);

    public bool ShouldBlock(
        string? requestUri,
        string? pageHost,
        bool isMainDocument,
        AppSettings settings,
        FilterResourceType resourceType,
        string? sourceUrl,
        string? requestMethod,
        out string blockSource) =>
        ShouldBlock(requestUri, pageHost, isMainDocument, settings, resourceType, sourceUrl, requestMethod, out blockSource, out _);

    internal bool ShouldBlock(
        string? requestUri,
        string? pageHost,
        bool isMainDocument,
        AppSettings settings,
        FilterResourceType resourceType,
        string? sourceUrl,
        string? requestMethod,
        out string blockSource,
        out NativeNetworkMatch? nativeMatch,
        Uri? parsedRequestUri = null,
        EffectiveShieldPolicy? policy = null) =>
        ShouldBlock(
            requestUri,
            pageHost,
            isMainDocument,
            settings,
            resourceType,
            sourceUrl,
            requestMethod,
            out blockSource,
            out nativeMatch,
            out _,
            parsedRequestUri,
            policy);

    internal bool ShouldBlock(
        string? requestUri,
        string? pageHost,
        bool isMainDocument,
        AppSettings settings,
        FilterResourceType resourceType,
        string? sourceUrl,
        string? requestMethod,
        out string blockSource,
        out NativeNetworkMatch? nativeMatch,
        out FilterBlockKind blockKind,
        Uri? parsedRequestUri = null,
        EffectiveShieldPolicy? policy = null) =>
        ShouldBlock(
            requestUri,
            pageHost,
            isMainDocument,
            settings,
            resourceType,
            sourceUrl,
            requestMethod,
            out blockSource,
            out nativeMatch,
            out blockKind,
            out _,
            parsedRequestUri,
            policy);

    internal bool ShouldBlock(
        string? requestUri,
        string? pageHost,
        bool isMainDocument,
        AppSettings settings,
        FilterResourceType resourceType,
        string? sourceUrl,
        string? requestMethod,
        out string blockSource,
        out NativeNetworkMatch? nativeMatch,
        out FilterBlockKind blockKind,
        out string decisionReason,
        Uri? parsedRequestUri = null,
        EffectiveShieldPolicy? policy = null)
    {
        blockSource = string.Empty;
        nativeMatch = null;
        blockKind = FilterBlockKind.None;
        decisionReason = "filter-no-match";

        if (string.IsNullOrWhiteSpace(requestUri))
        {
            decisionReason = "invalid-uri";
            return false;
        }

        var uri = parsedRequestUri;
        if (uri == null && !Uri.TryCreate(requestUri, UriKind.Absolute, out uri))
        {
            decisionReason = "invalid-uri";
            return false;
        }

        if (!uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) &&
            !uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) &&
            !uri.Scheme.Equals("ws", StringComparison.OrdinalIgnoreCase) &&
            !uri.Scheme.Equals("wss", StringComparison.OrdinalIgnoreCase))
        {
            decisionReason = "unsupported-scheme";
            return false;
        }

        var reqHost = uri.Host;
        if (string.IsNullOrWhiteSpace(reqHost))
        {
            decisionReason = "missing-host";
            return false;
        }

        // Custom user blocklist remains active as a core security/policy rule across all Shield modes.
        if (MatchesAnyDomain(reqHost, settings.CustomBlockedDomains))
        {
            blockSource = "custom-domain";
            blockKind = FilterBlockKind.Security;
            decisionReason = "custom-domain-block";
            return true;
        }

        var effectivePolicy = policy ?? ShieldPolicyResolver.Resolve(settings, pageHost, uri, resourceType, isMainDocument);
        if (!effectivePolicy.EnableNetworkAdBlocking && !effectivePolicy.EnableTrackerBlocking)
        {
            decisionReason = "blocking-disabled";
            return false;
        }

        if (effectivePolicy.AllowEssentialCompatibilityResource)
        {
            decisionReason = "essential-compatibility-resource";
            return false;
        }

        if (IsAllowlisted(pageHost, settings.AdBlockAllowlist))
        {
            decisionReason = "site-allowlist";
            return false;
        }

        // Keep automatic ad and tracker rules off top-level navigation; explicit user blocks still apply.
        if (isMainDocument)
        {
            decisionReason = "top-level-document";
            return false;
        }

        bool isThirdParty = !string.IsNullOrWhiteSpace(pageHost) && !IsSameSiteOrSubdomain(reqHost, pageHost);
        var pathAndQuery = uri.PathAndQuery;

        if (IsEssentialFirstPartyPlaybackRequest(reqHost, pathAndQuery, pageHost))
        {
            decisionReason = "essential-first-party-playback";
            return false;
        }

        var compiled = _filterLists?.Compiled;
        var filterSourceUrl = GetFilterSourceUrl(sourceUrl, pageHost);
        var filterMatch = new NativeNetworkMatch(false, false, false, null, null, null);
        var hasNativeFilterEngine = _filterLists?.TryCheckNetworkRequest(
            requestUri,
            filterSourceUrl,
            resourceType,
            requestMethod ?? "GET",
            out filterMatch) == true;
        if (hasNativeFilterEngine)
            nativeMatch = filterMatch;

        if (hasNativeFilterEngine)
        {
            if (filterMatch.ShouldBlock)
            {
                blockSource = "filter-list-engine";
                blockKind = ClassifyBlockedKind(reqHost, resourceType, isThirdParty);
                decisionReason = "filter-list-block";
                return true;
            }
            if (filterMatch.Exception)
            {
                decisionReason = "filter-list-exception";
                return false;
            }
        }
        else if (compiled != null && FilterListService.MatchesDomainHierarchy(reqHost, compiled.ExceptionDomains))
        {
            decisionReason = "filter-domain-exception";
            return false;
        }

        bool pathBlock = false;
        if (!hasNativeFilterEngine && compiled != null && compiled.DomainPathRules.Count > 0)
        {
            MatchesDomainPathRules(
                reqHost,
                pathAndQuery,
                pageHost,
                isThirdParty,
                resourceType,
                compiled.DomainPathRules,
                out bool pathException,
                out pathBlock);
            if (pathException)
            {
                decisionReason = "filter-path-exception";
                return false;
            }
        }

        bool scopedBlock = false;
        if (!hasNativeFilterEngine && compiled != null && compiled.ScopedDomainRules.Count > 0)
        {
            MatchesScopedRules(
                reqHost,
                pageHost,
                isThirdParty,
                resourceType,
                compiled.ScopedDomainRules,
                out bool scopedException,
                out scopedBlock);
            if (scopedException)
            {
                decisionReason = "filter-scoped-exception";
                return false;
            }
        }

        if (effectivePolicy.EnableNetworkAdBlocking && FilterListService.MatchesDomainHierarchy(reqHost, AdDomains))
        {
            blockSource = "built-in-ad-domain";
            blockKind = FilterBlockKind.Ad;
            decisionReason = "built-in-ad-domain";
            return true;
        }

        if (effectivePolicy.EnableTrackerBlocking && FilterListService.MatchesDomainHierarchy(reqHost, TrackerDomains))
        {
            blockSource = "built-in-tracker-domain";
            blockKind = FilterBlockKind.Tracker;
            decisionReason = "built-in-tracker-domain";
            return true;
        }

        if (effectivePolicy.EnableNetworkAdBlocking && MatchesFirstPartyAdPath(reqHost, pathAndQuery))
        {
            blockSource = "built-in-ad-path";
            blockKind = FilterBlockKind.Ad;
            decisionReason = "built-in-ad-path";
            return true;
        }

        if (!hasNativeFilterEngine && compiled != null)
        {
            if (FilterListService.MatchesDomainHierarchy(reqHost, compiled.BlockedDomains))
            {
                blockSource = "filter-list-domain";
                blockKind = ClassifyBlockedKind(reqHost, resourceType, isThirdParty);
                decisionReason = "filter-list-domain";
                return true;
            }

            if (isThirdParty && FilterListService.MatchesDomainHierarchy(reqHost, compiled.ThirdPartyBlockedDomains))
            {
                blockSource = "filter-list-third-party-domain";
                blockKind = FilterBlockKind.Tracker;
                decisionReason = "filter-list-third-party-domain";
                return true;
            }

            if (pathBlock)
            {
                blockSource = "filter-list-domain-path";
                blockKind = FilterBlockKind.Ad;
                decisionReason = "filter-list-domain-path";
                return true;
            }

            if (scopedBlock)
            {
                blockSource = "filter-list-scoped";
                blockKind = ClassifyBlockedKind(reqHost, resourceType, isThirdParty);
                decisionReason = "filter-list-scoped";
                return true;
            }
        }

        // Third-party path heuristics (disabled in Compatible mode; skip passive assets)
        bool scanPathPatterns = resourceType is
            FilterResourceType.Script or
            FilterResourceType.XmlHttpRequest or
            FilterResourceType.Subdocument or
            FilterResourceType.Ping or
            FilterResourceType.WebSocket or
            FilterResourceType.Other or
            FilterResourceType.All;

        if (effectivePolicy.EnableHeuristics && isThirdParty && scanPathPatterns)
        {
            foreach (var hint in ThirdPartyAdPathHints)
            {
                if (pathAndQuery.Contains(hint, StringComparison.OrdinalIgnoreCase))
                {
                    blockSource = "heuristic-third-party-path";
                    blockKind = hint.Contains("pixel", StringComparison.OrdinalIgnoreCase) || hint.Contains("gtag", StringComparison.OrdinalIgnoreCase) || hint.Contains("fbevents", StringComparison.OrdinalIgnoreCase)
                        ? FilterBlockKind.Tracker
                        : FilterBlockKind.Ad;
                    decisionReason = "heuristic-third-party-path";
                    return true;
                }
            }

            if (!hasNativeFilterEngine && compiled != null)
            {
                foreach (var pattern in compiled.ThirdPartyPathPatterns)
                {
                    if (pathAndQuery.Contains(pattern, StringComparison.OrdinalIgnoreCase))
                    {
                        blockSource = "filter-list-third-party-path";
                        blockKind = FilterBlockKind.Ad;
                        decisionReason = "filter-list-third-party-path";
                        return true;
                    }
                }
            }
        }

        decisionReason = hasNativeFilterEngine ? "filter-engine-no-match" : "fallback-no-match";
        return false;
    }

    private static FilterBlockKind ClassifyBlockedKind(string reqHost, FilterResourceType resourceType, bool isThirdParty)
    {
        if (FilterListService.MatchesDomainHierarchy(reqHost, TrackerDomains) ||
            resourceType is FilterResourceType.Ping)
        {
            return FilterBlockKind.Tracker;
        }

        if (FilterListService.MatchesDomainHierarchy(reqHost, AdDomains))
            return FilterBlockKind.Ad;

        return isThirdParty && resourceType is FilterResourceType.XmlHttpRequest or FilterResourceType.Fetch
            ? FilterBlockKind.Tracker
            : FilterBlockKind.Ad;
    }

    private static string GetFilterSourceUrl(string? sourceUrl, string? pageHost)
    {
        if (Uri.TryCreate(sourceUrl, UriKind.Absolute, out var sourceUri) &&
            (sourceUri.Scheme == Uri.UriSchemeHttp || sourceUri.Scheme == Uri.UriSchemeHttps))
        {
            return sourceUri.AbsoluteUri;
        }

        return string.IsNullOrWhiteSpace(pageHost) ? string.Empty : $"https://{pageHost}/";
    }

    private static void MatchesScopedRules(
        string reqHost,
        string? pageHost,
        bool isThirdParty,
        FilterResourceType resourceType,
        Dictionary<string, List<ScopedNetworkRule>> scopedMap,
        out bool isExceptionMatch,
        out bool isBlockMatch)
    {
        isExceptionMatch = false;
        isBlockMatch = false;

        CheckDomainRules(reqHost, ref isExceptionMatch, ref isBlockMatch);
        if (isExceptionMatch) return;

        int dot = reqHost.IndexOf('.');
        while (dot > 0 && dot < reqHost.Length - 1)
        {
            CheckDomainRules(reqHost[(dot + 1)..], ref isExceptionMatch, ref isBlockMatch);
            if (isExceptionMatch) return;
            dot = reqHost.IndexOf('.', dot + 1);
        }

        void CheckDomainRules(string candidateHost, ref bool exc, ref bool blk)
        {
            if (!scopedMap.TryGetValue(candidateHost, out var rules))
                return;

            foreach (var rule in rules)
            {
                if (!RuleMatches(rule, pageHost, isThirdParty, resourceType))
                    continue;

                if (rule.IsException)
                {
                    exc = true;
                    return;
                }
                blk = true;
            }
        }
    }

    private static bool IsEssentialFirstPartyPlaybackRequest(string reqHost, string pathAndQuery, string? pageHost)
    {
        if (MatchesDomainOrSubdomain(reqHost, "youtube.com") || MatchesDomainOrSubdomain(reqHost, "youtube-nocookie.com"))
        {
            if (pathAndQuery.StartsWith("/youtubei/v1/player/ad_break", StringComparison.OrdinalIgnoreCase))
                return false;

            return pathAndQuery.StartsWith("/youtubei/v1/player", StringComparison.OrdinalIgnoreCase) ||
                   pathAndQuery.StartsWith("/youtubei/v1/get_watch", StringComparison.OrdinalIgnoreCase) ||
                   pathAndQuery.StartsWith("/youtubei/v1/next", StringComparison.OrdinalIgnoreCase) ||
                   pathAndQuery.StartsWith("/youtubei/v1/browse", StringComparison.OrdinalIgnoreCase) ||
                   pathAndQuery.StartsWith("/youtubei/v1/search", StringComparison.OrdinalIgnoreCase) ||
                   pathAndQuery.StartsWith("/youtubei/v1/guide", StringComparison.OrdinalIgnoreCase) ||
                   pathAndQuery.StartsWith("/api/stats/atr", StringComparison.OrdinalIgnoreCase) ||
                   pathAndQuery.StartsWith("/api/stats/playback", StringComparison.OrdinalIgnoreCase) ||
                   pathAndQuery.StartsWith("/api/stats/qoe", StringComparison.OrdinalIgnoreCase) ||
                   pathAndQuery.StartsWith("/api/stats/watchtime", StringComparison.OrdinalIgnoreCase) ||
                   pathAndQuery.StartsWith("/watch", StringComparison.OrdinalIgnoreCase) ||
                   pathAndQuery.StartsWith("/playlist", StringComparison.OrdinalIgnoreCase);
        }

        if (MatchesDomainOrSubdomain(reqHost, "googlevideo.com") &&
            !string.IsNullOrWhiteSpace(pageHost) &&
            (IsSameSiteOrSubdomain(pageHost, "youtube.com") || IsSameSiteOrSubdomain(pageHost, "youtube-nocookie.com")))
        {
            return pathAndQuery.StartsWith("/videoplayback", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static bool MatchesFirstPartyAdPath(string reqHost, string pathAndQuery)
    {
        if (CheckHost(reqHost))
            return true;

        int dot = reqHost.IndexOf('.');
        while (dot > 0 && dot < reqHost.Length - 1)
        {
            if (CheckHost(reqHost[(dot + 1)..]))
                return true;
            dot = reqHost.IndexOf('.', dot + 1);
        }
        return false;

        bool CheckHost(string candidateHost)
        {
            if (!FirstPartyAdDomainPaths.TryGetValue(candidateHost, out var prefixes))
                return false;
            foreach (var prefix in prefixes)
            {
                if (pathAndQuery.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }
    }

    private static void MatchesDomainPathRules(
        string reqHost,
        string pathAndQuery,
        string? pageHost,
        bool isThirdParty,
        FilterResourceType resourceType,
        Dictionary<string, List<DomainPathRule>> pathMap,
        out bool isExceptionMatch,
        out bool isBlockMatch)
    {
        isExceptionMatch = false;
        isBlockMatch = false;

        CheckHost(reqHost, ref isExceptionMatch, ref isBlockMatch);
        if (isExceptionMatch) return;

        int dot = reqHost.IndexOf('.');
        while (dot > 0 && dot < reqHost.Length - 1)
        {
            CheckHost(reqHost[(dot + 1)..], ref isExceptionMatch, ref isBlockMatch);
            if (isExceptionMatch) return;
            dot = reqHost.IndexOf('.', dot + 1);
        }

        void CheckHost(string candidateHost, ref bool exc, ref bool blk)
        {
            if (!pathMap.TryGetValue(candidateHost, out var rules))
                return;

            foreach (var rule in rules)
            {
                if (!pathAndQuery.StartsWith(rule.PathPrefix, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!ConstraintsMatch(
                        rule.ThirdPartyOnly,
                        rule.FirstPartyOnly,
                        rule.IncludeTypes,
                        rule.ExcludeTypes,
                        rule.IncludePageDomains,
                        rule.ExcludePageDomains,
                        pageHost,
                        isThirdParty,
                        resourceType))
                {
                    continue;
                }

                if (rule.IsException)
                {
                    exc = true;
                    return;
                }
                blk = true;
            }
        }
    }

    private static bool RuleMatches(
        ScopedNetworkRule rule,
        string? pageHost,
        bool isThirdParty,
        FilterResourceType resourceType) => ConstraintsMatch(
            rule.ThirdPartyOnly,
            rule.FirstPartyOnly,
            rule.IncludeTypes,
            rule.ExcludeTypes,
            rule.IncludePageDomains,
            rule.ExcludePageDomains,
            pageHost,
            isThirdParty,
            resourceType);

    private static bool ConstraintsMatch(
        bool thirdPartyOnly,
        bool firstPartyOnly,
        FilterResourceType includeTypes,
        FilterResourceType excludeTypes,
        string[] includePageDomains,
        string[] excludePageDomains,
        string? pageHost,
        bool isThirdParty,
        FilterResourceType resourceType)
    {
        if (thirdPartyOnly && !isThirdParty)
            return false;
        if (firstPartyOnly && isThirdParty)
            return false;

        if (includeTypes != FilterResourceType.None && (resourceType & includeTypes) == 0)
            return false;

        if (excludeTypes != FilterResourceType.None &&
            resourceType != FilterResourceType.All &&
            (resourceType & excludeTypes) != 0)
        {
            return false;
        }

        if (includePageDomains.Length > 0)
        {
            if (string.IsNullOrWhiteSpace(pageHost) ||
                !includePageDomains.Any(d => IsSameSiteOrSubdomain(pageHost, d)))
            {
                return false;
            }
        }

        if (excludePageDomains.Length > 0 &&
            !string.IsNullOrWhiteSpace(pageHost) &&
            excludePageDomains.Any(d => IsSameSiteOrSubdomain(pageHost, d)))
        {
            return false;
        }

        return true;
    }

    public static bool IsAllowlisted(string? host, IEnumerable<string>? allowlist)
    {
        if (string.IsNullOrWhiteSpace(host) || allowlist == null)
            return false;

        var normalizedHost = NormalizeHost(host);
        foreach (var entry in allowlist)
        {
            if (string.IsNullOrWhiteSpace(entry))
                continue;

            var normalizedEntry = NormalizeHost(entry);
            if (MatchesDomainOrSubdomain(normalizedHost, normalizedEntry))
                return true;
        }

        return false;
    }

    public static string NormalizeHost(string host)
    {
        var h = host.Trim().ToLowerInvariant();
        if (h.StartsWith("www.", StringComparison.Ordinal))
            h = h[4..];
        return h.Trim('.');
    }

    private static bool MatchesAnyDomain(string host, IEnumerable<string>? domains)
    {
        if (domains == null)
            return false;

        foreach (var domain in domains)
        {
            if (string.IsNullOrWhiteSpace(domain))
                continue;
            if (MatchesDomainOrSubdomain(host, domain.Trim()))
                return true;
        }

        return false;
    }

    private static bool MatchesDomainOrSubdomain(string host, string domain)
    {
        return host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsSameSiteOrSubdomain(string hostA, string hostB)
    {
        var a = NormalizeHost(hostA);
        var b = NormalizeHost(hostB);
        return MatchesDomainOrSubdomain(a, b) || MatchesDomainOrSubdomain(b, a);
    }
}
