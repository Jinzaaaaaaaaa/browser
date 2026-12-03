using System.IO;
using SearchBrowser.Models;
using SearchBrowser.Services;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class FilterListServiceTests
{
    [Fact]
    public void ParseFilterList_DomainExceptionThirdPartyAndCosmeticRules()
    {
        var rules = new CompiledFilterRules();
        const string sample = """
            ! Title: Test List
            [Adblock Plus 2.0]
            ||ads.test^
            ||tracker.test^$third-party
            @@||allowed.ads.test^
            ||safe.example.com^$elemhide
            /adserver/banner.js
            news.example.com##.promo-banner
            ##.global-ad-slot
            """;

        int parsed = FilterListService.ParseFilterList(sample, rules);

        Assert.True(parsed >= 6);
        Assert.Contains("ads.test", rules.BlockedDomains);
        Assert.Contains("tracker.test", rules.ThirdPartyBlockedDomains);
        Assert.Contains("allowed.ads.test", rules.ExceptionDomains);
        Assert.DoesNotContain("safe.example.com", rules.BlockedDomains);
        Assert.Contains("/adserver/banner.js", rules.ThirdPartyPathPatterns);
        Assert.Contains(".promo-banner", rules.HostCosmeticSelectors["news.example.com"]);
        Assert.Contains(".global-ad-slot", rules.GlobalCosmeticSelectors);
    }

    [Fact]
    public async Task AdBlockService_WithFilterRules_RespectsThirdPartyExceptionsAndMainDoc()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"FilterTest_{Guid.NewGuid():N}");
        try
        {
            var storage = new StorageService(tempDir);
            var filterService = new FilterListService(storage);
            var listPath = Path.Combine(storage.FilterListsDirectory, "easylist.txt");
            File.WriteAllText(listPath, """
                ||ads.example.net^
                ||tp-only.example.org^$third-party
                @@||ok.ads.example.net^
                """);

            var settings = new AppSettings
            {
                AdBlockEnabled = true,
                TrackerBlockEnabled = true,
                FilterListSubscriptions =
                [
                    new FilterListSubscription { Id = "easylist", Name = "EasyList", FileName = "easylist.txt", Enabled = true }
                ]
            };

            await filterService.LoadCachedListsAsync(settings);
            var adblock = new AdBlockService(filterService);

            // Subdomain block
            Assert.True(adblock.ShouldBlock("https://sub.ads.example.net/script.js", "publisher.com", false, settings));
            // Exception override
            Assert.False(adblock.ShouldBlock("https://ok.ads.example.net/script.js", "publisher.com", false, settings));
            // Third-party only rule: blocked on other site, allowed first-party
            Assert.True(adblock.ShouldBlock("https://tp-only.example.org/track.js", "publisher.com", false, settings));
            Assert.False(adblock.ShouldBlock("https://tp-only.example.org/app.js", "tp-only.example.org", false, settings));
            // Main document never blocked
            Assert.False(adblock.ShouldBlock("https://ads.example.net/", "ads.example.net", true, settings));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void DefaultSubscriptions_AndCookieBannerCosmeticScript_WorkAsExpected()
    {
        var defaults = FilterListService.CreateDefaultSubscriptions();
        Assert.Equal(18, defaults.Count);
        Assert.Equal(defaults.Count, defaults.Select(subscription => subscription.Id)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count());
        Assert.Contains(defaults, d => d.Id == "fanboy-cookie" && !d.Enabled);
        Assert.Contains(defaults, d => d.Id == "fanboy-annoyance" && !d.Enabled);
        Assert.Contains(defaults, d => d.Id == "ublock-filters" && d.Enabled);
        Assert.Contains(defaults, d => d.Id == "ublock-privacy" && d.Enabled);
        Assert.Contains(defaults, d => d.Id == "ublock-quick-fixes" && d.Enabled);

        var adblock = new AdBlockService();
        var withCookies = adblock.BuildCosmeticHideScript("example.com", includeCookieBanners: true);
        var withoutCookies = adblock.BuildCosmeticHideScript("example.com", includeCookieBanners: false);

        Assert.Contains("__search_cookie_hide", withCookies);
        Assert.DoesNotContain("__search_cookie_hide", withoutCookies);
    }
}
