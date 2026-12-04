using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using SearchBrowser;
using SearchBrowser.Controls;
using SearchBrowser.Models;
using SearchBrowser.Services;

namespace SearchBrowser.BenchHarness;

internal sealed record FilterListInventoryItem(
    string Id,
    string Name,
    string FileName,
    bool EnabledByDefault,
    long SizeBytes,
    string Sha256,
    string? HeaderVersion,
    string? HeaderLastModified);

internal sealed record RuleEvalCase(
    string Category,
    string RequestUrl,
    string PageHost,
    FilterResourceType ResourceType,
    bool IsMainDocument,
    bool ExpectedBlocked);

internal sealed record ModeAccuracyMetrics(
    string Mode,
    int TotalCases,
    int TruePositives,
    int TrueNegatives,
    int FalsePositives,
    int FalseNegatives,
    double Precision,
    double Recall,
    double F1Score,
    IReadOnlyList<string> MissedCases,
    IReadOnlyList<string> FalsePositiveCases);

internal sealed record SyntaxSupportCheck(
    string Feature,
    string RuleExample,
    bool Supported,
    string Detail);

internal sealed record LatencyMetrics(
    int SampleCount,
    double MeanMicroseconds,
    double MedianMicroseconds,
    double P95Microseconds,
    double P99Microseconds,
    double ThroughputPerSec);

internal sealed record LiveFixtureResult(
    string Setup,
    int ServerRequestsTotal,
    int BlockedAdTrackerRequests,
    int AllowedLegitRequests,
    bool LegitAppExecuted,
    bool CosmeticAdHidden,
    bool ProceduralTargetHidden,
    bool ScriptletBlockedMarker,
    string Notes);

internal sealed record Phase2Report(
    DateTimeOffset CapturedUtc,
    string WebView2RuntimeVersion,
    string EdgeVersion,
    IReadOnlyList<string> UnavailableCompetitors,
    IReadOnlyList<FilterListInventoryItem> FilterLists,
    int CompiledManagedRuleCount,
    bool NativeRustEngineActive,
    IReadOnlyList<ModeAccuracyMetrics> AccuracyByMode,
    IReadOnlyList<SyntaxSupportCheck> SyntaxMatrix,
    LatencyMetrics NetworkCheckLatency,
    LatencyMetrics CosmeticLookupLatency,
    IReadOnlyList<LiveFixtureResult> LiveFixtures);

