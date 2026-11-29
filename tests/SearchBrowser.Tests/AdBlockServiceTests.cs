using SearchBrowser.Models;
using SearchBrowser.Services;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class AdBlockServiceTests
{
    private readonly AdBlockService _service = new();

    [Fact]
    public void ShouldBlock_AdAndTrackerSubresources_ReturnsTrue()
    {
        var settings = new AppSettings { AdBlockEnabled = true, TrackerBlockEnabled = true };

        Assert.True(_service.ShouldBlock("https://pagead2.googlesyndication.com/pagead/js/adsbygoogle.js", "example.com", false, settings));
        Assert.True(_service.ShouldBlock("https://sub.doubleclick.net/pixel", "news.ycombinator.com", false, settings));
        Assert.True(_service.ShouldBlock("https://www.google-analytics.com/analytics.js", "example.com", false, settings));
    }

    [Fact]
    public void ShouldBlock_MainDocument_SkipsAutomaticRules()
    {
        var settings = new AppSettings { AdBlockEnabled = true, TrackerBlockEnabled = true };

        Assert.False(_service.ShouldBlock("https://doubleclick.net/", "doubleclick.net", true, settings));
        Assert.False(_service.ShouldBlock("https://analytics.twitter.com/dashboard", "analytics.twitter.com", true, settings));
    }

    [Fact]
    public void ShouldBlock_AllowlistedPageHost_ReturnsFalse()
    {
        var settings = new AppSettings
        {
            AdBlockEnabled = true,
            TrackerBlockEnabled = true,
            AdBlockAllowlist = ["example.com"]
        };

        Assert.False(_service.ShouldBlock("https://doubleclick.net/ad.js", "www.example.com", false, settings));
        Assert.False(_service.ShouldBlock("https://google-analytics.com/ga.js", "blog.example.com", false, settings));
    }

    [Fact]
    public void ShouldBlock_CustomBlockedDomains_BlocksSubdomains()
    {
        var settings = new AppSettings
        {
            AdBlockEnabled = true,
            TrackerBlockEnabled = false,
            CustomBlockedDomains = ["badtracker.org"]
        };

        Assert.True(_service.ShouldBlock("https://cdn.badtracker.org/collect.js", "example.com", false, settings));
        Assert.True(_service.ShouldBlock("https://badtracker.org/", "badtracker.org", true, settings));
        Assert.False(_service.ShouldBlock("https://www.google-analytics.com/ga.js", "example.com", false, settings));
    }

    [Fact]
    public void ShouldBlock_DisabledOrMalformedUri_ReturnsFalse()
    {
        var disabled = new AppSettings { AdBlockEnabled = false, TrackerBlockEnabled = false };
        Assert.False(_service.ShouldBlock("https://doubleclick.net/ad.js", "example.com", false, disabled));

        var enabled = new AppSettings { AdBlockEnabled = true, TrackerBlockEnabled = true };
        Assert.False(_service.ShouldBlock("not a valid uri :::", "example.com", false, enabled));
        Assert.False(_service.ShouldBlock("data:image/png;base64,AAA", "example.com", false, enabled));
    }

    [Fact]
    public async Task FilterList_DoesNotTurnReplaceOrRewriteRulesIntoYouTubeBlocks()
    {
        var tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"YtFilterTest_{Guid.NewGuid():N}");
        try
        {
            var storage = new StorageService(tempDir);
            var filters = new FilterListService(storage);
            System.IO.File.WriteAllText(System.IO.Path.Combine(storage.FilterListsDirectory, "ublock-yt.txt"), """
                ||www.youtube.com/youtubei/v1/player?$xhr,1p,replace=/"adPlacements"/"no_ads"/
                ||youtube.com/youtubei/v1/get_watch?$xhr,1p,replace=/"adPlacements"/"no_ads"/
                ||www.youtube.com/watch?$xhr,1p,replace=/"adSlots"/"no_ads"/
                ||googlevideo.com/videoplayback?$rewrite=abp-resource:blank-mp4,domain=laurelberninteriors.com
                ||youtube.com/youtubei/v1/player/ad_break
                ||doubleclick.net^
                """);

            var settings = new AppSettings
            {
                AdBlockEnabled = true,
                TrackerBlockEnabled = true,
                FilterListSubscriptions =
                [
                    new FilterListSubscription { Id = "u1", Name = "Test", FileName = "ublock-yt.txt", Enabled = true }
                ]
            };

            await filters.LoadCachedListsAsync(settings);
            var adblock = new AdBlockService(filters);

            Assert.False(adblock.ShouldBlock("https://www.youtube.com/youtubei/v1/player?prettyPrint=false", "www.youtube.com", false, settings, FilterResourceType.XmlHttpRequest));
            Assert.False(adblock.ShouldBlock("https://www.youtube.com/youtubei/v1/get_watch?prettyPrint=false", "www.youtube.com", false, settings, FilterResourceType.XmlHttpRequest));
            Assert.False(adblock.ShouldBlock("https://www.youtube.com/api/stats/atr?ns=yt&v=123", "www.youtube.com", false, settings, FilterResourceType.XmlHttpRequest));
            Assert.False(adblock.ShouldBlock("https://rr1---sn-ab5l6nzk.googlevideo.com/videoplayback?expire=999999", "www.youtube.com", false, settings, FilterResourceType.Media));

            // Ad endpoints & networks remain blocked
            Assert.True(adblock.ShouldBlock("https://www.youtube.com/pagead/interaction/?ai=1", "www.youtube.com", false, settings, FilterResourceType.XmlHttpRequest));
            Assert.True(adblock.ShouldBlock("https://www.youtube.com/api/stats/ads?ns=yt", "www.youtube.com", false, settings, FilterResourceType.XmlHttpRequest));
            Assert.True(adblock.ShouldBlock("https://www.youtube.com/youtubei/v1/player/ad_break?key=abc", "www.youtube.com", false, settings, FilterResourceType.XmlHttpRequest));
            Assert.True(adblock.ShouldBlock("https://googleads.g.doubleclick.net/pagead/id", "www.youtube.com", false, settings, FilterResourceType.XmlHttpRequest));
        }
        finally
        {
            if (System.IO.Directory.Exists(tempDir))
                System.IO.Directory.Delete(tempDir, recursive: true);
        }
    }
}
