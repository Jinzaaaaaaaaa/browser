using System.IO;
using Microsoft.Web.WebView2.Core;
using SearchBrowser.Models;
using SearchBrowser.Services;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class PrivacyHardeningTests
{
    [Theory]
    [InlineData("", true)]
    [InlineData("about:blank", true)]
    [InlineData("https://call.example/room", true)]
    [InlineData("http://localhost:8080/", true)]
    [InlineData("https://user:password@call.example", false)]
    [InlineData("file:///C:/test.html", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("data:text/html,hello", false)]
    [InlineData("about:config", false)]
    [InlineData("search://newtab", false)]
    [InlineData(" ", false)]
    [InlineData(null, false)]
    public void PopupNavigation_RestrictsSchemesAndAllowsBlank(string? url, bool expected)
    {
        Assert.Equal(expected, WebViewPrivacyPolicyService.IsSafePopupUrl(url));
    }

    [Theory]
    [InlineData("example.com")]
    [InlineData("www.example.com")]
    [InlineData("localhost:8080")]
    [InlineData("192.168.1.1")]
    [InlineData("https://example.com/path")]
    public void SuggestionPrivacy_RecognizesNavigationInputs(string input)
    {
        Assert.True(SearchSuggestionService.IsLikelyNavigationInput(input, new AppSettings()));
    }

    [Theory]
    [InlineData("Custom")]
    [InlineData("Kagi")]
    [InlineData("Unknown")]
    public void SuggestionPrivacy_UnsupportedProvidersHaveNoEndpoint(string engine)
    {
        var settings = new AppSettings { SearchEngine = engine };

        Assert.Null(SearchSuggestionService.GetSuggestionProvider(settings));
        Assert.Null(SearchSuggestionService.BuildSuggestionEndpoint("weather today", settings));
    }

    [Fact]
    public void SuggestionPrivacy_NormalTextUsesAllowlistedProvider()
    {
        var settings = new AppSettings { SearchEngine = "DuckDuckGo" };

        Assert.False(SearchSuggestionService.IsLikelyNavigationInput("weather today", settings));
        Assert.Equal("DuckDuckGo", SearchSuggestionService.GetSuggestionProvider(settings));
        Assert.Equal("https://duckduckgo.com/ac/?q=weather%20today&type=list",
            SearchSuggestionService.BuildSuggestionEndpoint("weather today", settings));
    }

    [Theory]
    [InlineData("https://example.com/path", true)]
    [InlineData("http://localhost:8080/", true)]
    [InlineData("file:///C:/test.html", true)]
    [InlineData("about:blank", true)]
    [InlineData("search://newtab", true)]
    [InlineData("view-source:https://example.com/", true)]
    [InlineData("https://user:password@example.com/", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("data:text/html,hello", false)]
    [InlineData("search://settings", false)]
    [InlineData("search://newtab/path", false)]
    [InlineData("view-source:javascript:alert(1)", false)]
    [InlineData("about:config", false)]
    [InlineData("example.com", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void TopLevelNavigation_AllowsOnlySafeUrls(string? url, bool expected)
    {
        Assert.Equal(expected, WebViewPrivacyPolicyService.IsSafeTopLevelNavigationUrl(url));
    }

    [Fact]
    public void TopLevelNavigation_RejectsOverlongUrls()
    {
        Assert.False(WebViewPrivacyPolicyService.IsSafeTopLevelNavigationUrl("https://example.com/" + new string('a', 8192)));
    }

    [Theory]
    [InlineData("https://example.com/a", "https://example.com/b", false)]
    [InlineData("https://cdn.example.com/app.js", "https://www.example.com/page", false)]
    [InlineData("https://tracker.other.net/pixel", "https://example.com/article", true)]
    [InlineData("http://other.org/path", "https://example.com/", true)]
    [InlineData("https://tracker.other.net/pixel", "", false)]
    [InlineData("https://tracker.other.net/pixel", "not-a-uri", false)]
    [InlineData("file:///C:/test.html", "https://example.com/", false)]
    public void ShouldStripReferer_DetectsCrossSiteAndHandlesMalformed(string requestUri, string refererUri, bool expected)
    {
        Assert.Equal(expected, PrivacyHeaderService.ShouldStripReferer(requestUri, refererUri));
    }

    [Theory]
    [InlineData("Strict", CoreWebView2TrackingPreventionLevel.Strict)]
    [InlineData("balanced", CoreWebView2TrackingPreventionLevel.Balanced)]
    [InlineData("Basic", CoreWebView2TrackingPreventionLevel.Basic)]
    [InlineData("none", CoreWebView2TrackingPreventionLevel.None)]
    [InlineData("", CoreWebView2TrackingPreventionLevel.Balanced)]
    [InlineData(null, CoreWebView2TrackingPreventionLevel.Balanced)]
    public void ParseTrackingPreventionLevel_MapsExpectedLevels(string? raw, CoreWebView2TrackingPreventionLevel expected)
    {
        Assert.Equal(expected, WebView2PrivacyHeaderService.ParseTrackingPreventionLevel(raw));
    }

    [Theory]
    [InlineData("socks5://127.0.0.1:1080", "socks5://127.0.0.1:1080")]
    [InlineData("  http://proxy.local:8080  ", "http://proxy.local:8080")]
    [InlineData("127.0.0.1:8888", "127.0.0.1:8888")]
    [InlineData("http://127.0.0.1:8080 --disable-web-security", "")]
    [InlineData("http://127.0.0.1:8080\" --evil", "")]
    [InlineData("socks5://127.0.0.1:1080;direct://", "")]
    [InlineData("javascript:alert(1)", "")]
    [InlineData("host:99999", "")]
    [InlineData("", "")]
    public void SanitizeProxyServer_ValidatesAndBlocksInjection(string raw, string expected)
    {
        Assert.Equal(expected, PrivacyHeaderService.SanitizeProxyServer(raw));
    }

    [Theory]
    [InlineData("https://dns.quad9.net/dns-query", "https://dns.quad9.net/dns-query")]
    [InlineData("https://cloudflare-dns.com/dns-query{?dns}", "https://cloudflare-dns.com/dns-query{?dns}")]
    [InlineData("http://insecure.example/dns-query", "")]
    [InlineData("https://dns.quad9.net/dns-query --evil", "")]
    [InlineData("https://dns.quad9.net/dns-query\"bad", "")]
    [InlineData("not-a-url", "")]
    [InlineData("", "")]
    public void SanitizeDohTemplate_RequiresHttpsAndRejectsUnsafeChars(string raw, string expected)
    {
        Assert.Equal(expected, PrivacyHeaderService.SanitizeDohTemplate(raw));
    }

    [Fact]
    public void BuildBrowserArguments_RespectsHardeningTogglesDohAndSpaceProxy()
    {
        var hardened = new AppSettings
        {
            WebRtcIpLeakProtection = true,
            HardenChromiumFlags = true,
            CustomDohTemplate = "https://dns.quad9.net/dns-query"
        };

        var args = WebViewEnvironmentManager.BuildBrowserArguments(hardened, "socks5://127.0.0.1:1080");
        Assert.Contains("--disable-background-networking", args);
        Assert.Contains("--force-webrtc-ip-handling-policy=disable_non_proxied_udp", args);
        Assert.Contains("--disable-domain-reliability", args);
        Assert.Contains("PrivacySandboxAdsAPIsOverride", args);
        Assert.Contains("--dns-over-https-mode=secure", args);
        Assert.Contains("--dns-over-https-templates=https://dns.quad9.net/dns-query", args);
        Assert.Contains("--proxy-server=socks5://127.0.0.1:1080", args);

        var relaxed = new AppSettings
        {
            WebRtcIpLeakProtection = false,
            HardenChromiumFlags = false,
            CustomDohTemplate = "http://invalid-http.example/dns-query"
        };

        var relaxedArgs = WebViewEnvironmentManager.BuildBrowserArguments(relaxed, "bad proxy");
        Assert.Contains("--disable-background-networking", relaxedArgs);
        Assert.DoesNotContain("--force-webrtc-ip-handling-policy", relaxedArgs);
        Assert.DoesNotContain("--disable-domain-reliability", relaxedArgs);
        Assert.DoesNotContain("--dns-over-https", relaxedArgs);
        Assert.DoesNotContain("--proxy-server", relaxedArgs);
    }

    [Theory]
    [InlineData(null, true, "default_public_interface_only")]
    [InlineData("bad proxy", true, "default_public_interface_only")]
    [InlineData("socks5://127.0.0.1:1080", true, "disable_non_proxied_udp")]
    [InlineData("http://proxy.local:8080", true, "disable_non_proxied_udp")]
    [InlineData(null, false, null)]
    [InlineData("socks5://127.0.0.1:1080", false, null)]
    public void WebRtcPolicy_UsesSanitizedProxyAndProtectionToggle(string? proxy, bool enabled, string? policy)
    {
        var args = WebViewEnvironmentManager.BuildBrowserArguments(new AppSettings { WebRtcIpLeakProtection = enabled }, proxy);
        if (policy == null)
            Assert.DoesNotContain("--force-webrtc-ip-handling-policy", args);
        else
            Assert.Contains("--force-webrtc-ip-handling-policy=" + policy, args);
    }

    [Fact]
    public void NeedsAutoUpdate_DetectsMissingStaleFreshAndDisabled()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"AutoUpdateTest_{Guid.NewGuid():N}");
        try
        {
            var storage = new StorageService(tempDir);
            var filters = new FilterListService(storage);
            var listPath = Path.Combine(storage.FilterListsDirectory, "easylist.txt");
            var resourcesPath = Path.Combine(storage.FilterListsDirectory, "brave-resources.json");
            var now = new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);

            var sub = new FilterListSubscription
            {
                Id = "easylist",
                Name = "EasyList",
                FileName = "easylist.txt",
                Enabled = true,
                LastUpdatedUtc = now.AddDays(-1)
            };
            var settings = new AppSettings
            {
                AutoUpdateFilterLists = true,
                FilterListSubscriptions = [sub]
            };

            // Missing cache file on disk -> needs update
            Assert.True(filters.NeedsAutoUpdate(settings, now));

            // Fresh filter list still needs the missing Brave resource pack.
            File.WriteAllText(listPath, "||ads.example^");
            Assert.True(filters.NeedsAutoUpdate(settings, now));

            // Fresh filter list and resource pack -> no update needed.
            File.WriteAllText(resourcesPath, "{}");
            File.SetLastWriteTimeUtc(resourcesPath, now);
            Assert.False(filters.NeedsAutoUpdate(settings, now));

            // Older than 7 days -> needs update
            sub.LastUpdatedUtc = now.AddDays(-8);
            Assert.True(filters.NeedsAutoUpdate(settings, now));

            // A stale resource pack also needs update.
            sub.LastUpdatedUtc = now.AddDays(-1);
            File.SetLastWriteTimeUtc(resourcesPath, now.AddDays(-8));
            Assert.True(filters.NeedsAutoUpdate(settings, now));

            // AutoUpdate disabled -> false even when stale
            settings.AutoUpdateFilterLists = false;
            Assert.False(filters.NeedsAutoUpdate(settings, now));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task ScopedFilterRules_HandleResourceTypesDomainsAndExceptions()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ScopedFilterTest_{Guid.NewGuid():N}");
        try
        {
            var storage = new StorageService(tempDir);
            var filters = new FilterListService(storage);
            File.WriteAllText(Path.Combine(storage.FilterListsDirectory, "scoped.txt"), """
                ||metrics.cdn.test^$script,domain=news.com
                ||beacon.cdn.test^$~image,domain=~trusted.com
                ||global.cdn.test^
                @@||global.cdn.test^$script,domain=good.org
                """);

            var settings = new AppSettings
            {
                AdBlockEnabled = true,
                TrackerBlockEnabled = true,
                FilterListSubscriptions =
                [
                    new FilterListSubscription { Id = "scoped", Name = "Scoped", FileName = "scoped.txt", Enabled = true }
                ]
            };

            await filters.LoadCachedListsAsync(settings);
            var adblock = new AdBlockService(filters);

            // $script,domain=news.com
            Assert.True(adblock.ShouldBlock("https://metrics.cdn.test/collect.js", "www.news.com", false, settings, FilterResourceType.Script));
            Assert.False(adblock.ShouldBlock("https://metrics.cdn.test/logo.png", "www.news.com", false, settings, FilterResourceType.Image));
            Assert.False(adblock.ShouldBlock("https://metrics.cdn.test/collect.js", "other.org", false, settings, FilterResourceType.Script));

            // $~image,domain=~trusted.com
            Assert.True(adblock.ShouldBlock("https://beacon.cdn.test/ping", "random.org", false, settings, FilterResourceType.XmlHttpRequest));
            Assert.False(adblock.ShouldBlock("https://beacon.cdn.test/pixel.png", "random.org", false, settings, FilterResourceType.Image));
            Assert.False(adblock.ShouldBlock("https://beacon.cdn.test/ping", "trusted.com", false, settings, FilterResourceType.XmlHttpRequest));

            // Scoped @@ exception overriding global block
            Assert.True(adblock.ShouldBlock("https://global.cdn.test/mod.js", "bad.org", false, settings, FilterResourceType.Script));
            Assert.False(adblock.ShouldBlock("https://global.cdn.test/mod.js", "good.org", false, settings, FilterResourceType.Script));
            Assert.True(adblock.ShouldBlock("https://global.cdn.test/banner.png", "good.org", false, settings, FilterResourceType.Image));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void LegacySettingsJson_DefaultsSafelyToHardenedPrivacyValues()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"LegacySettingsTest_{Guid.NewGuid():N}");
        try
        {
            var storage = new StorageService(tempDir);
            File.WriteAllText(storage.SettingsPath, """
                {
                  "Theme": "Dark",
                  "SearchEngine": "Google",
                  "AdBlockEnabled": true
                }
                """);

            var loaded = storage.LoadSettings();

            Assert.Equal("Google", loaded.SearchEngine);
            Assert.Equal("Balanced", loaded.TrackingPreventionLevel);
            Assert.True(loaded.SendGlobalPrivacyControl);
            Assert.True(loaded.SendDoNotTrack);
            Assert.True(loaded.StripCrossSiteReferer);
            Assert.True(loaded.WebRtcIpLeakProtection);
            Assert.True(loaded.HardenChromiumFlags);
            Assert.Equal(string.Empty, loaded.CustomDohTemplate);
            Assert.False(loaded.ClearCookiesOnExit);
            Assert.False(loaded.ClearCacheOnExit);
            Assert.False(loaded.ClearHistoryOnExit);

            var fresh = new AppSettings();
            Assert.Equal("DuckDuckGo", fresh.SearchEngine);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
