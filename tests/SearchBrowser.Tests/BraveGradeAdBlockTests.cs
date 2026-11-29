using System.IO;
using System.Text.Json;
using SearchBrowser.Models;
using SearchBrowser.Services;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class BraveGradeAdBlockTests
{
    [Fact]
    public async Task DomainPathRules_AndSafeCssSelectorValidation_WorkCorrectly()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"BraveAdBlockTest_{Guid.NewGuid():N}");
        try
        {
            var storage = new StorageService(tempDir);
            var filters = new FilterListService(storage);
            File.WriteAllText(Path.Combine(storage.FilterListsDirectory, "ublock-test.txt"), """
                ||exampleads.com/pagead/
                @@||exampleads.com/pagead/ok
                example.com##:-abp-contains(Sponsored)
                example.com##:has-text(Ad)
                ##.global-ad-banner
                example.com##.site-ad-slot
                """);

            var settings = new AppSettings
            {
                AdBlockEnabled = true,
                TrackerBlockEnabled = true,
                FilterListSubscriptions =
                [
                    new FilterListSubscription { Id = "t1", Name = "Test", FileName = "ublock-test.txt", Enabled = true }
                ]
            };

            await filters.LoadCachedListsAsync(settings);
            var adblock = new AdBlockService(filters);

            Assert.True(adblock.ShouldBlock("https://cdn.exampleads.com/pagead/js/ads.js", "publisher.org", false, settings));
            Assert.False(adblock.ShouldBlock("https://cdn.exampleads.com/pagead/ok/safe.js", "publisher.org", false, settings));
            Assert.False(adblock.ShouldBlock("https://exampleads.com/content/article.html", "publisher.org", false, settings));

            // Procedural selectors rejected cleanly
            Assert.False(FilterListService.IsSafeCssSelector(":-abp-contains(Sponsored)"));
            Assert.False(FilterListService.IsSafeCssSelector("div:has-text(Ad)"));
            Assert.False(FilterListService.IsSafeCssSelector("div { display: none; }"));
            Assert.True(FilterListService.IsSafeCssSelector(".site-ad-slot"));

            var cosmetic = adblock.BuildCosmeticHideScript("example.com", includeCookieBanners: false);
            Assert.Contains(".site-ad-slot", cosmetic);
            Assert.DoesNotContain(".global-ad-banner", cosmetic);
            Assert.DoesNotContain(":-abp-contains", cosmetic);

            var generic = filters.GetCosmeticResources("https://example.com/", ["global-ad-banner"], []);
            Assert.NotNull(generic);
            Assert.Contains(".global-ad-banner", generic.GenericSelectors);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void FirstPartyAdPaths_BlockAdEndpointsButNeverContentPlayback()
    {
        var adblock = new AdBlockService();
        var settings = new AppSettings { AdBlockEnabled = true, TrackerBlockEnabled = true };

        // YouTube ad/telemetry endpoints blocked first-party
        Assert.True(adblock.ShouldBlock("https://www.youtube.com/pagead/viewthroughconversion/123", "www.youtube.com", false, settings));
        Assert.True(adblock.ShouldBlock("https://www.youtube.com/api/stats/ads?ns=yt", "www.youtube.com", false, settings));
        Assert.True(adblock.ShouldBlock("https://www.youtube.com/ptracking?video_id=abc", "www.youtube.com", false, settings));

        // Video playback & player API endpoints never blocked
        Assert.False(adblock.ShouldBlock("https://www.youtube.com/watch?v=dQw4w9WgXcQ", "www.youtube.com", true, settings));
        Assert.False(adblock.ShouldBlock("https://www.youtube.com/youtubei/v1/player?key=test", "www.youtube.com", false, settings));
        Assert.False(adblock.ShouldBlock("https://rr3---sn-test.googlevideo.com/videoplayback?expire=123", "www.youtube.com", false, settings));

        // Facebook tracking blocked while GraphQL feed stays working
        Assert.True(adblock.ShouldBlock("https://www.facebook.com/tr/?id=123&ev=PageView", "www.facebook.com", false, settings));
        Assert.False(adblock.ShouldBlock("https://www.facebook.com/api/graphql/", "www.facebook.com", false, settings));
    }

    [Fact]
    public void ShieldScriptletService_BuildsYouTubePrunerFacebookHiderAndRespectsDisable()
    {
        var enabledSettings = new AppSettings
        {
            AdBlockEnabled = true,
            AdBlockAllowlist = ["trusted.org"]
        };

        var script = ShieldScriptletService.BuildDocumentStartShieldScript(enabledSettings);
        Assert.Contains("adPlacements", script);
        Assert.Contains("playerAds", script);
        Assert.Contains("ytInitialPlayerResponse", script);
        Assert.Contains("Sponsored", script);
        Assert.Contains("trusted.org", script);

        var disabledSettings = new AppSettings { AdBlockEnabled = false };
        Assert.Equal("window.__searchShieldActive = false;", ShieldScriptletService.BuildDocumentStartShieldScript(disabledSettings));
    }

    [Fact]
    public void StorageService_BackfillsUblockSubscriptionsIntoLegacyFiveListSettings()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"BackfillTest_{Guid.NewGuid():N}");
        try
        {
            var storage = new StorageService(tempDir);
            var defaults = FilterListService.CreateDefaultSubscriptions();
            var legacyFive = defaults.Take(5).ToList();
            var legacySettings = new AppSettings { FilterListSubscriptions = legacyFive };
            File.WriteAllText(storage.SettingsPath, JsonSerializer.Serialize(legacySettings));

            var loaded = storage.LoadSettings();
            Assert.Equal(defaults.Count, loaded.FilterListSubscriptions.Count);
            Assert.Equal(defaults.Count, loaded.FilterListSubscriptions
                .Select(subscription => subscription.Id)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count());
            Assert.All(defaults, expected => Assert.Contains(loaded.FilterListSubscriptions, actual => actual.Id == expected.Id));
            Assert.Contains(loaded.FilterListSubscriptions, s => s.Id == "ublock-filters" && s.Enabled);
            Assert.Contains(loaded.FilterListSubscriptions, s => s.Id == "ublock-privacy" && s.Enabled);
            Assert.Contains(loaded.FilterListSubscriptions, s => s.Id == "ublock-quick-fixes" && s.Enabled);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
