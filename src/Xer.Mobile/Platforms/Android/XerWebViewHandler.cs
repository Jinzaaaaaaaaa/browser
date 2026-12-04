using System.Collections.Concurrent;
using System.IO;
using System.Text;
using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Android.Webkit;
using Android.Widget;
using Microsoft.Maui.Handlers;
using SearchBrowser.Models;
using SearchBrowser.Services;
using Xer.Mobile.Controls;
using Xer.Mobile.Services;
using AndroidApp = Android.App;
using AndroidUri = Android.Net.Uri;
using AView = Android.Views.View;
using AWebView = Android.Webkit.WebView;

namespace Xer.Mobile.Platforms.Android;

/// <summary>
/// Hosts pooled Android WebView instances keyed by BrowserTab.Id inside a FrameLayout
/// for instant tab switching, Rust AdBlock request interception, privacy scriptlets,
/// OAuth-safe popup tabs, and Element Zapper / Reading Mode JS execution.
/// </summary>
public sealed class XerWebViewHandler : ViewHandler<XerWebControl, FrameLayout>
{
    public static readonly IPropertyMapper<XerWebControl, XerWebViewHandler> Mapper =
        new PropertyMapper<XerWebControl, XerWebViewHandler>(ViewMapper)
        {
            [nameof(XerWebControl.State)] = MapState
        };

    private readonly Dictionary<string, AWebView> _webViews = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _tabUrls = new(StringComparer.Ordinal);
    private MobileBrowserState? _boundState;
    private string? _visibleTabId;
    private readonly HashSet<string> _restoringLoads = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTime> _lastCapture = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _renderedRevisions = new(StringComparer.Ordinal);
    private readonly HashSet<string> _failedPreviews = new(StringComparer.Ordinal);
    private readonly HashSet<string> _capturesInFlight = new(StringComparer.Ordinal);
    private bool _previewPrivateMode;
    private long _previewModeGeneration;
    private bool _lowRamDevice;

    public XerWebViewHandler() : base(Mapper)
    {
    }

    protected override FrameLayout CreatePlatformView()
    {
        _lowRamDevice = (Context.GetSystemService(global::Android.Content.Context.ActivityService) as global::Android.App.ActivityManager)?.IsLowRamDevice == true;
        var container = new FrameLayout(Context);
        container.SetBackgroundColor(global::Android.Graphics.Color.ParseColor(
            XerThemeManager.IsDarkTheme ? "#000000" : "#FFFFFF"));
        return container;
    }

    protected override void DisconnectHandler(FrameLayout platformView)
    {
        _boundState?.Previews.Clear();
        UnbindState();
        foreach (var wv in _webViews.Values)
            DestroyWebView(wv);
        _webViews.Clear();
        _tabUrls.Clear();
        base.DisconnectHandler(platformView);
    }

    private static void MapState(XerWebViewHandler handler, XerWebControl control)
    {
        handler.BindState(control.State);
    }

    private void BindState(MobileBrowserState? state)
    {
        if (ReferenceEquals(_boundState, state))
            return;

        UnbindState();
        _boundState = state;
        ++_previewModeGeneration;
        _previewPrivateMode = state != null && state.IsTabPrivate(state.ActiveTab.Id);
        if (state == null)
            return;

        state.SessionLayoutChanged += OnSessionLayoutChanged;
        state.NavigationRequested += OnNavigationRequested;
        state.ReloadRequested += OnReloadRequested;
        state.StopRequested += OnStopRequested;
        state.GoBackRequested += OnGoBackRequested;
        state.GoForwardRequested += OnGoForwardRequested;
        state.ScriptExecutionRequested += OnScriptExecutionRequested;
        state.TabDestroyed += OnTabDestroyed;
        state.PreviewCaptureRequested += OnPreviewCaptureRequested;

        SyncActiveTabView();
    }

    private void UnbindState()
    {
        if (_boundState == null)
            return;

        _boundState.SessionLayoutChanged -= OnSessionLayoutChanged;
        _boundState.NavigationRequested -= OnNavigationRequested;
        _boundState.ReloadRequested -= OnReloadRequested;
        _boundState.StopRequested -= OnStopRequested;
        _boundState.GoBackRequested -= OnGoBackRequested;
        _boundState.GoForwardRequested -= OnGoForwardRequested;
        _boundState.ScriptExecutionRequested -= OnScriptExecutionRequested;
        _boundState.TabDestroyed -= OnTabDestroyed;
        _boundState.PreviewCaptureRequested -= OnPreviewCaptureRequested;
        _boundState = null;
    }

