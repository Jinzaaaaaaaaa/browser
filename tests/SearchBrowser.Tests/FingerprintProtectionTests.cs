using SearchBrowser.Models;
using SearchBrowser.Services;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class FingerprintProtectionTests
{
    [Fact]
    public void SiteModes_AreIndependentOfTheAdBlockShieldMode()
    {
        var settings = new AppSettings
        {
            FingerprintProtectionMode = FingerprintProtectionMode.Balanced,
            SiteShieldModes = new Dictionary<string, SiteShieldMode>
            {
                ["shop.example"] = SiteShieldMode.Off
            }
        };

        Assert.Equal(FingerprintProtectionMode.Balanced,
            FingerprintProtectionModeStore.GetMode(settings, "https://shop.example/checkout"));

        FingerprintProtectionModeStore.SetOverride(settings, "shop.example", FingerprintProtectionMode.Strict);
        Assert.Equal(FingerprintProtectionMode.Strict,
            FingerprintProtectionModeStore.GetMode(settings, "pay.shop.example"));

        FingerprintProtectionModeStore.SetOverride(settings, "shop.example", null);
        Assert.Equal(FingerprintProtectionMode.Balanced,
            FingerprintProtectionModeStore.GetMode(settings, "pay.shop.example"));
    }

    [Fact]
    public void DocumentScript_DerivesStableSiteAndProfileSpecificValues()
    {
        using var service = new FingerprintProtectionService();
        var settings = new AppSettings { FingerprintProtectionMode = FingerprintProtectionMode.Balanced };

        var first = service.BuildDocumentScript(settings, "https://shop.example/page", "space-a", isPrivate: false);
        var sameContext = service.BuildDocumentScript(settings, "https://shop.example/other", "space-a", isPrivate: false);
        var otherSite = service.BuildDocumentScript(settings, "https://news.example/", "space-a", isPrivate: false);
        var otherSpace = service.BuildDocumentScript(settings, "https://shop.example/", "space-b", isPrivate: false);
        var privateContext = service.BuildDocumentScript(settings, "https://shop.example/", "space-a", isPrivate: true);

        Assert.NotEmpty(first);
        Assert.Equal(first, sameContext);
        Assert.NotEqual(first, otherSite);
        Assert.NotEqual(first, otherSpace);
        Assert.NotEqual(first, privateContext);
        Assert.DoesNotContain("window.__searchFingerprint", first, StringComparison.Ordinal);
    }

    [Fact]
    public void DocumentScript_RotatesWhenBrowserSessionKeyChanges()
    {
        var settings = new AppSettings { FingerprintProtectionMode = FingerprintProtectionMode.Balanced };
        using var firstSession = new FingerprintProtectionService();
        using var secondSession = new FingerprintProtectionService();

        Assert.NotEqual(
            firstSession.BuildDocumentScript(settings, "https://shop.example/", "space-a", isPrivate: false),
            secondSession.BuildDocumentScript(settings, "https://shop.example/", "space-a", isPrivate: false));
    }

    [Fact]
    public void DocumentScript_DisabledIsEmptyAndStrictAddsWebGlReadbackGuard()
    {
        using var service = new FingerprintProtectionService();
        var settings = new AppSettings { FingerprintProtectionMode = FingerprintProtectionMode.Disabled };

        Assert.Empty(service.BuildDocumentScript(settings, "https://shop.example/", "space-a", isPrivate: false));

        settings.FingerprintProtectionMode = FingerprintProtectionMode.Balanced;
        var balancedScript = service.BuildDocumentScript(settings, "https://shop.example/", "space-a", isPrivate: false);
        Assert.Contains("getImageData", balancedScript, StringComparison.Ordinal);
        Assert.Contains("const mode = 'balanced';", balancedScript, StringComparison.Ordinal);

        settings.FingerprintProtectionMode = FingerprintProtectionMode.Strict;
        var script = service.BuildDocumentScript(settings, "https://shop.example/", "space-a", isPrivate: false);
        Assert.Contains("const mode = 'strict';", script, StringComparison.Ordinal);

        Assert.Contains("getImageData", script, StringComparison.Ordinal);
        Assert.Contains("toDataURL", script, StringComparison.Ordinal);
        Assert.Contains("toBlob", script, StringComparison.Ordinal);
        Assert.Contains("getSupportedExtensions", script, StringComparison.Ordinal);
        Assert.Contains("readPixels", script, StringComparison.Ordinal);
        Assert.DoesNotContain("AudioContext.prototype", script, StringComparison.Ordinal);
        Assert.DoesNotContain("navigator.userAgent", script, StringComparison.Ordinal);
    }
}
