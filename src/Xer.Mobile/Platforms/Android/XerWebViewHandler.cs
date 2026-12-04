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

    public XerWebViewHandler() : base(Mapper)
    {
    }

    protected override FrameLayout CreatePlatformView()
    {
        var container = new FrameLayout(Context);
        container.SetBackgroundColor(global::Android.Graphics.Color.ParseColor("#0D1117"));
        return container;
    }

    protected override void DisconnectHandler(FrameLayout platformView)
    {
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
        _boundState = null;
    }

    private void OnSessionLayoutChanged() => MainThread.BeginInvokeOnMainThread(SyncActiveTabView);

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
            ShowOnlyTab(tabId);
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
                wv.StopLoading();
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

        var wv = GetOrCreateWebView(active);
        ShowOnlyTab(active.Id);

        if (!_tabUrls.TryGetValue(active.Id, out var loadedUrl) || string.IsNullOrEmpty(loadedUrl))
        {
            _tabUrls[active.Id] = active.Url;
            if (UrlPrivacyService.IsSafeHttpUrl(active.Url))
                wv.LoadUrl(active.Url);
        }
    }

    private void HideAllWebViews()
    {
        _visibleTabId = null;
        foreach (var wv in _webViews.Values)
            wv.Visibility = ViewStates.Gone;
    }

    private void ShowOnlyTab(string tabId)
    {
        _visibleTabId = tabId;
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
        if (!registerEmpty && !string.IsNullOrWhiteSpace(tab.Url))
            _tabUrls[tab.Id] = tab.Url;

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
                MainThread.BeginInvokeOnMainThread(() => state.RecordBlockedRequest(_tabId, blockKind));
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
            if (!string.IsNullOrWhiteSpace(url))
                _owner._tabUrls[_tabId] = url;

            MainThread.BeginInvokeOnMainThread(() =>
            {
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
            if (!string.IsNullOrWhiteSpace(url))
                _owner._tabUrls[_tabId] = url;

            MainThread.BeginInvokeOnMainThread(() =>
            {
                var state = _owner._boundState;
                var tab = _owner.FindTab(_tabId);
                if (state == null || tab == null || view == null)
                    return;

                var pageUrl = !string.IsNullOrWhiteSpace(url) ? url : tab.Url;
                tab.Url = pageUrl;
                if (!string.IsNullOrWhiteSpace(view.Title))
                    tab.Title = view.Title!;
                tab.IsLoading = false;
                tab.CanGoBack = view.CanGoBack();
                tab.CanGoForward = view.CanGoForward();

                state.RecordVisit(_tabId, tab.Title, pageUrl);
                InjectPageProtections(view, state, tab, pageUrl);
            });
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
                if (tab != null)
                    tab.Title = title;
            });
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
                if (dm != null)
                {
                    var req = new AndroidApp.DownloadManager.Request(AndroidUri.Parse(url));
                    req.SetMimeType(mimetype);
                    req.SetTitle(fileName);
                    req.SetNotificationVisibility(AndroidApp.DownloadVisibility.VisibleNotifyCompleted);
                    req.SetDestinationInExternalPublicDir(global::Android.OS.Environment.DirectoryDownloads, fileName);
                    dm.Enqueue(req);
                }

                MainThread.BeginInvokeOnMainThread(() =>
                {
                    _owner._boundState?.RecordDownload(fileName, url, $"Downloads/{fileName}", contentLength, DownloadState.Completed);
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
