using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using SearchBrowser;
using SearchBrowser.Controls;
using SearchBrowser.Models;
using SearchBrowser.Services;

namespace SearchBrowser.BenchHarness;

internal sealed record CompatCheckResult(
    string Scenario,
    string Scope,
    bool Passed,
    double DurationMs,
    string Evidence,
    string LimitationOrManualScope);

internal sealed record Phase3CompatReport(
    DateTimeOffset CapturedUtc,
    string WebView2RuntimeVersion,
    int TotalAutomatedChecks,
    int PassedChecks,
    IReadOnlyList<CompatCheckResult> AutomatedChecks,
    IReadOnlyList<string> ManualInteractiveChecklist);

internal static class CompatEvaluator
{
    public static async Task RunAsync(App app, string repoRoot, string outputDir)
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"SearchBrowserCompat_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        string downloadDir = Path.Combine(tempRoot, "downloads");
        Directory.CreateDirectory(downloadDir);

        try
        {
            var storage = new StorageService(Path.Combine(tempRoot, "data"));
            Directory.CreateDirectory(storage.FilterListsDirectory);
            var dataFilterDir = Path.Combine(repoRoot, "Data", "FilterLists");
            if (Directory.Exists(dataFilterDir))
            {
                foreach (var file in Directory.GetFiles(dataFilterDir))
                    File.Copy(file, Path.Combine(storage.FilterListsDirectory, Path.GetFileName(file)), overwrite: true);
            }

            var settings = StorageService.NormalizeSettings(new AppSettings
            {
                AdBlockEnabled = true,
                TrackerBlockEnabled = true,
                AutoUpdateFilterLists = false,
                DefaultShieldMode = SiteShieldMode.Standard,
                AllowDestructiveDomRemoval = false,
                WebRtcIpLeakProtection = true,
                BlockCookieBanners = false
            });

            var filters = new FilterListService(storage);
            await filters.LoadCachedListsAsync(settings);
            var adblock = new AdBlockService(filters);

            Program.SetAppPropertyPublic(app, nameof(App.Storage), storage);
            Program.SetAppPropertyPublic(app, nameof(App.Settings), settings);
            Program.SetAppPropertyPublic(app, nameof(App.Session), new SessionState());
            Program.SetAppPropertyPublic(app, nameof(App.FilterLists), filters);
            Program.SetAppPropertyPublic(app, nameof(App.AdBlock), adblock);
            Program.SetAppPropertyPublic(app, nameof(App.EnvironmentManager), new WebViewEnvironmentManager(storage, () => settings));
            Program.SetAppPropertyPublic(app, nameof(App.Favicons), new FaviconService(storage));
            Program.SetAppPropertyPublic(app, nameof(App.Vault), new PasswordVaultService(storage));
            Program.SetAppPropertyPublic(app, nameof(App.SiteDiagnostics), new SiteDiagnosticsService(storage.SiteDiagnosticsPath, () => false));

            byte[]? lastUploadedBytes = null;
            string? lastUploadFileName = null;
            byte[] downloadPayload = Encoding.UTF8.GetBytes("SearchBrowser-Phase3-Download-Integrity-Payload-2026\n");
            string expectedDownloadSha = Convert.ToHexString(SHA256.HashData(downloadPayload)).ToLowerInvariant();
            byte[] sampleWav = BuildSilentWavBytes(durationMs: 1200, sampleRate: 8000);

            using var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            var baseUrl = $"http://localhost:{port}/";

            using var listener = new HttpListener();
            listener.Prefixes.Add(baseUrl);
            listener.Start();

            var cts = new CancellationTokenSource();
            var serverTask = Task.Run(async () =>
            {
                while (!cts.IsCancellationRequested && listener.IsListening)
                {
                    HttpListenerContext ctx;
                    try { ctx = await listener.GetContextAsync(); }
                    catch { break; }

                    string path = ctx.Request.Url?.AbsolutePath ?? "/";
                    if (path == "/upload" && ctx.Request.HttpMethod == "POST")
                    {
                        using var ms = new MemoryStream();
                        await ctx.Request.InputStream.CopyToAsync(ms);
                        lastUploadedBytes = ms.ToArray();
                        lastUploadFileName = ctx.Request.Headers["X-File-Name"] ?? "unknown";
                        byte[] okBytes = Encoding.UTF8.GetBytes($"{{\"bytes\":{lastUploadedBytes.Length},\"name\":\"{lastUploadFileName}\"}}");
                        ctx.Response.ContentType = "application/json";
                        ctx.Response.StatusCode = 200;
                        ctx.Response.ContentLength64 = okBytes.Length;
                        await ctx.Response.OutputStream.WriteAsync(okBytes);
                        ctx.Response.Close();
                        continue;
                    }

                    if (path == "/sample.wav")
                    {
                        ctx.Response.StatusCode = 200;
                        ctx.Response.ContentType = "audio/wav";
                        ctx.Response.AddHeader("Accept-Ranges", "bytes");
                        ctx.Response.ContentLength64 = sampleWav.Length;
                        await ctx.Response.OutputStream.WriteAsync(sampleWav);
                        ctx.Response.Close();
                        continue;
                    }

                    if (path == "/artifact.bin")
                    {
                        ctx.Response.StatusCode = 200;
                        ctx.Response.ContentType = "application/octet-stream";
                        ctx.Response.AddHeader("Content-Disposition", "attachment; filename=\"compat-artifact.txt\"");
                        ctx.Response.ContentLength64 = downloadPayload.Length;
                        await ctx.Response.OutputStream.WriteAsync(downloadPayload);
                        ctx.Response.Close();
                        continue;
                    }

                    string html = path switch
                    {
                        "/media" => """
                            <!doctype html><html><body>
                            <div id="player" style="width:320px;height:180px;background:#111">
                              <video id="vid" src="/sample.wav" controls muted playsinline preload="auto" style="width:100%;height:100%"></video>
                            </div>
                            <button id="fsBtn" style="padding:12px 20px;font-size:14px;" onclick="window.__enterFullscreen()">Go Fullscreen</button>
                            <script>
                              window.__mediaState = { loaded: false, duration: 0, seeked: false, beforeSeek: 0, afterSeek: 0 };
                              window.__prepareVideo = async () => {
                                const v = document.getElementById('vid');
                                if (v.readyState < 1) {
                                  await new Promise(resolve => {
                                    v.addEventListener('loadedmetadata', resolve, { once: true });
                                    setTimeout(resolve, 2500);
                                  });
                                }
                                try { await v.play(); } catch {}
                                window.__mediaState.loaded = v.readyState >= 1 && isFinite(v.duration) && v.duration > 0.5;
                                window.__mediaState.duration = v.duration || 0;
                                window.__mediaState.beforeSeek = v.currentTime;
                                await new Promise(resolve => {
                                  v.addEventListener('seeked', () => {
                                    window.__mediaState.seeked = true;
                                    window.__mediaState.afterSeek = v.currentTime;
                                    resolve();
                                  }, { once: true });
                                  v.currentTime = 0.6;
                                  setTimeout(resolve, 2000);
                                });
                                return JSON.stringify(window.__mediaState);
                              };
                              window.__enterFullscreen = async () => {
                                const p = document.getElementById('player');
                                await p.requestFullscreen();
                                return !!document.fullscreenElement;
                              };
                              window.__exitFullscreen = async () => {
                                if (document.fullscreenElement) await document.exitFullscreen();
                                return !document.fullscreenElement;
                              };
                            </script></body></html>
                            """,
                        "/spa" => """
                            <!doctype html><html><body>
                            <div id="app-root">
                              <nav><button id="goSettings" onclick="navigate('/spa/settings')">Settings</button></nav>
                              <div id="view">home</div>
                              <div id="cookieBanner" class="cookie-consent-banner">Accept cookies</div>
                              <div class="ad-removed-target">Dynamic node kept in DOM</div>
                            </div>
                            <script>
                              window.__routeEvents = [];
                              window.navigate = (p) => {
                                history.pushState({ page: p }, '', p);
                                document.getElementById('view').textContent = 'route:' + p;
                                const card = document.createElement('section');
                                card.id = 'hydrated-panel';
                                card.textContent = 'hydrated-ok';
                                document.getElementById('app-root').appendChild(card);
                                window.__routeEvents.push(p);
                              };
                            </script></body></html>
                            """,
                        "/files" => """
                            <!doctype html><html><body>
                            <input id="fileInput" type="file" />
                            <a id="dlLink" href="/artifact.bin">Download Artifact</a>
                            <div id="uploadStatus">waiting</div>
                            <script>
                              window.__uploadSelected = async () => {
                                const f = document.getElementById('fileInput').files[0];
                                if (!f) return 'no-file';
                                const r = await fetch('/upload', { method: 'POST', headers: { 'X-File-Name': f.name }, body: await f.arrayBuffer() });
                                const j = await r.json();
                                document.getElementById('uploadStatus').textContent = 'uploaded:' + j.name + ':' + j.bytes;
                                return document.getElementById('uploadStatus').textContent;
                              };
                            </script></body></html>
                            """,
                        "/auth-opener" => $$"""
                            <!doctype html><html><body>
                            <div id="authState">pending</div>
                            <script>
                              window.addEventListener('message', (ev) => {
                                if (ev.data && ev.data.token) {
                                  localStorage.setItem('sb_session_token', ev.data.token);
                                  document.cookie = 'sb_auth=1; path=/; max-age=3600';
                                  document.getElementById('authState').textContent = 'authed:' + ev.data.token;
                                }
                              });
                              window.__openPopupAuth = () => {
                                window.__popupWin = window.open('{{baseUrl}}auth-popup', 'oauthPopup', 'width=420,height=480');
                                return !!window.__popupWin;
                              };
                            </script></body></html>
                            """,
                        "/auth-popup" => """
                            <!doctype html><html><body>
                            <div id="popupReady">popup-ok</div>
                            <script>
                              if (window.opener) {
                                window.opener.postMessage({ token: 'oauth_sandbox_token_9421' }, '*');
                              }
                            </script></body></html>
                            """,
                        "/checkout" => $$"""
                            <!doctype html><html><body>
                            <div id="checkoutStatus">init</div>
                            <iframe id="threeDsFrame" src="{{baseUrl}}3ds-challenge"></iframe>
                            <script>
                              window.addEventListener('message', (ev) => {
                                if (ev.data === '3ds-verified') {
                                  document.getElementById('checkoutStatus').textContent = '3ds-complete';
                                }
                              });
                            </script></body></html>
                            """,
                        "/3ds-challenge" => """
                            <!doctype html><html><body>
                            <button id="approve3ds" onclick="parent.postMessage('3ds-verified', '*')">Approve 3DS</button>
                            </body></html>
                            """,
                        _ => "<!doctype html><html><body>ok</body></html>"
                    };

                    byte[] bytes = Encoding.UTF8.GetBytes(html);
                    ctx.Response.StatusCode = 200;
                    ctx.Response.ContentType = "text/html; charset=utf-8";
                    ctx.Response.ContentLength64 = bytes.Length;
                    await ctx.Response.OutputStream.WriteAsync(bytes);
                    ctx.Response.Close();
                }
            });

            var results = new List<CompatCheckResult>();
            try
            {
                // 1. Policy checks: YouTube Ads vs Video Stream, Checkout/3DS, OAuth, Turnstile/CAPTCHA, Adaptive Shield State Sensitivity
                results.Add(VerifyPolicyMatrix(adblock, settings));

                // 2. YouTube-style HTML5 Video Playback, Seeking & Fullscreen API
                results.Add(await VerifyMediaAndFullscreenAsync(app, baseUrl));

                // 3. Voice/Screen Capture Permission & Foreground Isolation (Discord Web model)
                results.Add(await VerifyCapturePermissionsAsync(app, tempRoot, baseUrl));

                // 4. Checkout + 3DS Iframe Challenge Flow (Stripe/PayPal/3DS structural flow)
                results.Add(await VerifyCheckoutAnd3dsIframeAsync(app, baseUrl));

                // 5. OAuth Popup Flow + Cross-Restart Session Storage / Cookie Persistence
                results.Add(await VerifyPopupAuthAndSessionPersistenceAsync(app, storage, baseUrl));

                // 6. SPA PushState + Hydration + Cookie Consent Standard Policy
                results.Add(await VerifySpaAndCookieConsentAsync(app, baseUrl));

                // 7. File Upload (CDP DOM.setFileInputFiles) & Download Round-Trip (SHA-256)
                results.Add(await VerifyFileUploadAndDownloadAsync(app, tempRoot, downloadDir, baseUrl, expectedDownloadSha, () => (lastUploadedBytes, lastUploadFileName)));
            }
            finally
            {
                cts.Cancel();
                try { listener.Stop(); } catch { }
                try { listener.Close(); } catch { }
                try { await Task.WhenAny(serverTask, Task.Delay(500)); } catch { }
            }

            var manualChecklist = new List<string>
            {
                "Live YouTube (youtube.com): verify mid-roll/pre-roll ad skipping, theater/fullscreen toggle, and 1080p+ scrubbing under signed-in session.",
                "Live Discord Web & Desktop Capture (discord.com/app): verify WebRTC voice channel audio, native display/window picker via ScreenCaptureStarting, and audio ducking.",
                "Live Stripe / PayPal Sandbox & 3DS ACS: verify test card checkout (4242... / 3DS2 challenge modal) in Standard mode with real third-party ACS iframes.",
                "Live Google / Microsoft OAuth & Cloudflare Turnstile / reCAPTCHA: complete interactive human verification manually; automation intentionally never solves or bypasses CAPTCHAs."
            };

            var report = new Phase3CompatReport(
                DateTimeOffset.UtcNow,
                AppUpdateService.GetWebView2RuntimeVersion(),
                results.Count,
                results.Count(r => r.Passed),
                results,
                manualChecklist);

            WriteReport(outputDir, report);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static CompatCheckResult VerifyPolicyMatrix(AdBlockService adblock, AppSettings settings)
    {
        var sw = Stopwatch.StartNew();
        // YouTube stream allowed vs ad endpoints blocked
        bool ytAdBlocked = adblock.ShouldBlock("https://pagead2.googlesyndication.com/pagead/js/adsbygoogle.js", "www.youtube.com", false, settings, FilterResourceType.Script);
        bool ytVideoAllowed = !adblock.ShouldBlock("https://rr3---sn-test.googlevideo.com/videoplayback?expire=999", "www.youtube.com", false, settings, FilterResourceType.Media);
        string scriptlet = ShieldScriptletService.BuildDocumentStartShieldScript(settings);
        bool ytScriptletPresent = scriptlet.Contains("adPlacements", StringComparison.Ordinal) && scriptlet.Contains("playerAds", StringComparison.Ordinal);

        // Stripe / PayPal / 3DS / Google OAuth / MS OAuth / Cloudflare Turnstile compatibility rules
        bool stripeAllowed = SiteCompatibilityService.Evaluate(new Uri("https://js.stripe.com/v3/"), "shop.example", FilterResourceType.Script, false).AllowEssentialResource;
        bool paypalAllowed = SiteCompatibilityService.Evaluate(new Uri("https://www.sandbox.paypal.com/sdk/js"), "shop.example", FilterResourceType.Script, false).AllowEssentialResource;
        bool turnstileAllowed = SiteCompatibilityService.Evaluate(new Uri("https://challenges.cloudflare.com/turnstile/v0/api.js"), "auth.example", FilterResourceType.Script, false).AllowEssentialResource;
        bool googleOauthAllowed = SiteCompatibilityService.Evaluate(new Uri("https://accounts.google.com/o/oauth2/v2/auth"), "accounts.google.com", FilterResourceType.Document, true).AllowEssentialResource;
        bool msOauthAllowed = SiteCompatibilityService.Evaluate(new Uri("https://login.microsoftonline.com/common/oauth2/v2.0/authorize"), "login.microsoftonline.com", FilterResourceType.Document, true).AllowEssentialResource;
        bool checkoutStateSensitive = SiteCompatibilityService.IsCheckoutOrAuthPageContext("checkout.stripe.com", "/pay/cs_test");

        var adaptive = new AdaptiveShieldService();
        var stateTab = new BrowserTab { Id = "state-1", Url = "https://checkout.stripe.com/pay/cs_test", DisplayHost = "checkout.stripe.com", IsStateSensitive = checkoutStateSensitive };
        adaptive.BeginNavigation(stateTab.Id, stateTab.Url, stateTab.DisplayHost);
        adaptive.RecordBlockedResource(stateTab.Id, stateTab.DisplayHost, FilterResourceType.Script);
        adaptive.RecordBlockedResource(stateTab.Id, stateTab.DisplayHost, FilterResourceType.Script);
        adaptive.RecordConsoleError(stateTab.Id);
        bool noAutoSwitchOnCheckout = !adaptive.Evaluate(settings, stateTab).ShouldPrompt;

        sw.Stop();
        bool passed = ytAdBlocked && ytVideoAllowed && ytScriptletPresent &&
                      stripeAllowed && paypalAllowed && turnstileAllowed &&
                      googleOauthAllowed && msOauthAllowed && checkoutStateSensitive && noAutoSwitchOnCheckout;

        return new CompatCheckResult(
            "Shield Compatibility Policy Matrix (YT/Stripe/PayPal/OAuth/Turnstile)",
            "Policy + AdaptiveShield",
            passed,
            Math.Round(sw.Elapsed.TotalMilliseconds, 2),
            $"ytAdBlocked={ytAdBlocked}, ytVideoAllowed={ytVideoAllowed}, ytScriptlet={ytScriptletPresent}, stripe={stripeAllowed}, paypal={paypalAllowed}, turnstile={turnstileAllowed}, googleOAuth={googleOauthAllowed}, msOAuth={msOauthAllowed}, stateSensitiveProtected={noAutoSwitchOnCheckout}",
            "Verifies bundled allow/compat rules & state-sensitive checkout protection without weakening network ad-blocking.");
    }

    private static async Task<CompatCheckResult> VerifyMediaAndFullscreenAsync(App app, string baseUrl)
    {
        var sw = Stopwatch.StartNew();
        var space = new Space { Id = "compat-media", ProfileFolderName = "compat_media" };
        var tab = new BrowserTab { SpaceId = space.Id, IsActive = true };
        var pane = new BrowserPaneHost(app, space, tab) { Visibility = Visibility.Visible };
        var navDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        pane.NavigationSucceeded += (_, _) => navDone.TrySetResult(true);

        var fsEvents = new List<bool>();
        pane.FullScreenElementChanged += (_, isFs) => fsEvents.Add(isFs);

        var win = CreateHiddenWindow(pane);
        try
        {
            win.Show();
            win.Activate();
            await pane.NavigateAsync($"{baseUrl}media");
            await navDone.Task.WaitAsync(TimeSpan.FromSeconds(10));

            var core = GetWebView(pane)?.CoreWebView2 ?? throw new InvalidOperationException("Media WebView2 missing.");
            string mediaEval = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", JsonSerializer.Serialize(new
            {
                expression = "window.__prepareVideo()",
                awaitPromise = true,
                userGesture = true,
                returnByValue = true
            }));
            using var evalDoc = JsonDocument.Parse(mediaEval);
            string mediaUnescaped = "{}";
            if (evalDoc.RootElement.TryGetProperty("result", out var rObj) &&
                rObj.TryGetProperty("value", out var vProp))
            {
                mediaUnescaped = vProp.ValueKind == JsonValueKind.String ? (vProp.GetString() ?? "{}") : vProp.GetRawText();
            }
            using var doc = JsonDocument.Parse(mediaUnescaped);
            bool loaded = doc.RootElement.TryGetProperty("loaded", out var loadProp) && loadProp.GetBoolean();
            bool seeked = doc.RootElement.TryGetProperty("seeked", out var seekProp) && seekProp.GetBoolean();
            double afterSeek = doc.RootElement.TryGetProperty("afterSeek", out var asProp) ? asProp.GetDouble() : 0;

            var wv = GetWebView(pane)!;
            wv.Focus();
            string rectJson = await core.ExecuteScriptAsync("(() => { const r = document.getElementById('fsBtn').getBoundingClientRect(); return JSON.stringify({ x: r.left + r.width / 2, y: r.top + r.height / 2 }); })()");
            string? rectStr = JsonSerializer.Deserialize<string>(rectJson);
            using var rectDoc = JsonDocument.Parse(rectStr ?? "{}");
            double bx = rectDoc.RootElement.TryGetProperty("x", out var xp) ? xp.GetDouble() : 100;
            double by = rectDoc.RootElement.TryGetProperty("y", out var yp) ? yp.GetDouble() : 200;

            await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new
            {
                type = "mousePressed",
                x = bx,
                y = by,
                button = "left",
                clickCount = 1
            }));
            await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new
            {
                type = "mouseReleased",
                x = bx,
                y = by,
                button = "left",
                clickCount = 1
            }));
            await Task.Delay(350);
            bool nativeFsActive = core.ContainsFullScreenElement;
            string fsElemCheck = await core.ExecuteScriptAsync("!!document.fullscreenElement");
            string fsExitRes = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", JsonSerializer.Serialize(new
            {
                expression = "window.__exitFullscreen()",
                awaitPromise = true,
                userGesture = true,
                returnByValue = true
            }));
            await Task.Delay(250);

            bool enteredFs = nativeFsActive || fsEvents.Contains(true) || fsElemCheck == "true";
            bool exitedFs = fsEvents.Contains(false) || fsExitRes.Contains("\"value\":true", StringComparison.Ordinal);

            sw.Stop();
            return new CompatCheckResult(
                "HTML5 Video Playback, Seeking & Fullscreen API",
                "Local WebView2 Media Fixture",
                loaded && seeked && enteredFs && exitedFs,
                Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                $"loaded={loaded}, seeked={seeked} (afterSeek={afterSeek:0.00}s), nativeFs={nativeFsActive}, fsElem={fsElemCheck}, fullscreenEvents=[{string.Join(",", fsEvents)}]",
                "Uses deterministic local WAV stream in HTML5 <video> + user-gesture CDP click Fullscreen API inside BrowserPaneHost.");
        }
        finally
        {
            pane.Dispose();
            win.Content = null;
            win.Close();
        }
    }

    private static async Task<CompatCheckResult> VerifyCapturePermissionsAsync(App app, string tempRoot, string baseUrl)
    {
        var sw = Stopwatch.StartNew();
        var originalSettings = app.Settings;
        var originalEnvMgr = app.EnvironmentManager;

        var fakeEnv = await CoreWebView2Environment.CreateAsync(
            null,
            Path.Combine(tempRoot, "fake-media-profile"),
            new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = "--use-fake-device-for-media-stream" });

        var envMgr = new WebViewEnvironmentManager(app.Storage, () => app.Settings);
        var envCacheField = typeof(WebViewEnvironmentManager).GetField("_environments", BindingFlags.Instance | BindingFlags.NonPublic);
        if (envCacheField?.GetValue(envMgr) is ConcurrentDictionary<string, Task<CoreWebView2Environment>> cache)
            cache["space:compat_capture"] = Task.FromResult(fakeEnv);

        Program.SetAppPropertyPublic(app, nameof(App.EnvironmentManager), envMgr);
        var space = new Space { Id = "compat-capture", ProfileFolderName = "compat_capture" };
        var tab = new BrowserTab { SpaceId = space.Id, IsActive = true };
        var pane = new BrowserPaneHost(app, space, tab) { Visibility = Visibility.Visible };
        var win = CreateHiddenWindow(pane);

        try
        {
            var navDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            pane.NavigationSucceeded += (_, _) => navDone.TrySetResult(true);
            win.Show();
            win.Activate();
            await pane.NavigateAsync($"{baseUrl}spa");
            await navDone.Task.WaitAsync(TimeSpan.FromSeconds(10));

            var prompts = new List<CoreWebView2PermissionKind>();
            pane.PermissionPromptHandler = (_, kind) =>
            {
                prompts.Add(kind);
                return Task.FromResult((true, false));
            };

            var core = GetWebView(pane)?.CoreWebView2 ?? throw new InvalidOperationException("Capture WebView2 missing.");
            await core.ExecuteScriptAsync("window.__gumResult='pending'; navigator.mediaDevices.getUserMedia({audio:true,video:true}).then(s=>{s.getTracks().forEach(t=>t.stop());window.__gumResult='granted';}, e=>{window.__gumResult='denied:'+e.name;});");
            for (int i = 0; i < 80; i++)
            {
                string val = await core.ExecuteScriptAsync("window.__gumResult");
                if (!val.Contains("pending", StringComparison.Ordinal))
                    break;
                await Task.Delay(50);
            }
            string gumFinal = await core.ExecuteScriptAsync("window.__gumResult");
            bool mediaGranted = gumFinal.Contains("granted", StringComparison.Ordinal) && prompts.Count > 0;

            bool screenForegroundSameOrigin = PermissionService.CanRequestScreenCapture(baseUrl + "spa", baseUrl + "spa", true, app.Settings, space.Id);
            bool screenBackgroundBlocked = !PermissionService.CanRequestScreenCapture(baseUrl + "spa", baseUrl + "spa", false, app.Settings, space.Id);
            bool screenCrossOriginBlocked = !PermissionService.CanRequestScreenCapture("https://evil.example/embed", baseUrl + "spa", true, app.Settings, space.Id);

            sw.Stop();
            bool passed = mediaGranted && screenForegroundSameOrigin && screenBackgroundBlocked && screenCrossOriginBlocked;
            return new CompatCheckResult(
                "Voice Call Media Permissions & Screen-Capture Policy (Discord Web model)",
                "WebView2 Fake Media Devices + PermissionService",
                passed,
                Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                $"gumResult={gumFinal}, prompts={prompts.Count}, fgScreenAllow={screenForegroundSameOrigin}, bgScreenBlock={screenBackgroundBlocked}, crossOriginBlock={screenCrossOriginBlocked}",
                "Real WebRTC SFU transport and OS window picker selection require interactive Discord Web session.");
        }
        finally
        {
            pane.Dispose();
            win.Content = null;
            win.Close();
            Program.SetAppPropertyPublic(app, nameof(App.EnvironmentManager), originalEnvMgr);
            Program.SetAppPropertyPublic(app, nameof(App.Settings), originalSettings);
        }
    }

    private static async Task<CompatCheckResult> VerifyCheckoutAnd3dsIframeAsync(App app, string baseUrl)
    {
        var sw = Stopwatch.StartNew();
        var space = new Space { Id = "compat-checkout", ProfileFolderName = "compat_checkout" };
        var tab = new BrowserTab { SpaceId = space.Id, IsActive = true };
        var pane = new BrowserPaneHost(app, space, tab) { Visibility = Visibility.Visible };
        var navDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        pane.NavigationSucceeded += (_, _) => navDone.TrySetResult(true);
        var win = CreateHiddenWindow(pane);

        try
        {
            win.Show();
            await pane.NavigateAsync($"{baseUrl}checkout");
            await navDone.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var core = GetWebView(pane)?.CoreWebView2 ?? throw new InvalidOperationException("Checkout WebView2 missing.");
            await Task.Delay(250);
            await core.ExecuteScriptAsync("document.getElementById('threeDsFrame').contentDocument.getElementById('approve3ds').click()");
            await Task.Delay(150);
            string status = await core.ExecuteScriptAsync("document.getElementById('checkoutStatus').textContent");
            bool passed = status.Contains("3ds-complete", StringComparison.Ordinal);
            sw.Stop();
            return new CompatCheckResult(
                "Checkout & 3D Secure Iframe Callback Flow",
                "Local Multi-Frame PostMessage Simulation",
                passed,
                Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                $"checkoutStatus={status}",
                "Simulates multi-frame postMessage approval locally without executing real financial transactions.");
        }
        finally
        {
            pane.Dispose();
            win.Content = null;
            win.Close();
        }
    }

    private static async Task<CompatCheckResult> VerifyPopupAuthAndSessionPersistenceAsync(App app, StorageService storage, string baseUrl)
    {
        var sw = Stopwatch.StartNew();
        var space = new Space { Id = "compat-auth", ProfileFolderName = "compat_auth" };
        BrowserPaneHost? popupPane = null;
        bool popupClosed = false;

        var openerTab = new BrowserTab { SpaceId = space.Id, IsActive = true };
        var openerPane = new BrowserPaneHost(app, space, openerTab) { Visibility = Visibility.Visible };
        var navDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        openerPane.NavigationSucceeded += (_, _) => navDone.TrySetResult(true);
        var win = CreateHiddenWindow(openerPane);
        var popupWin = new Window { Width = 400, Height = 400, Left = -10000, Top = -10000, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.ToolWindow };

        bool popupHandled = false;
        string authText = string.Empty;
        string persistedToken = string.Empty;
        string persistedCookie = string.Empty;

        try
        {
            openerPane.CreatePopupPaneHandler = () =>
            {
                popupPane = new BrowserPaneHost(app, space, new BrowserTab { SpaceId = space.Id }, isPrivate: false);
                popupPane.CloseRequested += (_, _) =>
                {
                    popupClosed = true;
                    popupPane.Dispose();
                    popupWin.Content = null;
                    popupWin.Close();
                };
                popupWin.Content = popupPane;
                popupWin.Show();
                return popupPane;
            };

            win.Show();
            await openerPane.NavigateAsync($"{baseUrl}auth-opener");
            await navDone.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var core = GetWebView(openerPane)?.CoreWebView2 ?? throw new InvalidOperationException("Auth WebView2 missing.");

            await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", JsonSerializer.Serialize(new
            {
                expression = "window.__openPopupAuth()",
                userGesture = true,
                returnByValue = true
            }));

            for (int i = 0; i < 80; i++)
            {
                authText = await core.ExecuteScriptAsync("document.getElementById('authState').textContent");
                if (authText.Contains("oauth_sandbox_token_9421", StringComparison.Ordinal))
                {
                    popupHandled = popupPane != null;
                    break;
                }
                await Task.Delay(50);
            }

            if (popupPane != null)
            {
                var popCore = GetWebView(popupPane)?.CoreWebView2;
                if (popCore != null)
                    await popCore.ExecuteScriptAsync("window.close()");
                for (int i = 0; i < 40 && !popupClosed; i++)
                    await Task.Delay(50);
            }
            // Allow Chromium storage service to flush persistent cookie & localStorage to profile SQLite/LevelDB
            await Task.Delay(350);
        }
        finally
        {
            openerPane.Dispose();
            win.Content = null;
            win.Close();
            if (popupPane != null && !popupClosed)
            {
                popupPane.Dispose();
                popupWin.Content = null;
                popupWin.Close();
            }
        }

        // Persist session JSON & reopen a new BrowserPaneHost in the exact same Space profile
        var persistedSpace = new Space
        {
            Id = space.Id,
            ProfileFolderName = space.ProfileFolderName,
            Tabs = [new BrowserTab { SpaceId = space.Id, Url = $"{baseUrl}auth-opener", Title = "Auth Session" }]
        };
        var savedSession = new SessionState
        {
            ActiveSpaceId = space.Id,
            Spaces = [persistedSpace]
        };
        storage.SaveSession(savedSession);
        var loadedSession = storage.LoadSession();
        bool sessionJsonRoundTrip = loadedSession.Spaces.Count == 1 &&
                                    loadedSession.Spaces[0].Tabs.Count == 1 &&
                                    loadedSession.Spaces[0].Tabs[0].Url == $"{baseUrl}auth-opener";

        var tab2 = new BrowserTab { SpaceId = space.Id, IsActive = true };
        var pane2 = new BrowserPaneHost(app, space, tab2) { Visibility = Visibility.Visible };
        var nav2 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        pane2.NavigationSucceeded += (_, _) => nav2.TrySetResult(true);
        var win2 = CreateHiddenWindow(pane2);
        try
        {
            win2.Show();
            await pane2.NavigateAsync($"{baseUrl}auth-opener");
            await nav2.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var core2 = GetWebView(pane2)?.CoreWebView2 ?? throw new InvalidOperationException("Restart WebView2 missing.");
            persistedToken = await core2.ExecuteScriptAsync("localStorage.getItem('sb_session_token')");
            persistedCookie = await core2.ExecuteScriptAsync("document.cookie");
        }
        finally
        {
            pane2.Dispose();
            win2.Content = null;
            win2.Close();
        }

        sw.Stop();
        bool passed = popupHandled && popupClosed && sessionJsonRoundTrip &&
                      persistedToken.Contains("oauth_sandbox_token_9421", StringComparison.Ordinal) &&
                      persistedCookie.Contains("sb_auth=1", StringComparison.Ordinal);

        return new CompatCheckResult(
            "Popup Auth Flow & Cross-Restart Session Persistence",
            "BrowserPaneHost Popup + StorageService + Space Profile",
            passed,
            Math.Round(sw.Elapsed.TotalMilliseconds, 2),
            $"popupHandled={popupHandled}, popupClosed={popupClosed}, sessionJsonOk={sessionJsonRoundTrip}, persistedStorage={persistedToken}, persistedCookie={persistedCookie}",
            "Verifies opener profile parity, postMessage auth callback, and profile storage persistence across WebView2 recreation.");
    }

    private static async Task<CompatCheckResult> VerifySpaAndCookieConsentAsync(App app, string baseUrl)
    {
        var sw = Stopwatch.StartNew();
        var space = new Space { Id = "compat-spa", ProfileFolderName = "compat_spa" };
        var tab = new BrowserTab { SpaceId = space.Id, IsActive = true };
        var pane = new BrowserPaneHost(app, space, tab) { Visibility = Visibility.Visible };
        var navDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        pane.NavigationSucceeded += (_, _) => navDone.TrySetResult(true);
        var win = CreateHiddenWindow(pane);

        try
        {
            win.Show();
            await pane.NavigateAsync($"{baseUrl}spa");
            await navDone.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var core = GetWebView(pane)?.CoreWebView2 ?? throw new InvalidOperationException("SPA WebView2 missing.");

            await core.ExecuteScriptAsync("document.getElementById('goSettings').click()");
            await Task.Delay(200);
            string spaJson = await core.ExecuteScriptAsync("""
                (() => JSON.stringify({
                  url: location.pathname,
                  hydrated: document.getElementById('hydrated-panel')?.textContent,
                  bannerVisible: getComputedStyle(document.getElementById('cookieBanner')).display !== 'none',
                  nodeInDom: !!document.querySelector('.ad-removed-target')
                }))()
                """);
            string? unescaped = JsonSerializer.Deserialize<string>(spaJson);
            using var doc = JsonDocument.Parse(unescaped ?? "{}");
            bool routeOk = doc.RootElement.TryGetProperty("url", out var u) && u.GetString() == "/spa/settings";
            bool hydratedOk = doc.RootElement.TryGetProperty("hydrated", out var h) && h.GetString() == "hydrated-ok";
            bool bannerVisibleInStd = doc.RootElement.TryGetProperty("bannerVisible", out var b) && b.GetBoolean();
            bool domPreserved = doc.RootElement.TryGetProperty("nodeInDom", out var n) && n.GetBoolean();

            sw.Stop();
            bool passed = routeOk && hydratedOk && bannerVisibleInStd && domPreserved;
            return new CompatCheckResult(
                "SPA Dynamic Routing, DOM Stability & Cookie Consent Standard Mode",
                "Local SPA + Standard Shield Policy",
                passed,
                Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                $"routeOk={routeOk}, hydratedOk={hydratedOk}, cookieBannerInteractiveInStandard={bannerVisibleInStd}, domPreserved={domPreserved}",
                "Confirms Standard mode preserves framework DOM nodes and explicit cookie consent controls when BlockCookieBanners is off.");
        }
        finally
        {
            pane.Dispose();
            win.Content = null;
            win.Close();
        }
    }

    private static async Task<CompatCheckResult> VerifyFileUploadAndDownloadAsync(
        App app,
        string tempRoot,
        string downloadDir,
        string baseUrl,
        string expectedDownloadSha,
        Func<(byte[]? Bytes, string? FileName)> getUploadState)
    {
        var sw = Stopwatch.StartNew();
        string uploadFile = Path.Combine(tempRoot, "upload-sample.txt");
        byte[] uploadBytes = Encoding.UTF8.GetBytes("SearchBrowser-Upload-Sample-Payload-2026");
        File.WriteAllBytes(uploadFile, uploadBytes);

        var space = new Space { Id = "compat-files", ProfileFolderName = "compat_files" };
        var tab = new BrowserTab { SpaceId = space.Id, IsActive = true };
        var pane = new BrowserPaneHost(app, space, tab) { Visibility = Visibility.Visible };
        var navDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        pane.NavigationSucceeded += (_, _) => navDone.TrySetResult(true);
        var win = CreateHiddenWindow(pane);

        try
        {
            win.Show();
            await pane.NavigateAsync($"{baseUrl}files");
            await navDone.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var core = GetWebView(pane)?.CoreWebView2 ?? throw new InvalidOperationException("Files WebView2 missing.");

            // Redirect download into sandbox temp folder so user's Desktop/Downloads are untouched
            core.Profile.DefaultDownloadFolderPath = downloadDir;

            // Attach file via CDP DOM.setFileInputFiles (identical to file picker resolution)
            await core.CallDevToolsProtocolMethodAsync("DOM.enable", "{}");
            string docRes = await core.CallDevToolsProtocolMethodAsync("DOM.getDocument", "{\"depth\":1}");
            using var docJson = JsonDocument.Parse(docRes);
            int rootNodeId = docJson.RootElement.GetProperty("root").GetProperty("nodeId").GetInt32();
            string qRes = await core.CallDevToolsProtocolMethodAsync("DOM.querySelector", JsonSerializer.Serialize(new { nodeId = rootNodeId, selector = "#fileInput" }));
            using var qJson = JsonDocument.Parse(qRes);
            int inputNodeId = qJson.RootElement.GetProperty("nodeId").GetInt32();
            await core.CallDevToolsProtocolMethodAsync("DOM.setFileInputFiles", JsonSerializer.Serialize(new { nodeId = inputNodeId, files = new[] { uploadFile } }));

            string uploadEval = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", JsonSerializer.Serialize(new
            {
                expression = "window.__uploadSelected()",
                awaitPromise = true,
                returnByValue = true
            }));
            string uploadRes = uploadEval;
            var (recvBytes, recvName) = getUploadState();
            bool uploadOk = recvBytes != null && recvBytes.SequenceEqual(uploadBytes) && recvName == "upload-sample.txt";

            // Trigger download and await completion via app.Downloads collection
            int countBefore = app.Downloads.Count;
            await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", JsonSerializer.Serialize(new
            {
                expression = "document.getElementById('dlLink').click()",
                userGesture = true
            }));

            DownloadItem? downloaded = null;
            for (int i = 0; i < 80; i++)
            {
                if (app.Downloads.Count > countBefore)
                {
                    downloaded = app.Downloads[^1];
                    if (downloaded.State == DownloadState.Completed)
                        break;
                }
                await Task.Delay(50);
            }

            bool downloadOk = false;
            string actualSha = string.Empty;
            if (downloaded?.State == DownloadState.Completed && File.Exists(downloaded.FullPath))
            {
                actualSha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(downloaded.FullPath))).ToLowerInvariant();
                downloadOk = string.Equals(actualSha, expectedDownloadSha, StringComparison.Ordinal);
            }

            sw.Stop();
            return new CompatCheckResult(
                "File Upload & Download Round-Trip (SHA-256 Verified)",
                "CDP File Input + CoreWebView2 DownloadManager",
                uploadOk && downloadOk,
                Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                $"uploadOk={uploadOk} (status={uploadRes}), downloadOk={downloadOk} (state={downloaded?.State}, shaMatch={actualSha == expectedDownloadSha})",
                "Download routed to isolated temp profile download folder; OS native file dialog interaction simulated via CDP setFileInputFiles.");
        }
        finally
        {
            pane.Dispose();
            win.Content = null;
            win.Close();
        }
    }

    private static byte[] BuildSilentWavBytes(int durationMs, int sampleRate)
    {
        int sampleCount = sampleRate * durationMs / 1000;
        int dataSize = sampleCount * 2;
        byte[] wav = new byte[44 + dataSize];
        Encoding.ASCII.GetBytes("RIFF").CopyTo(wav, 0);
        BitConverter.GetBytes(36 + dataSize).CopyTo(wav, 4);
        Encoding.ASCII.GetBytes("WAVEfmt ").CopyTo(wav, 8);
        BitConverter.GetBytes(16).CopyTo(wav, 16);
        BitConverter.GetBytes((short)1).CopyTo(wav, 20);
        BitConverter.GetBytes((short)1).CopyTo(wav, 22);
        BitConverter.GetBytes(sampleRate).CopyTo(wav, 24);
        BitConverter.GetBytes(sampleRate * 2).CopyTo(wav, 28);
        BitConverter.GetBytes((short)2).CopyTo(wav, 32);
        BitConverter.GetBytes((short)16).CopyTo(wav, 34);
        Encoding.ASCII.GetBytes("data").CopyTo(wav, 36);
        BitConverter.GetBytes(dataSize).CopyTo(wav, 40);
        return wav;
    }

    private static Window CreateHiddenWindow(BrowserPaneHost pane) =>
        new()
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

    private static WebView2? GetWebView(BrowserPaneHost pane)
    {
        var field = typeof(BrowserPaneHost).GetField("_webView", BindingFlags.Instance | BindingFlags.NonPublic);
        return field?.GetValue(pane) as WebView2;
    }

    private static void WriteReport(string outputDir, Phase3CompatReport report)
    {
        File.WriteAllText(
            Path.Combine(outputDir, "phase3-compat.json"),
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));

        var md = new StringBuilder();
        md.AppendLine("# Phase 3 — Website Compatibility Report");
        md.AppendLine();
        md.AppendLine($"- Captured UTC: `{report.CapturedUtc:O}`");
        md.AppendLine($"- WebView2 Runtime: `{report.WebView2RuntimeVersion}`");
        md.AppendLine($"- Automated Compatibility Checks: `{report.PassedChecks}/{report.TotalAutomatedChecks}` passed");
        md.AppendLine();
        md.AppendLine("## Automated Functional & Policy Checks");
        md.AppendLine("| Scenario | Scope | Passed | Duration (ms) | Evidence | Limitation / Notes |");
        md.AppendLine("|---|---|---:|---:|---|---|");
        foreach (var c in report.AutomatedChecks)
            md.AppendLine($"| {c.Scenario} | {c.Scope} | {c.Passed} | {c.DurationMs:0.00} | {c.Evidence} | {c.LimitationOrManualScope} |");

        md.AppendLine();
        md.AppendLine("## Manual Live-Site Verification Matrix (External Accounts / Anti-Bot Gated)");
        foreach (var m in report.ManualInteractiveChecklist)
            md.AppendLine($"- [ ] {m}");

        File.WriteAllText(Path.Combine(outputDir, "phase3-compat.md"), md.ToString());
    }
}