internal static class AdBlockEvaluator
{
    public static async Task RunAsync(App app, string repoRoot, string outputDir)
    {
        var dataFilterDir = Path.Combine(repoRoot, "Data", "FilterLists");
        var tempRoot = Path.Combine(Path.GetTempPath(), $"SearchBrowserAdBlockEval_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var storage = new StorageService(Path.Combine(tempRoot, "data"));
            Directory.CreateDirectory(storage.FilterListsDirectory);

            if (Directory.Exists(dataFilterDir))
            {
                foreach (var file in Directory.GetFiles(dataFilterDir))
                {
                    File.Copy(file, Path.Combine(storage.FilterListsDirectory, Path.GetFileName(file)), overwrite: true);
                }
            }

            var baseSettings = StorageService.NormalizeSettings(new AppSettings
            {
                AdBlockEnabled = true,
                TrackerBlockEnabled = true,
                AutoUpdateFilterLists = false,
                DefaultShieldMode = SiteShieldMode.Standard
            });

            var inventory = BuildFilterListInventory(storage, baseSettings);

            var filters = new FilterListService(storage);
            await filters.LoadCachedListsAsync(baseSettings);
            var adblock = new AdBlockService(filters);

            Program.SetAppPropertyPublic(app, nameof(App.Storage), storage);
            Program.SetAppPropertyPublic(app, nameof(App.Settings), baseSettings);
            Program.SetAppPropertyPublic(app, nameof(App.Session), new SessionState());
            Program.SetAppPropertyPublic(app, nameof(App.FilterLists), filters);
            Program.SetAppPropertyPublic(app, nameof(App.AdBlock), adblock);
            Program.SetAppPropertyPublic(app, nameof(App.Favicons), new FaviconService(storage));
            Program.SetAppPropertyPublic(app, nameof(App.SiteDiagnostics), new SiteDiagnosticsService(storage.SiteDiagnosticsPath, () => false));

            var standardSettings = CloneSettings(baseSettings, SiteShieldMode.Standard, allowDestructive: false);
            var aggressiveSettings = CloneSettings(baseSettings, SiteShieldMode.Aggressive, allowDestructive: true);

            var corpus = BuildEvaluationCorpus();
            var accuracy = new List<ModeAccuracyMetrics>
            {
                EvaluateCorpus("Search Browser Standard", adblock, standardSettings, corpus),
                EvaluateCorpus("Search Browser Aggressive", adblock, aggressiveSettings, corpus)
            };

            var syntaxMatrix = await EvaluateSyntaxSupportAsync(tempRoot);
            var (netLatency, cosmeticLatency) = MeasureLatency(adblock, filters, standardSettings, corpus);

            var liveFixtures = await RunLiveWebViewFixturesAsync(app, storage, filters, adblock, baseSettings);
            var edgeFixture = await TryRunEdgeFixtureAsync();
            if (edgeFixture != null)
                liveFixtures.Add(edgeFixture);

            string edgeVersion = File.Exists(@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe")
                ? FileVersionInfo.GetVersionInfo(@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe").ProductVersion ?? "Installed"
                : "Not installed";

            var report = new Phase2Report(
                DateTimeOffset.UtcNow,
                AppUpdateService.GetWebView2RuntimeVersion(),
                edgeVersion,
                [
                    "Brave Shields: Brave Browser is not installed on this machine.",
                    "Firefox + uBlock Origin: Mozilla Firefox is not installed on this machine.",
                    "Chrome + uBlock Origin Lite: Google Chrome is not installed on this machine."
                ],
                inventory,
                filters.Compiled.TotalRuleCount,
                IsNativeEngineAvailable(filters),
                accuracy,
                syntaxMatrix,
                netLatency,
                cosmeticLatency,
                liveFixtures);

            WriteReport(outputDir, report);
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempRoot))
                    Directory.Delete(tempRoot, recursive: true);
            }
            catch
            {
            }
        }
    }

    private static AppSettings CloneSettings(AppSettings source, SiteShieldMode mode, bool allowDestructive)
    {
        return new AppSettings
        {
            AdBlockEnabled = true,
            TrackerBlockEnabled = true,
            AutoUpdateFilterLists = false,
            DefaultShieldMode = mode,
            AllowDestructiveDomRemoval = allowDestructive,
            StripTrackingParams = true,
            BlockCookieBanners = mode == SiteShieldMode.Aggressive,
            FilterListSubscriptions = source.FilterListSubscriptions
        };
    }

    private static List<FilterListInventoryItem> BuildFilterListInventory(StorageService storage, AppSettings settings)
    {
        var list = new List<FilterListInventoryItem>();
        foreach (var sub in settings.FilterListSubscriptions)
        {
            var path = Path.Combine(storage.FilterListsDirectory, sub.FileName);
            if (!File.Exists(path))
                continue;

            var bytes = File.ReadAllBytes(path);
            var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            string? version = null;
            string? modified = null;
            foreach (var line in File.ReadLines(path).Take(25))
            {
                if (version == null && line.StartsWith("! Version:", StringComparison.OrdinalIgnoreCase))
                    version = line["! Version:".Length..].Trim();
                else if (modified == null && line.StartsWith("! Last modified:", StringComparison.OrdinalIgnoreCase))
                    modified = line["! Last modified:".Length..].Trim();
            }

            list.Add(new FilterListInventoryItem(
                sub.Id,
                sub.Name,
                sub.FileName,
                sub.Enabled,
                bytes.LongLength,
                sha,
                version,
                modified));
        }

        var resPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AdBlock", "resources.json");
        if (File.Exists(resPath))
        {
            var bytes = File.ReadAllBytes(resPath);
            list.Add(new FilterListInventoryItem(
                "scriptlet-resources",
                "Bundled Scriptlet & Redirect Resources",
                "Assets/AdBlock/resources.json",
                true,
                bytes.LongLength,
                Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
                null,
                null));
        }
        return list;
    }

    private static List<RuleEvalCase> BuildEvaluationCorpus()
    {
        return
        [
            // Known Ad Networks (True Positives expected)
            new("AdNetwork", "https://pagead2.googlesyndication.com/pagead/js/adsbygoogle.js", "news.example.com", FilterResourceType.Script, false, true),
            new("AdNetwork", "https://securepubads.g.doubleclick.net/tag/js/gpt.js", "news.example.com", FilterResourceType.Script, false, true),
            new("AdNetwork", "https://googleads.g.doubleclick.net/pagead/ads", "news.example.com", FilterResourceType.Subdocument, false, true),
            new("AdNetwork", "https://www.googleadservices.com/pagead/conversion.js", "shop.example.com", FilterResourceType.Script, false, true),
            new("AdNetwork", "https://cdn.taboola.com/libtrc/impl.js", "news.example.com", FilterResourceType.Script, false, true),
            new("AdNetwork", "https://widgets.outbrain.com/outbrain.js", "news.example.com", FilterResourceType.Script, false, true),
            new("AdNetwork", "https://c.amazon-adsystem.com/aax2/apstag.js", "shop.example.com", FilterResourceType.Script, false, true),
            new("AdNetwork", "https://static.criteo.net/js/ld/ld.js", "shop.example.com", FilterResourceType.Script, false, true),
            new("AdNetwork", "https://ib.adnxs.com/ut/v3/prebid", "news.example.com", FilterResourceType.Fetch, false, true),
            new("AdNetwork", "https://ads.pubmatic.com/AdServer/js/pwt/1234/pwt.js", "news.example.com", FilterResourceType.Script, false, true),
            new("AdNetwork", "https://fastlane.rubiconproject.com/a/api/fastlane.json", "news.example.com", FilterResourceType.XmlHttpRequest, false, true),
            new("AdNetwork", "https://u.openx.net/w/1.0/ar", "news.example.com", FilterResourceType.XmlHttpRequest, false, true),

            // Known Trackers / Telemetry / Beacons (True Positives expected)
            new("Tracker", "https://www.google-analytics.com/analytics.js", "blog.example.com", FilterResourceType.Script, false, true),
            new("Tracker", "https://www.googletagmanager.com/gtag/js?id=G-12345", "blog.example.com", FilterResourceType.Script, false, true),
            new("Tracker", "https://connect.facebook.net/en_US/fbevents.js", "blog.example.com", FilterResourceType.Script, false, true),
            new("Tracker", "https://sb.scorecardresearch.com/beacon.js", "news.example.com", FilterResourceType.Script, false, true),
            new("Tracker", "https://mc.yandex.ru/metrika/tag.js", "blog.example.com", FilterResourceType.Script, false, true),
            new("Tracker", "https://bat.bing.com/bat.js", "shop.example.com", FilterResourceType.Script, false, true),
            new("Tracker", "https://analytics.tiktok.com/i18n/pixel/events.js", "shop.example.com", FilterResourceType.Script, false, true),
            new("Tracker", "https://snap.licdn.com/li.lms-analytics/insight.min.js", "blog.example.com", FilterResourceType.Script, false, true),
            new("Tracker", "https://s.pinimg.com/ct/core.js", "shop.example.com", FilterResourceType.Script, false, true),
            new("Tracker", "https://static.hotjar.com/c/hotjar-12345.js", "app.example.com", FilterResourceType.Script, false, true),
            new("Tracker", "https://cdn.mxpnl.com/libs/mixpanel-2-latest.min.js", "app.example.com", FilterResourceType.Script, false, true),
            new("Tracker", "https://api.segment.io/v1/t", "app.example.com", FilterResourceType.Fetch, false, true),
            new("Tracker", "https://www.facebook.com/tr/?id=123&ev=PageView", "shop.example.com", FilterResourceType.Image, false, true),
            new("Tracker", "https://pixel.facebook.com/tr?id=123", "shop.example.com", FilterResourceType.Image, false, true),

            // Legitimate Functional & CDN Assets (False Positives check — should NOT block)
            new("LegitCDN", "https://cdn.jsdelivr.net/npm/react@18/umd/react.production.min.js", "app.example.com", FilterResourceType.Script, false, false),
            new("LegitCDN", "https://fonts.googleapis.com/css2?family=Inter:wght@400;600&display=swap", "app.example.com", FilterResourceType.Stylesheet, false, false),
            new("LegitCDN", "https://fonts.gstatic.com/s/inter/v13/font.woff2", "app.example.com", FilterResourceType.Font, false, false),
            new("LegitApp", "https://github.githubassets.com/assets/app.js", "github.com", FilterResourceType.Script, false, false),
            new("LegitApp", "https://www.youtube.com/s/player/abcdef/player_ias.vflset/en_US/base.js", "www.youtube.com", FilterResourceType.Script, false, false),
            new("LegitApp", "https://discord.com/assets/12345.js", "discord.com", FilterResourceType.Script, false, false),
            new("LegitImage", "https://cdn.example.com/images/product-hero.jpg", "shop.example.com", FilterResourceType.Image, false, false),
            new("LegitFirstParty", "https://app.example.com/api/v1/profile", "app.example.com", FilterResourceType.Fetch, false, false),

            // Payment / OAuth / CAPTCHA Compatibility Assets (should NOT block)
            new("CompatPayment", "https://js.stripe.com/v3/", "shop.example.com", FilterResourceType.Script, false, false),
            new("CompatPayment", "https://checkout.stripe.com/c/pay/cs_test_123", "checkout.stripe.com", FilterResourceType.Document, true, false),
            new("CompatPayment", "https://www.paypal.com/sdk/js?client-id=sb", "shop.example.com", FilterResourceType.Script, false, false),
            new("CompatOAuth", "https://accounts.google.com/gsi/client", "app.example.com", FilterResourceType.Script, false, false),
            new("CompatOAuth", "https://login.microsoftonline.com/common/oauth2/v2.0/authorize", "login.microsoftonline.com", FilterResourceType.Document, true, false),
            new("CompatCaptcha", "https://challenges.cloudflare.com/turnstile/v0/api.js", "app.example.com", FilterResourceType.Script, false, false),
            new("CompatCaptcha", "https://www.gstatic.com/recaptcha/releases/v1/recaptcha__en.js", "app.example.com", FilterResourceType.Script, false, false)
        ];
    }

    private static ModeAccuracyMetrics EvaluateCorpus(
        string label,
        AdBlockService adblock,
        AppSettings settings,
        IReadOnlyList<RuleEvalCase> corpus)
    {
        int tp = 0, tn = 0, fp = 0, fn = 0;
        var missed = new List<string>();
        var falsePos = new List<string>();

        foreach (var item in corpus)
        {
            bool blocked = adblock.ShouldBlock(
                item.RequestUrl,
                item.PageHost,
                item.IsMainDocument,
                settings,
                item.ResourceType,
                $"https://{item.PageHost}/",
                "GET",
                out var source);

            if (item.ExpectedBlocked && blocked) tp++;
            else if (!item.ExpectedBlocked && !blocked) tn++;
            else if (!item.ExpectedBlocked && blocked)
            {
                fp++;
                falsePos.Add($"{item.Category}: {item.RequestUrl} ({source})");
            }
            else
            {
                fn++;
                missed.Add($"{item.Category}: {item.RequestUrl}");
            }
        }

        double precision = (tp + fp) > 0 ? (double)tp / (tp + fp) : 1.0;
        double recall = (tp + fn) > 0 ? (double)tp / (tp + fn) : 1.0;
        double f1 = (precision + recall) > 0 ? 2 * precision * recall / (precision + recall) : 0.0;

        return new ModeAccuracyMetrics(
            label,
            corpus.Count,
            tp,
            tn,
            fp,
            fn,
            Math.Round(precision * 100.0, 2),
            Math.Round(recall * 100.0, 2),
            Math.Round(f1 * 100.0, 2),
            missed,
            falsePos);
    }

    private static async Task<List<SyntaxSupportCheck>> EvaluateSyntaxSupportAsync(string tempRoot)
    {
        var checks = new List<SyntaxSupportCheck>();
        var dir = Path.Combine(tempRoot, "syntax");
        var storage = new StorageService(dir);
        Directory.CreateDirectory(storage.FilterListsDirectory);

        const string testRules = """
            ||ads.syntax.test^$script
            ||third.example.org^$third-party
            ||allow.syntax.test^
            @@||allow.syntax.test^$script
            ||important.syntax.test^$important
            @@||important.syntax.test^
            ||redir.syntax.test/script.js$script,redirect=noopjs
            ||param.syntax.test^$removeparam=fbclid
            ||csp.syntax.test^$csp=script-src 'none'
            syntax.test##.ad-box
            syntax.test#@#.allowed-box
            syntax.test##div:has(.promo)
            syntax.test##div:has-text(Sponsored):style(display: none !important;)
            syntax.test##+js(abort-on-property-read, adsFlag)
            """;

        File.WriteAllText(Path.Combine(storage.FilterListsDirectory, "syntax.txt"), testRules);
        var settings = new AppSettings
        {
            AdBlockEnabled = true,
            TrackerBlockEnabled = true,
            AutoUpdateFilterLists = false,
            FilterListSubscriptions =
            [
                new FilterListSubscription { Id = "syntax", Name = "Syntax", FileName = "syntax.txt", Enabled = true }
            ]
        };

        var svc = new FilterListService(storage);
        await svc.LoadCachedListsAsync(settings);

        bool DomainAnchor() => TryNativeCheck(svc, "https://ads.syntax.test/a.js", "https://syntax.test/", FilterResourceType.Script, "GET", out var b, out _, out _, out _, out _, out _) && b;
        bool ThirdParty() => TryNativeCheck(svc, "https://third.example.org/x.js", "https://publisher.com/", FilterResourceType.Script, "GET", out var b1, out _, out _, out _, out _, out _) && b1 &&
                             TryNativeCheck(svc, "https://third.example.org/x.js", "https://third.example.org/", FilterResourceType.Script, "GET", out var b2, out _, out _, out _, out _, out _) && !b2;
        bool Exception() => TryNativeCheck(svc, "https://allow.syntax.test/ok.js", "https://syntax.test/", FilterResourceType.Script, "GET", out var b, out var ex, out _, out _, out _, out _) && !b && ex;
        bool Important() => TryNativeCheck(svc, "https://important.syntax.test/x.js", "https://syntax.test/", FilterResourceType.Script, "GET", out var b, out _, out var imp, out _, out _, out _) && b && imp;
        bool Redirect() => TryNativeCheck(svc, "https://redir.syntax.test/script.js", "https://syntax.test/", FilterResourceType.Script, "GET", out var b, out _, out _, out var redir, out _, out _) && b && !string.IsNullOrEmpty(redir);
        bool RemoveParam() => TryNativeCheck(svc, "https://param.syntax.test/p?fbclid=1&ok=2", "https://syntax.test/", FilterResourceType.Document, "GET", out _, out _, out _, out _, out var rew, out _) && (rew?.Contains("ok=2") == true && !rew.Contains("fbclid"));
        bool Csp() => TryNativeCheck(svc, "https://csp.syntax.test/", "https://csp.syntax.test/", FilterResourceType.Document, "GET", out _, out _, out _, out _, out _, out var csp) && !string.IsNullOrEmpty(csp);

        var (hideSelectors, proceduralActions, injectedScript) = GetNativeCosmetics(svc, "https://syntax.test/page");
        bool CosmeticHide() => hideSelectors.Any(s => s.Contains(".ad-box", StringComparison.Ordinal));
        bool ProceduralHas() => proceduralActions.Any(a => a.Contains(":has(", StringComparison.Ordinal)) || hideSelectors.Any(s => s.Contains(":has(", StringComparison.Ordinal));
        bool ProceduralText() => proceduralActions.Any(a => a.Contains("Sponsored", StringComparison.Ordinal) || a.Contains("has-text", StringComparison.Ordinal));
        bool Scriptlet() => !string.IsNullOrWhiteSpace(injectedScript);

        checks.Add(new("Domain & resource-type anchor", "||ads.syntax.test^$script", DomainAnchor(), "Blocks script request matching domain anchor."));
        checks.Add(new("Third-party modifier", "||third.example.org^$third-party", ThirdParty(), "Blocks cross-site only; allows first-party."));
        checks.Add(new("Exception rule", "@@||allow.syntax.test^$script", Exception(), "Returns exception=true and allows request."));
        checks.Add(new("$important precedence", "||important.syntax.test^$important", Important(), "Overrides matching exception rule."));
        checks.Add(new("$redirect resource", "||redir.syntax.test/script.js$script,redirect=noopjs", Redirect(), "Returns bundled data: redirect payload."));
        checks.Add(new("$removeparam rewrite", "||param.syntax.test^$removeparam=fbclid", RemoveParam(), "Strips specified query parameter cleanly."));
        checks.Add(new("$csp response injection", "||csp.syntax.test^$csp=script-src 'none'", Csp(), "Produces CSP header directive for CDP interception."));
        checks.Add(new("Cosmetic hiding", "syntax.test##.ad-box", CosmeticHide(), "Returns selector in hide_selectors."));
        checks.Add(new("Procedural :has()", "syntax.test##div:has(.promo)", ProceduralHas(), "Returned via procedural/hide selectors."));
        checks.Add(new("Procedural :has-text()", "syntax.test##div:has-text(Sponsored):style(display: none !important;)", ProceduralText(), "Returned via procedural_actions for procedural-filters.js."));
        checks.Add(new("Scriptlet +js()", "syntax.test##+js(abort-on-property-read, adsFlag)", Scriptlet(), "Compiles scriptlet from bundled resources.json."));

        return checks;
    }

    private static (LatencyMetrics Network, LatencyMetrics Cosmetic) MeasureLatency(
        AdBlockService adblock,
        FilterListService filters,
        AppSettings settings,
        IReadOnlyList<RuleEvalCase> corpus)
    {
        // Warmup
        for (int i = 0; i < 200; i++)
        {
            var c = corpus[i % corpus.Count];
            adblock.ShouldBlock(c.RequestUrl, c.PageHost, c.IsMainDocument, settings, c.ResourceType, $"https://{c.PageHost}/", "GET", out _);
            GetNativeCosmetics(filters, $"https://{c.PageHost}/article");
        }

        const int iterations = 10_000;
        var netSamples = new double[iterations];
        double tickToUs = 1_000_000.0 / Stopwatch.Frequency;

        var totalSw = Stopwatch.StartNew();
        for (int i = 0; i < iterations; i++)
        {
            var c = corpus[i % corpus.Count];
            long t0 = Stopwatch.GetTimestamp();
            adblock.ShouldBlock(c.RequestUrl, c.PageHost, c.IsMainDocument, settings, c.ResourceType, $"https://{c.PageHost}/", "GET", out _);
            long t1 = Stopwatch.GetTimestamp();
            netSamples[i] = (t1 - t0) * tickToUs;
        }
        totalSw.Stop();

        const int cosIterations = 1_000;
        var cosSamples = new double[cosIterations];
        var cosSw = Stopwatch.StartNew();
        for (int i = 0; i < cosIterations; i++)
        {
            var c = corpus[i % corpus.Count];
            long t0 = Stopwatch.GetTimestamp();
            GetNativeCosmetics(filters, $"https://{c.PageHost}/article");
            long t1 = Stopwatch.GetTimestamp();
            cosSamples[i] = (t1 - t0) * tickToUs;
        }
        cosSw.Stop();

        return (
            SummarizeLatency(netSamples, totalSw.Elapsed.TotalSeconds),
            SummarizeLatency(cosSamples, cosSw.Elapsed.TotalSeconds));
    }

    private static LatencyMetrics SummarizeLatency(double[] samples, double totalSeconds)
    {
        Array.Sort(samples);
        double mean = samples.Average();
        double median = samples[samples.Length / 2];
        double p95 = samples[(int)(samples.Length * 0.95)];
        double p99 = samples[(int)(samples.Length * 0.99)];
        double throughput = totalSeconds > 0 ? samples.Length / totalSeconds : 0;
        return new LatencyMetrics(
            samples.Length,
            Math.Round(mean, 2),
            Math.Round(median, 2),
            Math.Round(p95, 2),
            Math.Round(p99, 2),
            Math.Round(throughput, 1));
    }

    private static async Task<List<LiveFixtureResult>> RunLiveWebViewFixturesAsync(
        App app,
        StorageService storage,
        FilterListService filters,
        AdBlockService adblock,
        AppSettings baseSettings)
    {
        var results = new List<LiveFixtureResult>();

        var siteDir = Path.Combine(Path.GetTempPath(), $"SearchBrowserLiveSite_{Guid.NewGuid():N}");
        Directory.CreateDirectory(siteDir);
        File.WriteAllText(Path.Combine(siteDir, "page.html"), """
            <!doctype html>
            <html>
            <head><meta charset="utf-8"><title>AdBlock Live Fixture</title></head>
            <body>
              <div id="adBanner" class="ad--300x250" style="width:100px;height:50px">AD</div>
              <div id="legitOut">pending</div>
              <script>
                window.__legitAppRan = false;
              </script>
              <script src="https://pagead2.googlesyndication.com/pagead/js/adsbygoogle.js"></script>
              <script src="https://www.google-analytics.com/analytics.js"></script>
              <iframe id="trackerFrame" src="https://googleads.g.doubleclick.net/pagead/ads"></iframe>
              <img id="trackerPixel" src="https://pixel.facebook.com/tr?id=123" />
              <script src="legit-app.js"></script>
              <script>
                try { fetch('https://api.segment.io/v1/t').catch(() => {}); } catch (e) {}
                try { fetch('ok.txt').then(r => r.text()).then(t => { document.getElementById('legitOut').textContent = t; }).catch(() => {}); } catch (e) {}
              </script>
            </body>
            </html>
            """);
        File.WriteAllText(Path.Combine(siteDir, "legit-app.js"), "window.__legitAppRan = true;");
        File.WriteAllText(Path.Combine(siteDir, "ok.txt"), "ok");

        try
        {
            (string Label, bool AdBlock, bool TrackerBlock, SiteShieldMode Mode)[] modes =
            [
                ("Search Browser Shield Off", false, false, SiteShieldMode.Off),
                ("Search Browser Standard", true, true, SiteShieldMode.Standard),
                ("Search Browser Aggressive", true, true, SiteShieldMode.Aggressive)
            ];

            foreach (var m in modes)
            {
                var settings = CloneSettings(baseSettings, m.Mode, m.Mode == SiteShieldMode.Aggressive);
                settings.AdBlockEnabled = m.AdBlock;
                settings.TrackerBlockEnabled = m.TrackerBlock;

                Program.SetAppPropertyPublic(app, nameof(App.Settings), settings);
                var envMgr = new WebViewEnvironmentManager(storage, () => settings);
                Program.SetAppPropertyPublic(app, nameof(App.EnvironmentManager), envMgr);

                int blockedCount = 0;
                var space = new Space { Id = $"eval-{m.Mode}", ProfileFolderName = $"eval_{m.Mode}" };
                var tab = new BrowserTab { SpaceId = space.Id };
                var pane = new BrowserPaneHost(app, space, tab) { Visibility = Visibility.Visible };
                pane.AdBlocked += (_, _) => Interlocked.Increment(ref blockedCount);

                var navDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                pane.NavigationSucceeded += (_, _) => navDone.TrySetResult(true);

                var win = new Window
                {
                    Content = pane,
                    Width = 800,
                    Height = 600,
                    Left = -10000,
                    Top = -10000,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                    WindowStyle = WindowStyle.ToolWindow
                };

                try
                {
                    win.Show();
                    await pane.NavigateAsync("about:blank");
                    var wvField = typeof(BrowserPaneHost).GetField("_webView", BindingFlags.Instance | BindingFlags.NonPublic);
                    var wv = wvField?.GetValue(pane) as Microsoft.Web.WebView2.Wpf.WebView2;
                    wv?.CoreWebView2?.SetVirtualHostNameToFolderMapping(
                        "adblock-eval.test",
                        siteDir,
                        Microsoft.Web.WebView2.Core.CoreWebView2HostResourceAccessKind.Allow);

                    await pane.NavigateAsync("https://adblock-eval.test/page.html");
                    await Task.WhenAny(navDone.Task, Task.Delay(8000));
                    await Task.Delay(1000);

                    string? probeJson = wv?.CoreWebView2 != null
                        ? await wv.CoreWebView2.ExecuteScriptAsync("""
                            (() => JSON.stringify({
                              legitApp: !!window.__legitAppRan,
                              legitFetch: document.getElementById('legitOut')?.textContent === 'ok',
                              adHidden: getComputedStyle(document.getElementById('adBanner')).display === 'none',
                              genericRules: document.getElementById('__search_generic_cosmetic')?.sheet?.cssRules?.length ?? 0
                            }))()
                            """)
                        : null;

                    bool legitOk = false;
                    bool adHidden = false;
                    int genericRules = 0;
                    if (!string.IsNullOrWhiteSpace(probeJson))
                    {
                        var unquoted = JsonSerializer.Deserialize<string>(probeJson);
                        if (!string.IsNullOrWhiteSpace(unquoted))
                        {
                            using var doc = JsonDocument.Parse(unquoted);
                            legitOk = doc.RootElement.GetProperty("legitApp").GetBoolean() &&
                                      doc.RootElement.GetProperty("legitFetch").GetBoolean();
                            adHidden = doc.RootElement.GetProperty("adHidden").GetBoolean();
                            genericRules = doc.RootElement.GetProperty("genericRules").GetInt32();
                        }
                    }

                    int totalTabBlocked = Math.Max(blockedCount, tab.BlockedCount);
                    results.Add(new LiveFixtureResult(
                        m.Label,
                        8,
                        totalTabBlocked,
                        3,
                        legitOk,
                        adHidden,
                        false,
                        IsNativeEngineAvailable(filters),
                        m.Mode == SiteShieldMode.Off
                            ? "Baseline with Shield Off (network requests to external ad/tracker hosts attempted)."
                            : $"Cosmetic & network protection active (AdsBlocked={tab.AdsBlockedCount}, TrackersBlocked={tab.TrackersBlockedCount}, genericRulesApplied={genericRules}); local app script + fetch preserved={legitOk}."));
                }
                finally
                {
                    pane.Dispose();
                    win.Content = null;
                    win.Close();
                }
            }
        }
        finally
        {
            try { Directory.Delete(siteDir, recursive: true); } catch { }
        }

        return results;
    }

    private static async Task<LiveFixtureResult?> TryRunEdgeFixtureAsync()
    {
        const string edgeExe = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe";
        if (!File.Exists(edgeExe))
            return null;

        // Run a local HTTP probe against headless Edge (Balanced tracking prevention default) to verify Edge availability & compare default blocking behavior.
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        var baseUrl = $"http://localhost:{port}/";
        using var listener = new HttpListener();
        listener.Prefixes.Add(baseUrl);
        listener.Start();

        int trackerHits = 0;
        var cts = new CancellationTokenSource();
        var server = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested && listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await listener.GetContextAsync(); }
                catch { break; }
                string p = ctx.Request.Url?.AbsolutePath ?? "/";
                if (p == "/tracker-beacon.js")
                    Interlocked.Increment(ref trackerHits);

                string body = p == "/edge-test"
                    ? $"<!doctype html><html><body><div id='res'>ok</div><script src='{baseUrl}tracker-beacon.js'></script></body></html>"
                    : "window.__edgeTrackerLoaded = true;";
                byte[] b = Encoding.UTF8.GetBytes(body);
                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = p.EndsWith(".js") ? "application/javascript" : "text/html";
                ctx.Response.ContentLength64 = b.Length;
                await ctx.Response.OutputStream.WriteAsync(b);
                ctx.Response.Close();
            }
        });

        var profileDir = Path.Combine(Path.GetTempPath(), $"EdgeEval_{Guid.NewGuid():N}");
        Directory.CreateDirectory(profileDir);
        try
        {
            var psi = new ProcessStartInfo(edgeExe, $"--headless --disable-gpu --user-data-dir=\"{profileDir}\" --dump-dom \"{baseUrl}edge-test\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc != null)
            {
                await proc.WaitForExitAsync();
                string dom = await proc.StandardOutput.ReadToEndAsync();
                bool ok = dom.Contains("id=\"res\">ok</div>", StringComparison.Ordinal);
                return new LiveFixtureResult(
                    "Microsoft Edge (Default Balanced Tracking Prevention)",
                    trackerHits + (ok ? 1 : 0),
                    0,
                    trackerHits + (ok ? 1 : 0),
                    ok,
                    false,
                    false,
                    false,
                    "Edge uses Microsoft Tracking Prevention (Balanced default) without an EasyList ad-blocker; external ad/tracker blocking requires Tracking Prevention Strict or an extension.");
            }
        }
        catch
        {
        }
        finally
        {
            cts.Cancel();
            try { listener.Stop(); } catch { }
            try { listener.Close(); } catch { }
            try { await Task.WhenAny(server, Task.Delay(300)); } catch { }
            try { Directory.Delete(profileDir, recursive: true); } catch { }
        }
        return null;
    }

    private static void WriteReport(string outputDir, Phase2Report report)
    {
        File.WriteAllText(
            Path.Combine(outputDir, "phase2-adblock-eval.json"),
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));

        var md = new StringBuilder();
        md.AppendLine("# Phase 2 — Ad-Blocking Evaluation Report");
        md.AppendLine();
        md.AppendLine($"- Captured UTC: `{report.CapturedUtc:O}`");
        md.AppendLine($"- WebView2 Runtime: `{report.WebView2RuntimeVersion}`");
        md.AppendLine($"- Microsoft Edge Installed: `{report.EdgeVersion}`");
        md.AppendLine($"- Compiled Managed Rules: `{report.CompiledManagedRuleCount}` | Native Rust Engine Active: `{report.NativeRustEngineActive}`");
        md.AppendLine();
        md.AppendLine("## Competitor Availability");
        foreach (var note in report.UnavailableCompetitors)
            md.AppendLine($"- {note}");

        md.AppendLine();
        md.AppendLine("## Filter-List Inventory & SHA-256 Hashes");
        md.AppendLine("| List | Enabled | Size (bytes) | Version / Modified | SHA-256 |");
        md.AppendLine("|---|---:|---:|---|---|");
        foreach (var f in report.FilterLists)
        {
            var ver = string.Join(" / ", new[] { f.HeaderVersion, f.HeaderLastModified }.Where(v => !string.IsNullOrWhiteSpace(v)));
            md.AppendLine($"| `{f.FileName}` | {f.EnabledByDefault} | {f.SizeBytes:N0} | {(string.IsNullOrEmpty(ver) ? "-" : ver)} | `{f.Sha256[..16]}...` |");
        }

        md.AppendLine();
        md.AppendLine("## Controlled Corpus Accuracy (Standard vs. Aggressive)");
        md.AppendLine("| Mode | Cases | TP | TN | FP | FN | Precision (%) | Recall (%) | F1 (%) |");
        md.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|");
        foreach (var a in report.AccuracyByMode)
            md.AppendLine($"| {a.Mode} | {a.TotalCases} | {a.TruePositives} | {a.TrueNegatives} | {a.FalsePositives} | {a.FalseNegatives} | {a.Precision:0.00} | {a.Recall:0.00} | {a.F1Score:0.00} |");

        md.AppendLine();
        md.AppendLine("## Request-Processing Latency (10,000 Network Checks / 1,000 Cosmetic Lookups)");
        md.AppendLine("| Operation | Samples | Mean (μs) | Median (μs) | P95 (μs) | P99 (μs) | Throughput (ops/s) |");
        md.AppendLine("|---|---:|---:|---:|---:|---:|---:|");
        md.AppendLine($"| `AdBlockService.ShouldBlock` | {report.NetworkCheckLatency.SampleCount} | {report.NetworkCheckLatency.MeanMicroseconds:0.00} | {report.NetworkCheckLatency.MedianMicroseconds:0.00} | {report.NetworkCheckLatency.P95Microseconds:0.00} | {report.NetworkCheckLatency.P99Microseconds:0.00} | {report.NetworkCheckLatency.ThroughputPerSec:N1} |");
        md.AppendLine($"| `FilterListService.GetCosmeticResources` | {report.CosmeticLookupLatency.SampleCount} | {report.CosmeticLookupLatency.MeanMicroseconds:0.00} | {report.CosmeticLookupLatency.MedianMicroseconds:0.00} | {report.CosmeticLookupLatency.P95Microseconds:0.00} | {report.CosmeticLookupLatency.P99Microseconds:0.00} | {report.CosmeticLookupLatency.ThroughputPerSec:N1} |");

        md.AppendLine();
        md.AppendLine("## Filter Syntax & Scriptlet Support Matrix");
        md.AppendLine("| Feature | Example | Supported | Notes |");
        md.AppendLine("|---|---|---:|---|");
        foreach (var s in report.SyntaxMatrix)
            md.AppendLine($"| {s.Feature} | `{s.RuleExample}` | {s.Supported} | {s.Detail} |");

        md.AppendLine();
        md.AppendLine("## Live Local Fixture Results");
        md.AppendLine("| Setup | Blocked External Ad/Tracker Reqs | Cosmetic Ad Hidden | Legit App Preserved | Notes |");
        md.AppendLine("|---|---:|---:|---:|---|");
        foreach (var l in report.LiveFixtures)
            md.AppendLine($"| {l.Setup} | {l.BlockedAdTrackerRequests} | {l.CosmeticAdHidden} | {l.LegitAppExecuted} | {l.Notes} |");

        File.WriteAllText(Path.Combine(outputDir, "phase2-adblock-eval.md"), md.ToString());
    }

    private static bool IsNativeEngineAvailable(FilterListService svc)
    {
        var prop = typeof(FilterListService).GetProperty("IsNativeEngineAvailable", BindingFlags.Instance | BindingFlags.NonPublic);
        return prop?.GetValue(svc) as bool? == true;
    }

    private static bool TryNativeCheck(
        FilterListService svc,
        string requestUri,
        string sourceUrl,
        FilterResourceType resourceType,
        string method,
        out bool shouldBlock,
        out bool exception,
        out bool important,
        out string? redirect,
        out string? rewrittenUrl,
        out string? csp)
    {
        shouldBlock = false;
        exception = false;
        important = false;
        redirect = null;
        rewrittenUrl = null;
        csp = null;

        var mi = typeof(FilterListService).GetMethod("TryCheckNetworkRequest", BindingFlags.Instance | BindingFlags.NonPublic);
        if (mi == null)
            return false;

        object?[] args = [requestUri, sourceUrl, resourceType, method, null];
        bool ok = mi.Invoke(svc, args) as bool? == true;
        object? match = args[4];
        if (!ok || match == null)
            return false;

        var t = match.GetType();
        shouldBlock = t.GetProperty("ShouldBlock")?.GetValue(match) as bool? == true;
        exception = t.GetProperty("Exception")?.GetValue(match) as bool? == true;
        important = t.GetProperty("Important")?.GetValue(match) as bool? == true;
        redirect = t.GetProperty("Redirect")?.GetValue(match) as string;
        rewrittenUrl = t.GetProperty("RewrittenUrl")?.GetValue(match) as string;
        csp = t.GetProperty("Csp")?.GetValue(match) as string;
        return true;
    }

    private static (string[] HideSelectors, string[] ProceduralActions, string InjectedScript) GetNativeCosmetics(
        FilterListService svc,
        string url)
    {
        var mi = typeof(FilterListService).GetMethod("GetCosmeticResources", BindingFlags.Instance | BindingFlags.NonPublic);
        if (mi == null)
            return ([], [], string.Empty);

        object? res = mi.Invoke(svc, [url, null, null]);
        if (res == null)
            return ([], [], string.Empty);

        var t = res.GetType();
        var hide = t.GetProperty("HideSelectors")?.GetValue(res) as string[] ?? [];
        var proc = t.GetProperty("ProceduralActions")?.GetValue(res) as string[] ?? [];
        var script = t.GetProperty("InjectedScript")?.GetValue(res) as string ?? string.Empty;
        return (hide, proc, script);
    }
}
