using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using SearchBrowser.Models;
using SearchBrowser.Services;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class ShieldRegressionTests
{
    [Fact]
    public void FreshInstallDefaults_UseBalancedStandardAndDisabledCookieBannerFiltering()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ShieldFresh_{Guid.NewGuid():N}");
        try
        {
            var storage = new StorageService(tempDir);
            var settings = storage.LoadSettings();

            Assert.Equal("Balanced", settings.TrackingPreventionLevel);
            Assert.Equal(SiteShieldMode.Standard, settings.DefaultShieldMode);
            Assert.True(settings.AdaptiveShieldEnabled);
            Assert.False(settings.BlockCookieBanners);
            Assert.False(settings.StreamFriendlyVideoCapture);
            Assert.Equal(SiteShieldModeStore.CurrentMigrationVersion, settings.ShieldPolicyVersion);

            var fanboyCookie = Assert.Single(settings.FilterListSubscriptions, s => s.Id == "fanboy-cookie");
            Assert.False(fanboyCookie.Enabled);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void LegacySettingsMigration_IsIdempotentAndPreservesExplicitPrivacyAndAllowlist()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ShieldMigrate_{Guid.NewGuid():N}");
        try
        {
            var storage = new StorageService(tempDir);
            var legacySubs = FilterListService.CreateDefaultSubscriptions();
            var cookieSub = legacySubs.First(s => s.Id == "fanboy-cookie");
            cookieSub.Enabled = true; // Simulate legacy enabled subscription

            var legacy = new AppSettings
            {
                TrackingPreventionLevel = "Strict",
                BlockCookieBanners = true,
                AdBlockAllowlist = ["www.bank.example", "docs.local"],
                FilterListSubscriptions = legacySubs,
                ShieldPolicyVersion = 0
            };
            File.WriteAllText(storage.SettingsPath, JsonSerializer.Serialize(legacy));

            var loadedOnce = storage.LoadSettings();
            Assert.Equal("Strict", loadedOnce.TrackingPreventionLevel);
            Assert.True(loadedOnce.BlockCookieBanners);
            Assert.True(loadedOnce.FilterListSubscriptions.First(s => s.Id == "fanboy-cookie").Enabled);
            Assert.Equal(SiteShieldMode.Off, SiteShieldModeStore.GetMode(loadedOnce, "bank.example"));
            Assert.Equal(SiteShieldMode.Off, SiteShieldModeStore.GetMode(loadedOnce, "docs.local"));
            Assert.Equal(SiteShieldModeStore.CurrentMigrationVersion, loadedOnce.ShieldPolicyVersion);

            // Second load / normalization must be idempotent and preserve user-changed modes
            SiteShieldModeStore.SetMode(loadedOnce, "bank.example", SiteShieldMode.Compatible);
            storage.SaveSettings(loadedOnce);

            var loadedTwice = storage.LoadSettings();
            Assert.Equal(SiteShieldMode.Compatible, SiteShieldModeStore.GetMode(loadedTwice, "bank.example"));
            Assert.Equal(SiteShieldMode.Off, SiteShieldModeStore.GetMode(loadedTwice, "docs.local"));
            Assert.DoesNotContain("bank.example", loadedTwice.AdBlockAllowlist, StringComparer.OrdinalIgnoreCase);
            Assert.Contains("docs.local", loadedTwice.AdBlockAllowlist, StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ShieldPolicyResolver_ResolvesFourModes_AndPreservesCoreSecurityInAllModes()
    {
        var settings = new AppSettings
        {
            AdBlockEnabled = true,
            TrackerBlockEnabled = true,
            BlockCookieBanners = false,
            CustomBlockedDomains = ["evil-malware.test"]
        };
        SiteShieldModeStore.SetMode(settings, "agg.example", SiteShieldMode.Aggressive);
        SiteShieldModeStore.SetMode(settings, "std.example", SiteShieldMode.Standard);
        SiteShieldModeStore.SetMode(settings, "compat.example", SiteShieldMode.Compatible);
        SiteShieldModeStore.SetMode(settings, "off.example", SiteShieldMode.Off);

        var agg = ShieldPolicyResolver.ResolveForPage(settings, "https://agg.example/");
        Assert.Equal(SiteShieldMode.Aggressive, agg.EffectiveMode);
        Assert.False(agg.EnableDestructiveDomRemoval);
        Assert.True(agg.EnableHeuristics);
        Assert.True(agg.EnableCosmeticHiding);
        Assert.True(agg.CoreSecurityActive);

        settings.AllowDestructiveDomRemoval = true;
        Assert.True(ShieldPolicyResolver.ResolveForPage(settings, "https://agg.example/").EnableDestructiveDomRemoval);
        Assert.False(ShieldPolicyResolver.ResolveForPage(settings, "https://std.example/").EnableDestructiveDomRemoval);
        settings.AllowDestructiveDomRemoval = false;

        var std = ShieldPolicyResolver.ResolveForPage(settings, "https://std.example/");
        Assert.Equal(SiteShieldMode.Standard, std.EffectiveMode);
        Assert.False(std.EnableDestructiveDomRemoval);
        Assert.True(std.EnableCosmeticHiding);
        Assert.True(std.EnableHeuristics);
        Assert.True(std.CoreSecurityActive);

        var compat = ShieldPolicyResolver.ResolveForPage(settings, "https://compat.example/");
        Assert.Equal(SiteShieldMode.Compatible, compat.EffectiveMode);
        Assert.False(compat.EnableHeuristics);
        Assert.False(compat.EnableCosmeticHiding);
        Assert.False(compat.EnableCspInterception);
        Assert.True(compat.PreserveReferer);
        Assert.True(compat.CoreSecurityActive);

        var off = ShieldPolicyResolver.ResolveForPage(settings, "https://off.example/");
        Assert.Equal(SiteShieldMode.Off, off.EffectiveMode);
        Assert.False(off.EnableNetworkAdBlocking);
        Assert.False(off.EnableCosmeticHiding);
        Assert.True(off.CoreSecurityActive);

        // Core security custom domain block remains active even when Shield is Off for the site!
        var adblock = new AdBlockService();
        Assert.True(adblock.ShouldBlock(
            "https://evil-malware.test/payload.js",
            "off.example",
            false,
            settings,
            FilterResourceType.Script,
            "https://off.example/",
            "GET",
            out _,
            out _,
            out var kind));
        Assert.Equal(FilterBlockKind.Security, kind);
    }

    [Fact]
    public void CookieBannerPolicy_IsIndependentlyConfigurable_AndUsesSafeTargetedSelectors()
    {
        var settings = new AppSettings
        {
            AdBlockEnabled = true,
            BlockCookieBanners = false
        };
        SiteShieldModeStore.SetCookieBannerOverride(settings, "news.example", true);
        SiteShieldModeStore.SetMode(settings, "fragile.example", SiteShieldMode.Compatible);
        SiteShieldModeStore.SetCookieBannerOverride(settings, "fragile.example", true);

        Assert.True(ShieldPolicyResolver.ResolveForPage(settings, "https://news.example/").EnableCookieBannerHiding);
        Assert.False(ShieldPolicyResolver.ResolveForPage(settings, "https://other.example/").EnableCookieBannerHiding);
        Assert.False(ShieldPolicyResolver.ResolveForPage(settings, "https://fragile.example/").EnableCookieBannerHiding);

        Assert.DoesNotContain("cookie-consent", AdBlockService.CookieBannerHideScript);
        Assert.DoesNotContain("cookie-banner", AdBlockService.CookieBannerHideScript);
        Assert.Contains("unlockIfBannerLockedScroll", AdBlockService.CookieBannerHideScript);
    }

    [Fact]
    public void CompatibilityPolicies_AreContextScoped_AndContinueBlockingUnrelatedAds()
    {
        var settings = new AppSettings
        {
            AdBlockEnabled = true,
            TrackerBlockEnabled = true,
            CustomBlockedDomains = ["blocked-by-user.test"]
        };
        var adblock = new AdBlockService();

        // Essential Stripe script on shop checkout: allowed + Referer preserved + cosmetics disabled in context
        var stripeScriptUri = new Uri("https://js.stripe.com/v3/");
        var stripePolicy = ShieldPolicyResolver.Resolve(settings, "shop.example", stripeScriptUri, FilterResourceType.Script, isMainDocument: false);
        Assert.True(stripePolicy.AllowEssentialCompatibilityResource);
        Assert.True(stripePolicy.PreserveReferer);
        Assert.False(stripePolicy.EnableCosmeticHiding);
        Assert.False(adblock.ShouldBlock(stripeScriptUri.AbsoluteUri, "shop.example", false, settings, FilterResourceType.Script, "https://shop.example/checkout", "GET", out _, out _, stripeScriptUri, stripePolicy));

        // Scoped path rule: gstatic /recaptcha/ allowed, unrelated gstatic paths are not exempted
        var recaptchaUri = new Uri("https://www.gstatic.com/recaptcha/api2/v123/recaptcha__en.js");
        Assert.True(ShieldPolicyResolver.Resolve(settings, "shop.example", recaptchaUri, FilterResourceType.Script, false).AllowEssentialCompatibilityResource);
        var otherGstaticUri = new Uri("https://www.gstatic.com/other/script.js");
        Assert.False(ShieldPolicyResolver.Resolve(settings, "shop.example", otherGstaticUri, FilterResourceType.Script, false).AllowEssentialCompatibilityResource);

        // Unrelated ad network on checkout page must still be blocked
        var adUri = new Uri("https://pagead2.googlesyndication.com/pagead/js/adsbygoogle.js");
        var adPolicy = ShieldPolicyResolver.Resolve(settings, "shop.example", adUri, FilterResourceType.Script, false);
        Assert.False(adPolicy.AllowEssentialCompatibilityResource);
        Assert.True(adblock.ShouldBlock(adUri.AbsoluteUri, "shop.example", false, settings, FilterResourceType.Script, "https://shop.example/checkout", "GET", out _, out _, adUri, adPolicy));

        // Security audit: malicious subdomains, misleading URL paths, UserInfo, and nested ad iframes must NOT bypass Shield
        Assert.False(SiteCompatibilityService.Evaluate(new Uri("https://evil.stripe.com/steal.js"), "shop.example", FilterResourceType.Script, false).IsMatched);
        Assert.False(SiteCompatibilityService.Evaluate(new Uri("https://ads.stripe.com/ad.js"), "shop.example", FilterResourceType.Script, false).IsMatched);
        Assert.False(SiteCompatibilityService.Evaluate(new Uri("https://js.stripe.com/pagead/ad.js"), "shop.example", FilterResourceType.Script, false).IsMatched);
        Assert.False(SiteCompatibilityService.Evaluate(new Uri("https://user:pass@js.stripe.com/v3/"), "shop.example", FilterResourceType.Script, false).IsMatched);
        Assert.False(SiteCompatibilityService.Evaluate(new Uri("https://evil-ad.example/checkout/oauth/ad.html"), "evil-ad.example", FilterResourceType.Subdocument, false).IsMatched);
        Assert.True(ShieldPolicyResolver.ResolveForPage(settings, "https://evil-ad.example/checkout/payment").EnableCosmeticHiding);

        // Nested iframe inside checkout.stripe.com requesting doubleclick.net must still be blocked
        var nestedAdUri = new Uri("https://doubleclick.net/pixel");
        Assert.True(adblock.ShouldBlock(nestedAdUri.AbsoluteUri, "checkout.stripe.com", false, settings, FilterResourceType.Image, "https://checkout.stripe.com/", "GET", out _, out _, nestedAdUri));
    }

    [Fact]
    public void AdaptiveShield_RecoveryDoesNotLeakAcrossTabsOriginsOrNavigations()
    {
        var now = DateTimeOffset.UtcNow;
        var adaptive = new AdaptiveShieldService(() => now);
        var settings = new AppSettings { AdaptiveShieldEnabled = true, DefaultShieldMode = SiteShieldMode.Standard };
        var tabA = new BrowserTab { Id = "tab-a", Url = "https://broken.example/app", DisplayHost = "broken.example" };
        var tabB = new BrowserTab { Id = "tab-b", Url = "https://other.example/app", DisplayHost = "other.example" };

        adaptive.BeginNavigation(tabA.Id, tabA.Url, tabA.DisplayHost);
        adaptive.RecordBlockedResource(tabA.Id, tabA.DisplayHost, FilterResourceType.Script);
        adaptive.RecordUserReload(tabA.Id, tabA.Url);
        adaptive.RecordUserReload(tabA.Id, tabA.Url);
        Assert.True(adaptive.Evaluate(settings, tabA).ShouldPrompt);

        // Unrelated tab / origin remains unaffected
        adaptive.BeginNavigation(tabB.Id, tabB.Url, tabB.DisplayHost);
        Assert.False(adaptive.Evaluate(settings, tabB).ShouldPrompt);
        Assert.Equal(SiteShieldMode.Standard, SiteShieldModeStore.GetMode(settings, "other.example"));

        // Navigating tabA to a new origin clears all prior breakage state
        tabA.Url = "https://clean.example/home";
        tabA.DisplayHost = "clean.example";
        adaptive.BeginNavigation(tabA.Id, tabA.Url, tabA.DisplayHost);
        Assert.False(adaptive.Evaluate(settings, tabA).ShouldPrompt);
    }

    [Fact]
    public void NonDestructiveCosmeticScript_AndObserverLoopFix_PreventDomRemovalInStandardMode()
    {
        var resources = new NativeCosmeticResources(
            HideSelectors: [".ad-slot"],
            ProceduralActions: ["""{"selector":".promo","action":{"type":"remove"}}"""],
            Exceptions: [],
            InjectedScript: string.Empty,
            Generichide: false,
            GenericSelectors: []);

        var standardScript = AdBlockPageScriptService.BuildDocumentStartRulesScript(
            "https://spa.example/app",
            resources,
            allowDestructiveDomRemoval: false);
        Assert.Contains("const allowDestructiveRemove = false;", standardScript);
        Assert.Contains("hideNonDestructive(element)", standardScript);
        Assert.Contains("observer?.disconnect();", standardScript);

        var aggressiveScript = AdBlockPageScriptService.BuildDocumentStartRulesScript(
            "https://spa.example/app",
            resources,
            allowDestructiveDomRemoval: true);
        Assert.Contains("const allowDestructiveRemove = true;", aggressiveScript);

        Assert.Contains("window.gtag", AdBlockService.GetBlockedScriptBody("https://www.googletagmanager.com/gtag/js?id=G-123"));
        Assert.Contains("window.ga", AdBlockService.GetBlockedScriptBody("https://www.google-analytics.com/analytics.js"));
        Assert.Contains("window.fbq", AdBlockService.GetBlockedScriptBody("https://connect.facebook.net/en_US/fbevents.js"));
    }

    [Fact]
    public void AdaptiveShield_ResistsManipulatedSignals_AndProtectsStateSensitiveSessions()
    {
        var now = DateTimeOffset.UtcNow;
        var adaptive = new AdaptiveShieldService(() => now);
        var settings = new AppSettings { AdaptiveShieldEnabled = true, DefaultShieldMode = SiteShieldMode.Standard };
        var tab = new BrowserTab { Id = "tab-1", Url = "https://app.example/dashboard", DisplayHost = "app.example" };

        adaptive.BeginNavigation(tab.Id, tab.Url, tab.DisplayHost);

        // Lone JS console errors without blocked scripts must NOT trigger recovery
        for (int i = 0; i < 10; i++)
            adaptive.RecordConsoleError(tab.Id);
        Assert.False(adaptive.Evaluate(settings, tab).ShouldPrompt);

        // Rapid reloads with 0 blocked scripts must NOT trigger recovery
        adaptive.RecordUserReload(tab.Id, tab.Url);
        adaptive.RecordUserReload(tab.Id, tab.Url);
        Assert.False(adaptive.Evaluate(settings, tab).ShouldPrompt);

        // Corroborated blocked scripts + repeated reloads -> recommends Compatible (never Off)
        adaptive.BeginNavigation(tab.Id, "https://app.example/feed", tab.DisplayHost);
        adaptive.RecordBlockedResource(tab.Id, tab.DisplayHost, FilterResourceType.Script);
        adaptive.RecordUserReload(tab.Id, "https://app.example/feed");
        adaptive.RecordUserReload(tab.Id, "https://app.example/feed");

        var rec = adaptive.Evaluate(settings, tab);
        Assert.True(rec.ShouldPrompt);
        Assert.Equal(SiteShieldMode.Compatible, rec.RecommendedMode);

        // Checkout / active audio call / active download are flagged state-sensitive
        var checkoutTab = new BrowserTab { Id = "tab-2", Url = "https://shop.example/checkout", DisplayHost = "shop.example" };
        Assert.True(AdaptiveShieldService.IsStateSensitiveSession(checkoutTab, checkoutTab.Url, checkoutTab.DisplayHost));
        var callTab = new BrowserTab { Id = "tab-3", Url = "https://discord.com/channels/@me", DisplayHost = "discord.com", IsPlayingAudio = true };
        Assert.True(AdaptiveShieldService.IsStateSensitiveSession(callTab, callTab.Url, callTab.DisplayHost));
    }

    [Fact]
    public void StreamingSettings_AndScreenCapturePermissions_PreserveGpuAndNativePrompts()
    {
        var defaultArgs = WebViewEnvironmentManager.BuildBrowserArguments(new AppSettings());
        Assert.DoesNotContain("--disable-direct-composition-video-overlays", defaultArgs);
        Assert.DoesNotContain("--disable-gpu", defaultArgs);

        var streamArgs = WebViewEnvironmentManager.BuildBrowserArguments(new AppSettings { StreamFriendlyVideoCapture = true });
        Assert.Contains("--disable-direct-composition-video-overlays", streamArgs);
        Assert.DoesNotContain("--disable-gpu", streamArgs);

        // ScreenCapture: foreground same-origin allowed; background or cross-origin iframe denied
        Assert.True(PermissionService.CanRequestScreenCapture("https://discord.com/channels/1", "https://discord.com/channels/1", isForeground: true));
        Assert.False(PermissionService.CanRequestScreenCapture("https://discord.com/channels/1", "https://discord.com/channels/1", isForeground: false));
        Assert.False(PermissionService.CanRequestScreenCapture("https://evil.example/embed", "https://discord.com/channels/1", isForeground: true));

        // OAuth / 3DS popup safety
        Assert.True(WebViewPrivacyPolicyService.IsSafePopupUrl("about:blank"));
        Assert.True(WebViewPrivacyPolicyService.IsSafePopupUrl("https://acs.bank.example/3ds/challenge"));
        Assert.False(WebViewPrivacyPolicyService.IsSafePopupUrl("javascript:alert(1)"));
    }

    [Fact]
    public void SiteDiagnostics_RecordsShieldEventsInBoundedBuffer_WithoutSensitiveUrlsOrTokens()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ShieldDiag_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempDir);
            var diag = new SiteDiagnosticsService(Path.Combine(tempDir, "diag.jsonl"), () => false);

            for (int i = 0; i < 220; i++)
            {
                diag.RecordBlockedRequest(
                    "https://shop.example/checkout?card=4111&token=secret",
                    $"https://tracker{i}.example/collect?auth=xyz",
                    "Script",
                    "filter-list-engine",
                    SiteShieldMode.Standard);
            }

            diag.RecordCompatibilityException(
                "https://shop.example/checkout?session=secret",
                "https://js.stripe.com/v3/?key=pk_live_123",
                "Script",
                "compat-stripe",
                CompatibilityCategory.Payment,
                SiteShieldMode.Standard);
            diag.RecordAllowedRequest(
                "https://shop.example/checkout?session=secret",
                "https://metrics.example/collect?token=private",
                "Subdocument",
                "site-allowlist",
                SiteShieldMode.Standard);

            var recent = diag.GetRecentEntries("shop.example", maxCount: 250);
            Assert.Equal(200, recent.Count);
            Assert.Contains(recent, e => e.Event == "compatibility-exception" && e.RequestHost == "js.stripe.com");
            Assert.Contains(recent, e => e.Event == "allowed-request" && e.RequestHost == "metrics.example" && e.Source == "site-allowlist");
            Assert.All(recent, e =>
            {
                Assert.DoesNotContain("secret", e.PageHost ?? string.Empty);
                Assert.DoesNotContain("pk_live_123", e.RequestHost ?? string.Empty);
                Assert.DoesNotContain("?", e.RequestHost ?? string.Empty);
            });
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}

[Collection("WPF tests")]
public sealed class ShieldWebViewIntegrationTests
{
    [Fact]
    public async Task WebView2_StandardMode_HidesNonDestructively_AndDoesNotPatchSetAttribute()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"ShieldWebView_{Guid.NewGuid():N}");
        using var portProbe = new TcpListener(IPAddress.Loopback, 0);
        portProbe.Start();
        var port = ((IPEndPoint)portProbe.LocalEndpoint).Port;
        portProbe.Stop();

        var baseUrl = $"http://localhost:{port}/";
        using var listener = new HttpListener();
        listener.Prefixes.Add(baseUrl);
        listener.Start();

        var server = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext context;
                try { context = await listener.GetContextAsync(); }
                catch (HttpListenerException) { return; }
                catch (ObjectDisposedException) { return; }

                const string html = """
                    <!doctype html>
                    <html>
                    <body>
                        <div id="spa-root"><span id="node-target" class="ad-removed-target">promo</span></div>
                        <script>
                            window.__setAttrIsNative = Element.prototype.setAttribute.toString().includes('[native code]');
                        </script>
                    </body>
                    </html>
                    """;
                var bytes = Encoding.UTF8.GetBytes(html);
                context.Response.StatusCode = 200;
                context.Response.ContentType = "text/html; charset=utf-8";
                context.Response.ContentLength64 = bytes.Length;
                await context.Response.OutputStream.WriteAsync(bytes);
                context.Response.Close();
            }
        });

        try
        {
            Directory.CreateDirectory(directory);
            await WpfTestHost.RunAsync(async app =>
            {
                var storage = new StorageService(Path.Combine(directory, "data"));
                Directory.CreateDirectory(storage.FilterListsDirectory);
                File.WriteAllText(Path.Combine(storage.FilterListsDirectory, "spa-test.txt"), "localhost##.ad-removed-target:remove()");
                var settings = new AppSettings
                {
                    AdBlockEnabled = true,
                    TrackerBlockEnabled = true,
                    SpellCheckingEnabled = false,
                    DefaultShieldMode = SiteShieldMode.Standard,
                    AutoUpdateFilterLists = false,
                    FilterListSubscriptions =
                    [
                        new FilterListSubscription
                        {
                            Id = "spa-test",
                            Name = "SPA test",
                            FileName = "spa-test.txt",
                            Enabled = true
                        }
                    ]
                };
                var filters = new FilterListService(storage);
                await filters.LoadCachedListsAsync(settings);
                var webView = new WebView2();
                var window = new Window
                {
                    Content = webView,
                    Width = 480,
                    Height = 320,
                    Left = -10000,
                    Top = -10000,
                    Opacity = 0.01,
                    ShowInTaskbar = false,
                    WindowStyle = WindowStyle.ToolWindow
                };
                var envManager = new WebViewEnvironmentManager(storage, () => settings);
                var space = new Space { Id = "test", Name = "Test", ProfileFolderName = "test_profile" };

                try
                {
                    window.Show();
                    await WebViewPrivacyPolicyService.EnsureInitializedWithSpaceEnvironmentAsync(webView, envManager, space, isPrivate: false);
                    var core = webView.CoreWebView2!;
                    await WebViewPrivacyPolicyService.ApplyCorePrivacyAndAdBlockBootstrapAsync(core, envManager, settings, false, true);
                    await core.AddScriptToExecuteOnDocumentCreatedAsync(
                        WebViewPrivacyPolicyService.BuildSpellCheckScript(settings.SpellCheckingEnabled));

                    var resources = filters.GetCosmeticResources(baseUrl + "page")!;
                    Assert.NotEmpty(resources.ProceduralActions);

                    var navDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    core.NavigationCompleted += (_, args) => navDone.TrySetResult(args.IsSuccess);
                    var policy = ShieldPolicyResolver.ResolveForPage(settings, baseUrl + "page");
                    await core.AddScriptToExecuteOnDocumentCreatedAsync(
                        AdBlockPageScriptService.BuildDocumentStartRulesScript(baseUrl + "page", resources, policy.EnableDestructiveDomRemoval));
                    core.Navigate(baseUrl + "page");
                    Assert.True(await navDone.Task.WaitAsync(TimeSpan.FromSeconds(15)));

                    await core.ExecuteScriptAsync(
                        AdBlockPageScriptService.BuildDocumentStartRulesScript(baseUrl + "page", resources, policy.EnableDestructiveDomRemoval));

                    var checkJson = await core.ExecuteScriptAsync("""
                        (() => {
                            const el = document.getElementById('node-target');
                            const root = document.getElementById('spa-root');
                            return JSON.stringify({
                                isNativeSetAttr: !!window.__setAttrIsNative,
                                stillInDom: !!(el && el.parentElement === root),
                                computedDisplay: el ? getComputedStyle(el).display : 'missing'
                            });
                        })();
                        """);
                    var unescaped = JsonSerializer.Deserialize<string>(checkJson)!;
                    using var doc = JsonDocument.Parse(unescaped);
                    Assert.True(doc.RootElement.GetProperty("isNativeSetAttr").GetBoolean());
                    Assert.True(doc.RootElement.GetProperty("stillInDom").GetBoolean());
                    Assert.Equal("none", doc.RootElement.GetProperty("computedDisplay").GetString());

                    // Verify targeted JS compatibility stubs execute callbacks and queue methods cleanly
                    await core.ExecuteScriptAsync(AdBlockService.GetBlockedScriptBody("https://www.googletagmanager.com/gtag/js?id=G-TEST"));
                    await core.ExecuteScriptAsync(AdBlockService.GetBlockedScriptBody("https://www.google-analytics.com/analytics.js"));
                    await core.ExecuteScriptAsync(AdBlockService.GetBlockedScriptBody("https://connect.facebook.net/en_US/fbevents.js"));
                    await core.ExecuteScriptAsync(AdBlockService.GetBlockedScriptBody("https://pagead2.googlesyndication.com/pagead/js/adsbygoogle.js"));

                    await core.ExecuteScriptAsync("""
                        window.__stubChecks = { gtagCb: false, gaReady: false, gaHit: false, fbqOk: false, adsOk: false };
                        window.gtag('event', 'purchase', { event_callback: () => { window.__stubChecks.gtagCb = true; } });
                        window.ga(() => { window.__stubChecks.gaReady = true; });
                        window.ga('send', 'pageview', { hitCallback: () => { window.__stubChecks.gaHit = true; } });
                        window.fbq('track', 'PageView');
                        window.__stubChecks.fbqOk = window.fbq.loaded === true && Array.isArray(window.fbq.queue) && typeof window.fbq.push === 'function';
                        window.__stubChecks.adsOk = window.adsbygoogle.loaded === true && window.adsbygoogle.push({}) === 0;
                        """);
                    await Task.Delay(50);
                    var stubJson = JsonSerializer.Deserialize<string>(
                        await core.ExecuteScriptAsync("JSON.stringify(window.__stubChecks)"))!;
                    using var stubDoc = JsonDocument.Parse(stubJson);
                    Assert.True(stubDoc.RootElement.GetProperty("gtagCb").GetBoolean());
                    Assert.True(stubDoc.RootElement.GetProperty("gaReady").GetBoolean());
                    Assert.True(stubDoc.RootElement.GetProperty("gaHit").GetBoolean());
                    Assert.True(stubDoc.RootElement.GetProperty("fbqOk").GetBoolean());
                    Assert.True(stubDoc.RootElement.GetProperty("adsOk").GetBoolean());
                }
                finally
                {
                    webView.Dispose();
                    window.Close();
                }
            });
        }
        finally
        {
            listener.Stop();
            listener.Close();
            try { await server.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (OperationCanceledException) { }
            catch (HttpListenerException) { }
            catch (ObjectDisposedException) { }
            try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