    private void RefreshPreviewMode()
    {
        bool privateMode = _boundState != null && _boundState.IsTabPrivate(_boundState.ActiveTab.Id);
        if (_previewPrivateMode == privateMode) return;
        _previewPrivateMode = privateMode;
        ++_previewModeGeneration;
    }

    private void OnSessionLayoutChanged()
    {
        // Record every mode transition at the event, including round trips before queued UI work runs.
        RefreshPreviewMode();
        MainThread.BeginInvokeOnMainThread(SyncActiveTabView);
    }

    private void OnNavigationRequested(string tabId, string url)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_boundState == null)
                return;

            var tab = FindTab(tabId);
            if (tab == null)
                return;

            var wv = GetOrCreateWebView(tab);
            _tabUrls[tabId] = url;
            if (_boundState.ActiveTab.Id == tabId) ShowOnlyTab(tabId);
            wv.LoadUrl(url);
        });
    }

    private void OnReloadRequested(string tabId)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_webViews.TryGetValue(tabId, out var wv))
                wv.Reload();
        });
    }

    private void OnStopRequested(string tabId)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_webViews.TryGetValue(tabId, out var wv))
            {
                _boundState?.Navigations.Fail(tabId, _boundState.Navigations.Revision(tabId));
                wv.StopLoading();
            }
        });
    }

    private void OnGoBackRequested(string tabId)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_webViews.TryGetValue(tabId, out var wv) && wv.CanGoBack())
                wv.GoBack();
        });
    }

    private void OnGoForwardRequested(string tabId)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_webViews.TryGetValue(tabId, out var wv) && wv.CanGoForward())
                wv.GoForward();
        });
    }

    private void OnScriptExecutionRequested(string tabId, string script)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_webViews.TryGetValue(tabId, out var wv))
                wv.EvaluateJavascript(script, null);
        });
    }

    private void OnTabDestroyed(string tabId)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            _tabUrls.TryRemove(tabId, out _);
            _restoringLoads.Remove(tabId);
            _lastCapture.Remove(tabId);
            _renderedRevisions.Remove(tabId);
            _failedPreviews.Remove(tabId);
            _capturesInFlight.Remove(tabId);
            if (_webViews.Remove(tabId, out var wv))
            {
                PlatformView?.RemoveView(wv);
                DestroyWebView(wv);
            }
        });
    }

    private void SyncActiveTabView()
    {
        if (_boundState == null || PlatformView == null)
            return;

        var active = _boundState.ActiveTab;
        if (active.Url.Equals("search://newtab", StringComparison.OrdinalIgnoreCase))
        {
            HideAllWebViews();
            return;
        }

        bool creating = !_webViews.ContainsKey(active.Id);
        var wv = GetOrCreateWebView(active);
        ShowOnlyTab(active.Id);

        if (!_tabUrls.TryGetValue(active.Id, out var loadedUrl) || string.IsNullOrEmpty(loadedUrl))
        {
            _tabUrls[active.Id] = active.Url;
            if (UrlPrivacyService.IsSafeHttpUrl(active.Url))
            {
                if (creating) _restoringLoads.Add(active.Id);
                wv.LoadUrl(active.Url);
            }
        }
    }

    private void HideAllWebViews()
    {
        CaptureVisible();
        _visibleTabId = null;
        UpdateSecureWindow();
        foreach (var wv in _webViews.Values)
            wv.Visibility = ViewStates.Gone;
    }

    private void ShowOnlyTab(string tabId)
    {
        if (_visibleTabId != tabId) CaptureVisible();
        _visibleTabId = tabId;
        UpdateSecureWindow();
        foreach (var kv in _webViews)
            kv.Value.Visibility = string.Equals(kv.Key, tabId, StringComparison.Ordinal)
                ? ViewStates.Visible
                : ViewStates.Gone;
    }

    private AWebView GetOrCreateWebView(BrowserTab tab, bool registerEmpty = false)
    {
        if (_webViews.TryGetValue(tab.Id, out var existing))
            return existing;

        var wv = CreateConfiguredWebView(tab);
        _webViews[tab.Id] = wv;
        PlatformView.AddView(wv, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.MatchParent));
        wv.Visibility = string.Equals(_visibleTabId, tab.Id, StringComparison.Ordinal)
            ? ViewStates.Visible
            : ViewStates.Gone;
        return wv;
    }

    private AWebView CreateConfiguredWebView(BrowserTab tab)
    {
        var wv = new AWebView(Context);
        var state = _boundState!;
        var isPrivate = state.IsTabPrivate(tab.Id);

        var s = wv.Settings;
        s.JavaScriptEnabled = true;
        s.DomStorageEnabled = !isPrivate;
        s.DatabaseEnabled = !isPrivate;
        s.SetSupportMultipleWindows(true);
        s.JavaScriptCanOpenWindowsAutomatically = true;
        s.MediaPlaybackRequiresUserGesture = true;
        s.MixedContentMode = MixedContentHandling.NeverAllow;
        s.SafeBrowsingEnabled = true;
        s.UseWideViewPort = true;
        s.LoadWithOverviewMode = true;
        s.SetSupportZoom(true);
        s.BuiltInZoomControls = true;
        s.DisplayZoomControls = false;

        if (isPrivate)
            s.CacheMode = CacheModes.NoCache;

        var cookieManager = CookieManager.Instance;
        if (cookieManager != null)
        {
            cookieManager.SetAcceptCookie(true);
            bool allow3p = string.Equals(state.Settings.TrackingPreventionLevel, "None", StringComparison.OrdinalIgnoreCase);
            cookieManager.SetAcceptThirdPartyCookies(wv, !isPrivate && allow3p);
        }

        wv.SetWebViewClient(new XerWebViewClient(this, tab.Id));
        wv.SetWebChromeClient(new XerWebChromeClient(this, tab.Id));
        wv.SetDownloadListener(new XerDownloadListener(this, tab.Id));
        wv.AddJavascriptInterface(new XerZapperBridge(this, tab.Id), "__xerNativeBridge");
        return wv;
    }

    private BrowserTab? FindTab(string tabId) =>
        _boundState?.Session.Spaces.SelectMany(s => s.Tabs)
            .FirstOrDefault(t => string.Equals(t.Id, tabId, StringComparison.Ordinal));

    private void UpdateSecureWindow()
    {
        var window = Platform.CurrentActivity?.Window;
        if (_boundState?.AllTabs.Any(t => _boundState.IsTabPrivate(t.Id)) == true)
            window?.AddFlags(WindowManagerFlags.Secure);
        else window?.ClearFlags(WindowManagerFlags.Secure);
    }

    private void OnPreviewCaptureRequested()
    {
        // Overview navigation must snapshot the still-attached viewport before pushing its page.
        if (MainThread.IsMainThread) CaptureVisible();
        else MainThread.BeginInvokeOnMainThread(CaptureVisible);
    }

    private void CaptureVisible()
    {
        if (_visibleTabId is { } id && _webViews.TryGetValue(id, out var view)) CapturePreview(id, view);
    }

    [System.Diagnostics.Conditional("DEBUG")]
    private static void PreviewDiagnostic(string outcome) =>
        System.Diagnostics.Debug.WriteLine($"Xer preview: {outcome}");

    private void CapturePreview(string tabId, AWebView view)
    {
        var state = _boundState;
        var tab = FindTab(tabId);
        RefreshPreviewMode();
        if (state == null || tab == null || _previewPrivateMode || state.IsTabPrivate(tabId) || _failedPreviews.Contains(tabId) || tab.IsLoading || tab.IsNewTabPage ||
            view.Visibility != ViewStates.Visible || !view.IsAttachedToWindow || view.Width <= 0 || view.Height <= 0)
        {
            PreviewDiagnostic("not ready or protected");
            return;
        }
        var revision = state.Navigations.Revision(tabId);
        if (!_renderedRevisions.TryGetValue(tabId, out var rendered) || rendered != revision)
        {
            var url = view.Url;
            var modeGeneration = _previewModeGeneration;
            view.PostVisualStateCallback(revision, new SnapshotReady(() =>
            {
                if (_boundState != state || _previewModeGeneration != modeGeneration || _failedPreviews.Contains(tabId) ||
                    !_webViews.TryGetValue(tabId, out var owned) || !ReferenceEquals(owned, view) ||
                    state.Navigations.Revision(tabId) != revision || view.Url != url || state.FindTab(tabId) == null) return;
                _renderedRevisions[tabId] = revision;
                CapturePreview(tabId, view);
            }));
            return;
        }
        if (_capturesInFlight.Contains(tabId)) return;
        if (_lastCapture.TryGetValue(tabId, out var last) && DateTime.UtcNow - last < TimeSpan.FromSeconds(2) &&
            state.Previews.Get(tabId, revision) != null) return;
        var generation = state.Previews.Generation;
        var capturedUrl = view.Url;
        var captureModeGeneration = _previewModeGeneration;
        Bitmap? bitmap = null;
        try
        {
            // Draw synchronously before a tab switch hides this view. The visual callback already confirmed this generation rendered.
            var (width, height) = MobilePreviewSize.ForViewport(view.Width, view.Height, _lowRamDevice);
            bitmap = Bitmap.CreateBitmap(width, height, Bitmap.Config.Argb8888!);
            using (var canvas = new Canvas(bitmap))
            {
                canvas.DrawColor(global::Android.Graphics.Color.White);
                float scale = Math.Max((float)width / view.Width, (float)height / view.Height);
                canvas.Scale(scale, scale);
                view.Draw(canvas);
            }
            var captured = bitmap; bitmap = null;
            _capturesInFlight.Add(tabId);
            _ = Task.Run(() =>
            {
                byte[]? bytes = null;
                try
                {
                    using (captured)
                    using (var stream = new MemoryStream())
                        if (captured.Compress(Bitmap.CompressFormat.Png!, 100, stream)) bytes = stream.ToArray();
                }
                catch (Exception) { PreviewDiagnostic("encoding unavailable"); }
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    _capturesInFlight.Remove(tabId);
                    if (bytes == null || _boundState != state || !_webViews.TryGetValue(tabId, out var owned) ||
                        !ReferenceEquals(owned, view) || state.FindTab(tabId) == null || state.IsTabPrivate(tabId) || _failedPreviews.Contains(tabId) ||
                        state.IsTabPrivate(state.ActiveTab.Id) || _previewModeGeneration != captureModeGeneration ||
                        state.Navigations.Revision(tabId) != revision ||
                        view.Url != capturedUrl)
                    {
                        PreviewDiagnostic("stale generation");
                        return;
                    }
                    if (state.Previews.Put(tabId, revision, bytes, (long)width * height * 4, generation))
                    {
                        _lastCapture[tabId] = DateTime.UtcNow;
                        PreviewDiagnostic("success");
                    }
                    else PreviewDiagnostic("memory pressure or stale generation");
                });
            });
        }
        catch (Exception) { PreviewDiagnostic("surface unavailable"); }
        finally { bitmap?.Dispose(); }
    }

    private sealed class SnapshotReady(Action capture) : AWebView.VisualStateCallback
    {
        public override void OnComplete(long requestId) => capture();
    }

    private static void DestroyWebView(AWebView wv)
    {
        try
        {
            wv.StopLoading();
            wv.SetWebViewClient(null!);
            wv.SetWebChromeClient(null);
            wv.LoadUrl("about:blank");
            wv.ClearHistory();
            wv.Destroy();
        }
        catch
        {
            // Ignore teardown errors
        }
    }

    private sealed class XerWebViewClient : WebViewClient
    {
        private readonly XerWebViewHandler _owner;
        private readonly string _tabId;
        private int _pendingBlockedCount;
        private int _pendingAdsCount;
        private int _pendingTrackersCount;
        private int _notifyPending;
        private string? _lastInjectedUrl;
        private long _navigationRevision;
        private string? _navigationUrl;
        private bool _failed;
        private bool _finished;

        public XerWebViewClient(XerWebViewHandler owner, string tabId)
        {
            _owner = owner;
            _tabId = tabId;
        }

        public override WebResourceResponse? ShouldInterceptRequest(AWebView? view, IWebResourceRequest? request)
        {
            var state = _owner._boundState;
            var requestUrl = request?.Url?.ToString();
            if (state == null || string.IsNullOrWhiteSpace(requestUrl))
                return base.ShouldInterceptRequest(view, request);

            if (!Uri.TryCreate(requestUrl, UriKind.Absolute, out var reqUri) ||
                (!reqUri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) &&
                 !reqUri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)))
            {
                return base.ShouldInterceptRequest(view, request);
            }

            _owner._tabUrls.TryGetValue(_tabId, out var currentPageUrl);
            var isMainFrame = request?.IsForMainFrame ?? false;
            var pageHost = isMainFrame
                ? reqUri.Host
                : SearchEngineService.GetDisplayHost(currentPageUrl);
            var resourceType = InferResourceType(request, reqUri, isMainFrame);

            if (state.AdBlock.ShouldBlock(
                    requestUrl,
                    pageHost,
                    isMainFrame,
                    state.Settings,
                    resourceType,
                    currentPageUrl,
                    request?.Method ?? "GET",
                    out _,
                    out _,
                    out var blockKind,
                    out _,
                    reqUri))
            {
                Interlocked.Increment(ref _pendingBlockedCount);
                if (blockKind == FilterBlockKind.Tracker)
                    Interlocked.Increment(ref _pendingTrackersCount);
                else
                    Interlocked.Increment(ref _pendingAdsCount);

                if (Interlocked.Exchange(ref _notifyPending, 1) == 0)
                {
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        Interlocked.Exchange(ref _notifyPending, 0);
                        int total = Interlocked.Exchange(ref _pendingBlockedCount, 0);
                        int ads = Interlocked.Exchange(ref _pendingAdsCount, 0);
                        int trackers = Interlocked.Exchange(ref _pendingTrackersCount, 0);
                        if (total > 0)
                            _owner._boundState?.RecordBlockedStats(_tabId, total, ads, trackers);
                    });
                }
                return CreateBlockedResponse(resourceType, requestUrl);
            }

            return base.ShouldInterceptRequest(view, request);
        }

        public override bool ShouldOverrideUrlLoading(AWebView? view, IWebResourceRequest? request)
        {
            var state = _owner._boundState;
            var url = request?.Url?.ToString();
            if (state == null || string.IsNullOrWhiteSpace(url))
                return false;

            if (url.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase))
                return true;

            if (url.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
                return false;

            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
                return true;

            if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            {
                if (request?.IsForMainFrame == true)
                {
                    var cleaned = UrlPrivacyService.CleanUrl(
                        url,
                        state.Settings,
                        out var modified,
                        out _);
                    if (modified && UrlPrivacyService.IsSafeHttpUrl(cleaned))
                    {
                        _owner._tabUrls[_tabId] = cleaned;
                        view?.LoadUrl(cleaned);
                        return true;
                    }
                }
                return false;
            }

            // Launch external schemes (tel:, mailto:, market:, intent:) outside WebView only on gesture.
            if (request?.HasGesture == true)
            {
                MainThread.BeginInvokeOnMainThread(async () =>
                {
                    try
                    {
                        await Launcher.Default.TryOpenAsync(url);
                    }
                    catch
                    {
                        // Ignore unresolvable external intents
                    }
                });
            }
            return true;
        }

        public override void OnPageStarted(AWebView? view, string? url, Bitmap? favicon)
        {
            base.OnPageStarted(view, url, favicon);
            MobileKeyboard.Dismiss();
            _lastInjectedUrl = null;
            _failed = false;
            _finished = false;
            _navigationUrl = url;
            if (_owner._boundState is { } state)
            {
                _owner._renderedRevisions.Remove(_tabId);
                _owner._failedPreviews.Remove(_tabId);
                _owner._lastCapture.Remove(_tabId);
                _navigationRevision = state.Navigations.Begin(_tabId, url ?? "", _owner._restoringLoads.Contains(_tabId));
                state.Previews.Begin(_tabId, _navigationRevision);
            }
            if (!string.IsNullOrWhiteSpace(url))
                _owner._tabUrls[_tabId] = url;

            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (_owner._boundState?.Navigations.Revision(_tabId) != _navigationRevision || view?.Url != url) return;
                var tab = _owner.FindTab(_tabId);
                if (tab == null)
                    return;
                if (!string.IsNullOrWhiteSpace(url))
                    tab.Url = url;
                tab.IsLoading = true;
                tab.CanGoBack = view?.CanGoBack() ?? false;
                tab.CanGoForward = view?.CanGoForward() ?? false;
            });
        }

        public override void OnPageFinished(AWebView? view, string? url)
        {
            base.OnPageFinished(view, url);
            if (view == null || _owner._boundState?.Navigations.CanFinish(_tabId, _navigationRevision, url, view.Url) != true)
                return;
            if (!string.IsNullOrWhiteSpace(url))
                _owner._tabUrls[_tabId] = url;

            var finishedRevision = _navigationRevision;
            bool failed = _failed;

            MainThread.BeginInvokeOnMainThread(() =>
            {
                var state = _owner._boundState;
                var tab = _owner.FindTab(_tabId);
                if (state == null || tab == null || view == null)
                    return;
                if (state.Navigations.Revision(_tabId) != finishedRevision || view.Url != url) return;

                var pageUrl = url!;
                tab.Url = pageUrl;
                if (!string.IsNullOrWhiteSpace(view.Title))
                    tab.Title = view.Title!;
                tab.IsLoading = false;
                tab.CanGoBack = view.CanGoBack();
                tab.CanGoForward = view.CanGoForward();
                _finished = true;
                _owner._restoringLoads.Remove(_tabId);
                if (!failed) _ = state.RecordVisitAsync(_tabId, finishedRevision, tab.Title, pageUrl);
                state.SaveSessionQuietly();
                if (!failed) _owner.CapturePreview(_tabId, view);
                if (!string.Equals(_lastInjectedUrl, pageUrl, StringComparison.Ordinal))
                {
                    _lastInjectedUrl = pageUrl;
                    InjectPageProtections(view, state, tab, pageUrl);
                }
            });
        }

        public override void OnReceivedError(AWebView? view, IWebResourceRequest? request, WebResourceError? error)
        {
            base.OnReceivedError(view, request, error);
            if (request?.IsForMainFrame == true) FailNavigation();
        }
        public override void OnReceivedHttpError(AWebView? view, IWebResourceRequest? request, WebResourceResponse? errorResponse)
        {
            base.OnReceivedHttpError(view, request, errorResponse);
            if (request?.IsForMainFrame == true && errorResponse?.StatusCode >= 400) FailNavigation();
        }
        public override void OnReceivedSslError(AWebView? view, SslErrorHandler? handler, global::Android.Net.Http.SslError? error)
        {
            handler?.Cancel();
            if (MobileNavigationLedger.IsMainFrameSslFailure(error?.Url, view?.Url) ||
                MobileNavigationLedger.IsMainFrameSslFailure(error?.Url, _navigationUrl)) FailNavigation();
        }
        public override void OnPageCommitVisible(AWebView? view, string? url)
        {
            base.OnPageCommitVisible(view, url);
            if (view == null || string.IsNullOrWhiteSpace(url) || view.Url != url) return;
            _navigationUrl = url;
            _owner._boundState?.Navigations.MarkDocumentCommitted(_tabId, _navigationRevision, url);
        }
        private void FailNavigation()
        {
            _failed = true;
            _owner._failedPreviews.Add(_tabId);
            _owner._renderedRevisions.Remove(_tabId);
            _owner._boundState?.Previews.Remove(_tabId);
            _owner._boundState?.Navigations.Fail(_tabId, _navigationRevision);
            if (_owner.FindTab(_tabId) is { } tab) tab.IsLoading = false;
        }
        public override void DoUpdateVisitedHistory(AWebView? view, string? url, bool isReload)
        {
            base.DoUpdateVisitedHistory(view, url, isReload);
            // Fragment/history API changes update the committed visit, without inventing another page load.
            if (!_finished || _failed || view == null || url != view.Url || !UrlPrivacyService.IsSafeHttpUrl(url)) return;
            _navigationUrl = url;
            _owner._tabUrls[_tabId] = url!;
            if (_owner.FindTab(_tabId) is { } tab) tab.Url = url!;
            if (_owner._boundState is { } state)
            {
                _ = state.RecordVisitAsync(_tabId, _navigationRevision, view.Title, url!);
                state.SaveSessionQuietly();
            }
        }

        private static void InjectPageProtections(
            AWebView view,
            MobileBrowserState state,
            BrowserTab tab,
            string pageUrl)
        {
            if (!UrlPrivacyService.IsSafeHttpUrl(pageUrl))
                return;

            var scripts = new List<string>();
            if (state.Settings.SendGlobalPrivacyControl)
                scripts.Add(PrivacyHeaderService.BuildGpcScript(true));

            var fpScript = state.FingerprintProtection.BuildDocumentScript(
                state.Settings,
                pageUrl,
                state.CurrentSpace.ProfileFolderName,
                state.IsTabPrivate(tab.Id));
            if (!string.IsNullOrWhiteSpace(fpScript))
                scripts.Add(fpScript);

            var host = SearchEngineService.GetDisplayHost(pageUrl);
            var mode = SiteShieldModeStore.GetMode(state.Settings, host);
            tab.ActiveShieldMode = mode;

            if (mode != SiteShieldMode.Off && !AdBlockService.IsAllowlisted(host, state.Settings.AdBlockAllowlist))
            {
                var hideCookies = SiteShieldModeStore.ShouldHideCookieBanners(state.Settings, host, mode);
                scripts.Add(state.AdBlock.BuildCosmeticHideScript(pageUrl, hideCookies));

                var procedural = AdBlockPageScriptService.BuildProceduralRuntimeScript();
                if (!string.IsNullOrWhiteSpace(procedural))
                    scripts.Add(procedural);

                var nativeCosmetics = state.FilterLists.GetCosmeticResources(pageUrl);
                if (nativeCosmetics != null)
                {
                    scripts.Add(AdBlockPageScriptService.BuildDocumentStartRulesScript(
                        pageUrl,
                        nativeCosmetics,
                        allowDestructiveDomRemoval: state.Settings.AllowDestructiveDomRemoval && mode == SiteShieldMode.Aggressive));
                }

                scripts.Add(ShieldScriptletService.BuildDocumentStartShieldScript(state.Settings));
            }

            if (state.Settings.HiddenSelectorsByHost.TryGetValue(host, out var zapped) && zapped.Count > 0)
                scripts.Add(ElementZapperService.GetApplyHiddenSelectorsScript(zapped));

            foreach (var script in scripts)
            {
                if (!string.IsNullOrWhiteSpace(script))
                    view.EvaluateJavascript(script, null);
            }
        }

        private static FilterResourceType InferResourceType(IWebResourceRequest? request, Uri uri, bool isMainFrame)
        {
            if (isMainFrame)
                return FilterResourceType.Document;

            var path = uri.AbsolutePath;
            if (path.EndsWith(".js", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".mjs", StringComparison.OrdinalIgnoreCase))
                return FilterResourceType.Script;
            if (path.EndsWith(".css", StringComparison.OrdinalIgnoreCase))
                return FilterResourceType.Stylesheet;
            if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
                return FilterResourceType.Image;
            if (path.EndsWith(".woff", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".woff2", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase))
                return FilterResourceType.Font;
            if (path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".webm", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
                return FilterResourceType.Media;

            var accept = request?.RequestHeaders != null &&
                         request.RequestHeaders.TryGetValue("Accept", out var value)
                ? value
                : string.Empty;
            if (accept.Contains("text/css", StringComparison.OrdinalIgnoreCase))
                return FilterResourceType.Stylesheet;
            if (accept.Contains("image/", StringComparison.OrdinalIgnoreCase))
                return FilterResourceType.Image;
            if (accept.Contains("application/json", StringComparison.OrdinalIgnoreCase))
                return FilterResourceType.XmlHttpRequest;

            return FilterResourceType.Other;
        }

        private static WebResourceResponse CreateBlockedResponse(FilterResourceType resourceType, string requestUrl)
        {
            if (resourceType == FilterResourceType.Image)
            {
                return new WebResourceResponse(
                    "image/gif",
                    "binary",
                    new MemoryStream(AdBlockService.TransparentGifBytes));
            }

            if (resourceType == FilterResourceType.Script)
            {
                var body = Encoding.UTF8.GetBytes(AdBlockService.GetBlockedScriptBody(requestUrl));
                return new WebResourceResponse(
                    "application/javascript",
                    "utf-8",
                    new MemoryStream(body));
            }

            return new WebResourceResponse("text/plain", "utf-8", new MemoryStream([]));
        }
    }

    private sealed class XerWebChromeClient : WebChromeClient
    {
        private readonly XerWebViewHandler _owner;
        private readonly string _tabId;

        public XerWebChromeClient(XerWebViewHandler owner, string tabId)
        {
            _owner = owner;
            _tabId = tabId;
        }

        public override void OnReceivedTitle(AWebView? view, string? title)
        {
            base.OnReceivedTitle(view, title);
            if (string.IsNullOrWhiteSpace(title))
                return;

            MainThread.BeginInvokeOnMainThread(() =>
            {
                var tab = _owner.FindTab(_tabId);
                if (tab != null && view?.Url == tab.Url)
                {
                    tab.Title = title;
                    if (_owner._boundState is { } state)
                    {
                        _ = state.UpdateVisitTitleAsync(_tabId, title);
                        state.SaveSessionQuietly();
                    }
                }
            });
        }

        public override void OnReceivedIcon(AWebView? view, Bitmap? icon)
        {
            base.OnReceivedIcon(view, icon);
            var state = _owner._boundState;
            if (state == null || icon == null || state.IsTabPrivate(_tabId) || !UrlPrivacyService.IsSafeHttpUrl(view?.Url)) return;
            var revision = state.Navigations.Revision(_tabId);
            var key = "icon:" + MobileHistoryRepository.Host(view!.Url!);
            try
            {
                var scaled = Bitmap.CreateScaledBitmap(icon, 32, 32, true);
                // CreateScaledBitmap may return the engine-owned original; always copy before background encoding.
                var copy = scaled.Copy(Bitmap.Config.Argb8888!, false);
                if (!ReferenceEquals(scaled, icon)) scaled.Dispose();
                if (copy == null) return;
                _ = Task.Run(() =>
                {
                    using (copy)
                    using (var stream = new MemoryStream())
                    {
                        if (!copy.Compress(Bitmap.CompressFormat.Png!, 100, stream)) return;
                        var bytes = stream.ToArray();
                        MainThread.BeginInvokeOnMainThread(() =>
                        {
                            if (_owner._boundState != state || state.FindTab(_tabId) == null || state.IsTabPrivate(_tabId) || state.Navigations.Revision(_tabId) != revision) return;
                            state.Previews.Begin(key, 0);
                            state.Previews.Put(key, 0, bytes, 32 * 32 * 4);
                        });
                    }
                });
            }
            catch (Exception) { /* No network favicon fallback. */ }
        }

        public override bool OnCreateWindow(AWebView? view, bool isDialog, bool isUserGesture, Message? resultMsg)
        {
            var state = _owner._boundState;
            if (state == null || resultMsg?.Obj is not AWebView.WebViewTransport transport)
                return false;

            MainThread.BeginInvokeOnMainThread(() =>
            {
                var newTab = state.OpenNewTab(isPrivate: state.IsTabPrivate(_tabId), activate: true);
                var childWebView = _owner.GetOrCreateWebView(newTab, registerEmpty: true);
                _owner.ShowOnlyTab(newTab.Id);
                transport.WebView = childWebView;
                resultMsg.SendToTarget();
            });
            return true;
        }

        public override void OnCloseWindow(AWebView? window)
        {
            base.OnCloseWindow(window);
            var state = _owner._boundState;
            if (state == null)
                return;

            MainThread.BeginInvokeOnMainThread(() => state.CloseTab(_tabId));
        }
    }

    private sealed class XerDownloadListener : Java.Lang.Object, IDownloadListener
    {
        private readonly XerWebViewHandler _owner;
        private readonly string _tabId;

        public XerDownloadListener(XerWebViewHandler owner, string tabId)
        {
            _owner = owner;
            _tabId = tabId;
        }

        public void OnDownloadStart(string? url, string? userAgent, string? contentDisposition, string? mimetype, long contentLength)
        {
            if (string.IsNullOrWhiteSpace(url) || !UrlPrivacyService.IsSafeHttpUrl(url))
                return;

            var fileName = URLUtil.GuessFileName(url, contentDisposition, mimetype) ?? "download";
            try
            {
                var dm = _owner.Context.GetSystemService(Context.DownloadService) as AndroidApp.DownloadManager;
                if (dm == null) throw new InvalidOperationException("Android downloads unavailable.");
                long downloadId;
                {
                    var req = new AndroidApp.DownloadManager.Request(AndroidUri.Parse(url));
                    req.SetMimeType(mimetype);
                    req.SetTitle(fileName);
                    req.SetNotificationVisibility(AndroidApp.DownloadVisibility.VisibleNotifyCompleted);
                    req.SetDestinationInExternalPublicDir(global::Android.OS.Environment.DirectoryDownloads, fileName);
                    downloadId = dm.Enqueue(req);
                }

                MainThread.BeginInvokeOnMainThread(() =>
                {
                    if (_owner._boundState is { } state)
                    {
                        var item = state.RecordDownload(fileName, url, $"Downloads/{fileName}", contentLength, DownloadState.InProgress);
                        Preferences.Default.Set("DownloadManager." + item.Id, downloadId);
                    }
                    _owner.VirtualView?.RaiseStatusToast($"Downloading {fileName}");
                });
            }
            catch
            {
                MainThread.BeginInvokeOnMainThread(() =>
                    _owner.VirtualView?.RaiseStatusToast($"Unable to download {fileName}"));
            }
        }
    }

    private sealed class XerZapperBridge : Java.Lang.Object
    {
        private readonly XerWebViewHandler _owner;
        private readonly string _tabId;

        public XerZapperBridge(XerWebViewHandler owner, string tabId)
        {
            _owner = owner;
            _tabId = tabId;
        }

        [JavascriptInterface]
        [global::Java.Interop.Export("onZapped")]
        public void OnZapped(string selector)
        {
            var state = _owner._boundState;
            if (state == null || string.IsNullOrWhiteSpace(selector))
                return;

            MainThread.BeginInvokeOnMainThread(() =>
            {
                var tab = _owner.FindTab(_tabId);
                if (tab == null)
                    return;

                var host = tab.DisplayHost;
                if (string.IsNullOrWhiteSpace(host))
                    return;

                var existing = state.Settings.HiddenSelectorsByHost.TryGetValue(host, out var list)
                    ? new List<string>(list)
                    : [];
                existing.Add(selector);
                var clean = ElementZapperService.SanitizeSelectors(existing);
                if (clean.Count > 0)
                {
                    state.Settings.HiddenSelectorsByHost[host] = clean;
                    state.SaveSettings();
                    _owner.VirtualView?.RaiseStatusToast("Element hidden for site");
                }
            });
        }
    }
}
