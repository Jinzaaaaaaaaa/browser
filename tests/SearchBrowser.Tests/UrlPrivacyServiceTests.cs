using SearchBrowser.Models;
using SearchBrowser.Services;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class UrlPrivacyServiceTests
{
    [Fact]
    public void CleanUrl_StripsTrackingParamsAndPreservesLegitParamsAndFragment()
    {
        var settings = new AppSettings { StripTrackingParams = true, HttpsOnlyMode = true };

        var cleaned = UrlPrivacyService.CleanUrl(
            "https://example.com/article?id=42&utm_source=x&fbclid=abc123&sort=asc&gclid=xyz#comments",
            settings,
            out bool modified,
            out bool upgraded);

        Assert.True(modified);
        Assert.False(upgraded);
        Assert.Equal("https://example.com/article?id=42&sort=asc#comments", cleaned);
    }

    [Fact]
    public void CleanUrl_UpgradesHttpToHttpsUnlessLocalOrAllowlisted()
    {
        var settings = new AppSettings
        {
            StripTrackingParams = true,
            HttpsOnlyMode = true,
            HttpAllowlist = ["legacy.example.org"]
        };

        var upgradedUrl = UrlPrivacyService.CleanUrl("http://example.com/path?utm_medium=email", settings, out bool mod1, out bool upg1);
        Assert.True(mod1);
        Assert.True(upg1);
        Assert.Equal("https://example.com/path", upgradedUrl);

        var localUrl = UrlPrivacyService.CleanUrl("http://localhost:3000/test?utm_source=dev", settings, out bool mod2, out bool upg2);
        Assert.True(mod2);
        Assert.False(upg2);
        Assert.Equal("http://localhost:3000/test", localUrl);

        var lanIp = UrlPrivacyService.CleanUrl("http://192.168.1.10/admin", settings, out bool mod3, out bool upg3);
        Assert.False(mod3);
        Assert.False(upg3);
        Assert.Equal("http://192.168.1.10/admin", lanIp);

        var allowlisted = UrlPrivacyService.CleanUrl("http://www.legacy.example.org/login", settings, out bool mod4, out bool upg4);
        Assert.False(mod4);
        Assert.False(upg4);
        Assert.Equal("http://www.legacy.example.org/login", allowlisted);
    }

    [Fact]
    public void CleanUrl_LeavesInternalSchemesUntouched()
    {
        var settings = new AppSettings { StripTrackingParams = true, HttpsOnlyMode = true };
        Assert.Equal("search://newtab", UrlPrivacyService.CleanUrl("search://newtab", settings, out bool mod, out _));
        Assert.False(mod);
    }
}
