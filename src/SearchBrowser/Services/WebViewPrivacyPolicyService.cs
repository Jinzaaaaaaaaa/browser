using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using SearchBrowser.Models;
using SearchBrowser.Views;

namespace SearchBrowser.Services;

/// <summary>
/// Shared navigation and request privacy policies for every app-owned WebView.
/// </summary>
public static class WebViewPrivacyPolicyService
{
    private static readonly ConditionalWeakTable<CoreWebView2Profile, Lazy<Task>> LegacyPermissionCleanup = new();

    public static bool IsSafeHttpUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
        !string.IsNullOrEmpty(uri.Host) &&
        string.IsNullOrEmpty(uri.UserInfo);

    public static bool IsSafePopupUrl(string? value) =>
        value != null && value.Length <= 8192 &&
        (value.Length == 0 || value.Equals("about:blank", StringComparison.OrdinalIgnoreCase) || IsSafeHttpUrl(value));

    public static bool IsSafeTopLevelNavigationUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 8192)
            return false;

        var url = value.Trim();
        if (url.Equals("search://newtab", StringComparison.OrdinalIgnoreCase))
            return true;
        if (url.StartsWith("search://", StringComparison.OrdinalIgnoreCase))
            return false;
        if (url.StartsWith("view-source:", StringComparison.OrdinalIgnoreCase))
            return IsSafeTopLevelNavigationUrl(url["view-source:".Length..]);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;

        if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            return !string.IsNullOrEmpty(uri.Host) && string.IsNullOrEmpty(uri.UserInfo);
        if (uri.Scheme == Uri.UriSchemeFile)
            return string.IsNullOrEmpty(uri.UserInfo);
        return uri.Scheme.Equals("about", StringComparison.OrdinalIgnoreCase) &&
               url.Equals("about:blank", StringComparison.OrdinalIgnoreCase);
    }

    public static Task ClearLegacyProfilePermissionsOnceAsync(CoreWebView2Profile profile)
    {
        if (profile.IsInPrivateModeEnabled)
            return Task.CompletedTask;

        return LegacyPermissionCleanup.GetValue(
            profile,
            current => new Lazy<Task>(() => ClearLegacyProfilePermissionsAsync(current))).Value;
    }

    private static async Task ClearLegacyProfilePermissionsAsync(CoreWebView2Profile profile)
    {
        var savedSettings = await profile.GetNonDefaultPermissionSettingsAsync();
        foreach (var setting in savedSettings)
        {
            await profile.SetPermissionStateAsync(
                setting.PermissionKind,
                setting.PermissionOrigin,
                CoreWebView2PermissionState.Default);
        }
    }

    public static string CleanNavigationUrl(
        string url,
        AppSettings settings,
        out bool wasModified,
        out bool upgradedToHttps) =>
        UrlPrivacyService.CleanUrl(url, settings, out wasModified, out upgradedToHttps);

    public static void ApplyPrivacyHeaders(
        CoreWebView2WebResourceRequest request,
        AppSettings settings,
        string? currentDocumentUrl,
        Uri? parsedRequestUri = null,
        bool preserveReferer = false)
    {
        if (!settings.SendGlobalPrivacyControl && !settings.SendDoNotTrack && (!settings.StripCrossSiteReferer || preserveReferer))
            return;

        var requestUri = parsedRequestUri;
        if (requestUri == null && !Uri.TryCreate(request.Uri, UriKind.Absolute, out requestUri))
            return;

        if (requestUri.Scheme != Uri.UriSchemeHttp && requestUri.Scheme != Uri.UriSchemeHttps)
            return;

        if (settings.SendGlobalPrivacyControl)
            request.Headers.SetHeader("Sec-GPC", "1");

        if (settings.SendDoNotTrack)
            request.Headers.SetHeader("DNT", "1");

        if (!preserveReferer && settings.StripCrossSiteReferer && request.Headers.Contains("Referer"))
        {
            var referer = request.Headers.GetHeader("Referer");
            var pageHost = Uri.TryCreate(currentDocumentUrl, UriKind.Absolute, out var pageUri)
                ? pageUri.Host
                : null;
            var originReferer = PrivacyHeaderService.TrimCrossSiteRefererToOrigin(requestUri, referer, pageHost);
            if (!string.IsNullOrEmpty(originReferer))
                request.Headers.SetHeader("Referer", originReferer);
        }
    }

    public static FilterResourceType MapResourceContext(CoreWebView2WebResourceContext context) => context switch
    {
        CoreWebView2WebResourceContext.Document => FilterResourceType.Document,
        CoreWebView2WebResourceContext.Script => FilterResourceType.Script,
        CoreWebView2WebResourceContext.Image => FilterResourceType.Image,
        CoreWebView2WebResourceContext.Stylesheet => FilterResourceType.Stylesheet,
        CoreWebView2WebResourceContext.XmlHttpRequest => FilterResourceType.XmlHttpRequest,
        CoreWebView2WebResourceContext.Fetch => FilterResourceType.Fetch,
        CoreWebView2WebResourceContext.Media => FilterResourceType.Media,
        CoreWebView2WebResourceContext.Font => FilterResourceType.Font,
        CoreWebView2WebResourceContext.Ping => FilterResourceType.Ping,
        CoreWebView2WebResourceContext.Websocket => FilterResourceType.WebSocket,
        _ => FilterResourceType.Other
    };

    public static string? TryCleanMainDocumentRequestUrl(
        CoreWebView2WebResourceRequestedEventArgs e,
        AppSettings settings,
        out bool upgradedToHttps,
        string? bypassHttpsOnceUrl = null)
    {
        upgradedToHttps = false;
        var originalUrl = e.Request.Uri;
        if (string.IsNullOrEmpty(originalUrl) ||
            (!string.IsNullOrEmpty(bypassHttpsOnceUrl) &&
             string.Equals(originalUrl, bypassHttpsOnceUrl, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var cleanedUrl = CleanNavigationUrl(originalUrl, settings, out bool modified, out upgradedToHttps);
        if (!modified || string.Equals(cleanedUrl, originalUrl, StringComparison.Ordinal))
            return null;

        e.Request.Uri = cleanedUrl;
        return cleanedUrl;
    }

    public static bool ApplyFilterRequest(
        CoreWebView2 core,
        CoreWebView2WebResourceRequestedEventArgs e,
        AdBlockService adBlock,
        AppSettings settings,
        string? pageHost,
        out string blockSource,
        bool? isMainDocumentOverride = null) =>
        ApplyFilterRequest(
            core,
            e,
            adBlock,
            settings,
            pageHost,
            out blockSource,
            out _,
            out _,
            out _,
            isMainDocumentOverride);

    internal static bool ApplyFilterRequest(
        CoreWebView2 core,
        CoreWebView2WebResourceRequestedEventArgs e,
        AdBlockService adBlock,
        AppSettings settings,
        string? pageHost,
        out string blockSource,
        out FilterBlockKind blockKind,
        out EffectiveShieldPolicy policy,
        bool? isMainDocumentOverride = null) =>
        ApplyFilterRequest(
            core,
            e,
            adBlock,
            settings,
            pageHost,
            out blockSource,
            out blockKind,
            out policy,
            out _,
            isMainDocumentOverride);

    internal static bool ApplyFilterRequest(
        CoreWebView2 core,
        CoreWebView2WebResourceRequestedEventArgs e,
        AdBlockService adBlock,
        AppSettings settings,
        string? pageHost,
        out string blockSource,
        out FilterBlockKind blockKind,
        out EffectiveShieldPolicy policy,
        out string decisionReason,
        bool? isMainDocumentOverride = null)
    {
        blockSource = string.Empty;
        blockKind = FilterBlockKind.None;
        policy = ShieldPolicyResolver.ResolveForPage(settings, pageHost);
        decisionReason = "invalid-uri";
        if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var parsedRequestUri))
            return false;

        bool isMainDocument = isMainDocumentOverride ?? IsMainFrameDocument(e, core.Source);
        var resourceType = MapRequestedResourceContext(e, isMainDocument);

        string? effectivePageHost = pageHost;
        string? effectiveSourceUrl = isMainDocument ? e.Request.Uri : core.Source;
        if (string.IsNullOrWhiteSpace(effectivePageHost) &&
            !isMainDocument &&
            resourceType != FilterResourceType.Subdocument &&
            e.Request.Headers.Contains("Referer") &&
            Uri.TryCreate(e.Request.Headers.GetHeader("Referer"), UriKind.Absolute, out var refUri) &&
            (refUri.Scheme == Uri.UriSchemeHttp || refUri.Scheme == Uri.UriSchemeHttps))
        {
            effectivePageHost = refUri.Host;
            effectiveSourceUrl = refUri.GetLeftPart(UriPartial.Authority) + "/";
        }

        policy = ShieldPolicyResolver.Resolve(settings, effectivePageHost, parsedRequestUri, resourceType, isMainDocument);

        bool blockPing = e.ResourceContext == CoreWebView2WebResourceContext.Ping &&
                         policy.EnableTrackerBlocking &&
                         !policy.AllowEssentialCompatibilityResource &&
                         !AdBlockService.IsAllowlisted(effectivePageHost, settings.AdBlockAllowlist);
        NativeNetworkMatch? nativeMatch = null;
        bool blocked;
        if (blockPing)
        {
            blockSource = "tracker-ping";
            blockKind = FilterBlockKind.Tracker;
            decisionReason = "tracker-ping";
            blocked = true;
        }
        else
        {
            blocked = adBlock.ShouldBlock(
                e.Request.Uri,
                effectivePageHost,
                isMainDocument,
                settings,
                resourceType,
                effectiveSourceUrl,
                e.Request.Method,
                out blockSource,
                out nativeMatch,
                out blockKind,
                out decisionReason,
                parsedRequestUri,
                policy);
        }

        if (blocked)
        {
            e.Response = nativeMatch?.ShouldBlock == true &&
                         !string.IsNullOrWhiteSpace(nativeMatch.Redirect) &&
                         TryCreateRedirectResponse(core.Environment, nativeMatch.Redirect!, out var redirected)
                ? redirected
                : CreateBlockedResponse(core.Environment, e.ResourceContext, e.Request.Uri);
            return true;
        }

        if (!string.IsNullOrWhiteSpace(nativeMatch?.RewrittenUrl) &&
            IsSafeHttpUrl(nativeMatch.RewrittenUrl))
        {
            e.Request.Uri = nativeMatch.RewrittenUrl;
            Uri.TryCreate(nativeMatch.RewrittenUrl, UriKind.Absolute, out parsedRequestUri);
            decisionReason = "filter-list-rewrite";
        }

        ApplyPrivacyHeaders(
            e.Request,
            settings,
            isMainDocument ? e.Request.Uri : core.Source,
            parsedRequestUri,
            preserveReferer: policy.PreserveReferer);
        return false;
    }

    public static void RespondToGenericCosmeticRequest(
        CoreWebView2 core,
        CoreWebView2WebMessageReceivedEventArgs e,
        JsonElement root,
        FilterListService filterLists,
        AppSettings settings)
    {
        if (!IsSafeHttpUrl(core.Source) ||
            !ShieldPolicyResolver.ResolveForPage(settings, core.Source).EnableGenericCosmeticObserver)
        {
            return;
        }

        var messageOrigin = PermissionService.NormalizeOrigin(e.Source);
        var currentOrigin = PermissionService.NormalizeOrigin(core.Source);
        if (messageOrigin == null || !string.Equals(messageOrigin, currentOrigin, StringComparison.OrdinalIgnoreCase) ||
            !root.TryGetProperty("requestId", out var requestIdValue) ||
            requestIdValue.ValueKind != JsonValueKind.String)
        {
            return;
        }

        var requestId = requestIdValue.GetString();
        if (string.IsNullOrWhiteSpace(requestId) || requestId.Length > 32)
            return;

        var classes = ReadCosmeticValues(root, "classes");
        var ids = ReadCosmeticValues(root, "ids");
        if (classes.Length == 0 && ids.Length == 0)
            return;

        var resources = filterLists.GetCosmeticResources(core.Source, classes, ids);
        var selectors = resources?.GenericSelectors
            .Where(FilterListService.IsSafeNativeCosmeticSelector)
            .Distinct(StringComparer.Ordinal)
            .ToArray() ?? [];
        core.PostWebMessageAsJson(JsonSerializer.Serialize(new
        {
            type = "adblock-generic-response",
            requestId,
            url = core.Source,
            selectors
        }));
    }

    public static void HandleGenericCosmeticWebMessage(
        CoreWebView2 core,
        CoreWebView2WebMessageReceivedEventArgs e,
        FilterListService filterLists,
        AppSettings settings,
        Action<string, Exception>? logError = null)
    {
        try
        {
            using var document = JsonDocument.Parse(e.WebMessageAsJson);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("type", out var type) &&
                string.Equals(type.GetString(), "adblock-generic", StringComparison.Ordinal))
            {
                RespondToGenericCosmeticRequest(core, e, root, filterLists, settings);
            }
        }
        catch (Exception ex)
        {
            logError?.Invoke("HandleGenericCosmeticMessage", ex);
        }
    }

    public static async Task EnsureInitializedWithSpaceEnvironmentAsync(
        WebView2 webView,
        WebViewEnvironmentManager envManager,
        Space space,
        bool isPrivate)
    {
        if (isPrivate)
        {
            var env = await envManager.GetPrivateEnvironmentAsync(space.ProxyServer);
            var opts = env.CreateCoreWebView2ControllerOptions();
            opts.IsInPrivateModeEnabled = true;
            await webView.EnsureCoreWebView2Async(env, opts);
        }
        else
        {
            var env = await envManager.GetEnvironmentAsync(space);
            await webView.EnsureCoreWebView2Async(env);
        }
    }

    public static async Task ApplyCorePrivacyAndAdBlockBootstrapAsync(
        CoreWebView2 core,
        WebViewEnvironmentManager envManager,
        AppSettings settings,
        bool isPrivate,
        bool isDarkTheme)
    {
        if (!isPrivate)
        {
            await ClearLegacyProfilePermissionsOnceAsync(core.Profile);
            envManager.RegisterProfile(core.Profile);
        }

        core.Settings.IsPasswordAutosaveEnabled = !isPrivate && settings.PasswordAutosaveEnabled;
        core.Settings.IsGeneralAutofillEnabled = !isPrivate && settings.GeneralAutofillEnabled;
        core.Profile.PreferredColorScheme = isDarkTheme
            ? CoreWebView2PreferredColorScheme.Dark
            : CoreWebView2PreferredColorScheme.Light;
        core.Profile.PreferredTrackingPreventionLevel =
            PrivacyHeaderService.ParseTrackingPreventionLevel(settings.TrackingPreventionLevel);

        await core.AddScriptToExecuteOnDocumentCreatedAsync(
            PrivacyHeaderService.BuildGpcScript(settings.SendGlobalPrivacyControl));
        var proceduralRuntime = AdBlockPageScriptService.BuildProceduralRuntimeScript();
        if (!string.IsNullOrWhiteSpace(proceduralRuntime))
            await core.AddScriptToExecuteOnDocumentCreatedAsync(proceduralRuntime);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(
            AdBlockPageScriptService.BuildGenericCosmeticBootstrapScript());
    }

    public static string BuildSpellCheckScript(bool enabled)
    {
        var flag = enabled ? "true" : "false";
        return $$"""
            (() => {
                const selector = 'input, textarea, [contenteditable], [spellcheck], [role="textbox"]';
                window.__searchSpellChecking = {{flag}};

                const isEditableTarget = (el) => {
                    if (!el || el.nodeType !== 1) return false;
                    const tag = el.tagName;
                    return tag === 'INPUT' ||
                        tag === 'TEXTAREA' ||
                        el.hasAttribute('contenteditable') ||
                        el.hasAttribute('spellcheck') ||
                        el.getAttribute('role') === 'textbox';
                };
                const applyToEl = (el, on) => {
                    if (!el || el.nodeType !== 1) return;
                    try {
                        if (!on) {
                            if (el instanceof HTMLElement && el.spellcheck) el.spellcheck = false;
                            if (el.getAttribute('spellcheck') !== 'false') el.setAttribute('spellcheck', 'false');
                        } else {
                            if (el.getAttribute('spellcheck') === 'false') el.removeAttribute('spellcheck');
                            if (el instanceof HTMLElement && !el.hasAttribute('spellcheck')) {
                                el.spellcheck = true;
                            }
                        }
                    } catch {}
                };
                const enforceAncestors = (target) => {
                    let cur = target && target.nodeType === 1 ? target : target?.parentElement;
                    while (cur && cur.nodeType === 1) {
                        if (cur === document.documentElement || isEditableTarget(cur)) {
                            applyToEl(cur, false);
                        }
                        cur = cur.parentElement;
                    }
                };
                const applyTree = () => {
                    const on = window.__searchSpellChecking !== false;
                    const root = document.documentElement;
                    if (root) {
                        if (!on) {
                            if (root.spellcheck) root.spellcheck = false;
                            if (root.getAttribute('spellcheck') !== 'false') root.setAttribute('spellcheck', 'false');
                        } else {
                            if (root.getAttribute('spellcheck') === 'false') root.removeAttribute('spellcheck');
                            root.spellcheck = true;
                        }
                    }
                    try {
                        const list = document.querySelectorAll(selector);
                        for (let i = 0; i < list.length; i++) applyToEl(list[i], on);
                    } catch {}
                };
                window.__searchApplySpellCheck = (on) => {
                    window.__searchSpellChecking = !!on;
                    applyTree();
                };
                if (!window.__searchSpellCheckInstalled) {
                    window.__searchSpellCheckInstalled = true;
                    const handleFocusOrInput = (e) => {
                        if (window.__searchSpellChecking !== false || !e.target) return;
                        enforceAncestors(e.target);
                    };
                    document.addEventListener('focusin', handleFocusOrInput, true);
                    document.addEventListener('input', handleFocusOrInput, true);
                    if (document.readyState === 'loading') {
                        document.addEventListener('DOMContentLoaded', applyTree, { once: true });
                    }
                }
                applyTree();
            })();
            """;
    }

    public static void AttachNativeDialogHandlers(
        CoreWebView2 core,
        Dispatcher dispatcher,
        Func<Window?> ownerProvider,
        Func<bool>? isDisposed = null)
    {
        core.Settings.IsBuiltInErrorPageEnabled = false;
        core.Settings.AreDefaultScriptDialogsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;

        core.ScriptDialogOpening += (_, e) =>
        {
            if (isDisposed?.Invoke() == true)
                return;
            var deferral = e.GetDeferral();
            dispatcher.BeginInvoke(() =>
            {
                try
                {
                    if (isDisposed?.Invoke() == true)
                        return;
                    var owner = ownerProvider();
                    var host = SearchEngineService.GetDisplayHost(e.Uri);
                    switch (e.Kind)
                    {
                        case CoreWebView2ScriptDialogKind.Alert:
                            SearchDialogWindow.ShowNotice(owner, $"{host} says", e.Message, eyebrow: "PAGE ALERT", origin: host);
                            break;
                        case CoreWebView2ScriptDialogKind.Confirm:
                            if (SearchDialogWindow.Confirm(owner, $"Confirm on {host}", e.Message, confirmLabel: "OK", cancelLabel: "Cancel", eyebrow: "PAGE CONFIRMATION", origin: host))
                                e.Accept();
                            break;
                        case CoreWebView2ScriptDialogKind.Prompt:
                            var (accepted, text) = SearchDialogWindow.PromptInput(owner, $"Prompt from {host}", e.Message, e.DefaultText ?? string.Empty, eyebrow: "PAGE PROMPT", origin: host);
                            if (accepted)
                            {
                                e.ResultText = text;
                                e.Accept();
                            }
                            break;
                        case CoreWebView2ScriptDialogKind.Beforeunload:
                            if (SearchDialogWindow.Confirm(owner, "Leave this page?", "Changes you made may not be saved.", confirmLabel: "Leave", cancelLabel: "Stay", eyebrow: "LEAVE SITE", isWarning: true, origin: host))
                                e.Accept();
                            break;
                    }
                }
                finally
                {
                    deferral.Complete();
                }
            });
        };

        core.BasicAuthenticationRequested += (_, e) =>
        {
            if (isDisposed?.Invoke() == true)
                return;
            var deferral = e.GetDeferral();
            dispatcher.BeginInvoke(() =>
            {
                try
                {
                    if (isDisposed?.Invoke() == true)
                    {
                        e.Cancel = true;
                        return;
                    }
                    var host = SearchEngineService.GetDisplayHost(e.Uri);
                    var (accepted, user, pass) = SearchDialogWindow.PromptBasicAuth(ownerProvider(), host, e.Challenge);
                    if (accepted)
                    {
                        e.Response.UserName = user;
                        e.Response.Password = pass;
                    }
                    else
                    {
                        e.Cancel = true;
                    }
                }
                finally
                {
                    deferral.Complete();
                }
            });
        };

        core.ClientCertificateRequested += (_, e) =>
        {
            if (isDisposed?.Invoke() == true)
                return;
            var deferral = e.GetDeferral();
            dispatcher.BeginInvoke(() =>
            {
                try
                {
                    e.Handled = true;
                    if (isDisposed?.Invoke() == true)
                    {
                        e.Cancel = true;
                        return;
                    }
                    var (accepted, selected) = SearchDialogWindow.SelectClientCertificate(
                        ownerProvider(),
                        e.Host,
                        e.MutuallyTrustedCertificates);
                    if (accepted)
                        e.SelectedCertificate = selected;
                    else
                        e.Cancel = true;
                }
                finally
                {
                    deferral.Complete();
                }
            });
        };
    }

    public static async Task<AuxiliaryWebViewSession> AttachAuxiliarySessionAsync(
        CoreWebView2 core,
        App app,
        Space space,
        bool isPrivate,
        Func<bool> isClosed,
        string logPrefix)
    {
        var session = new AuxiliaryWebViewSession(core, app, space, isPrivate, isClosed, logPrefix);
        await session.AttachAsync();
        return session;
    }

    public sealed class AuxiliaryWebViewSession : IDisposable
    {
        private readonly CoreWebView2 _core;
        private readonly App _app;
        private readonly Space _space;
        private readonly bool _isPrivate;
        private readonly Func<bool> _isClosed;
        private readonly string _logPrefix;
        private string? _pendingNavigationUrl;
        private bool _hasPendingTopLevelNavigation;
        private string? _currentDocumentHost;
        private string? _initialCosmeticUrl;
        private string? _initialCosmeticScriptId;
        private CspRuleInterceptor? _cspRuleInterceptor;

        internal AuxiliaryWebViewSession(
            CoreWebView2 core,
            App app,
            Space space,
            bool isPrivate,
            Func<bool> isClosed,
            string logPrefix)
        {
            _core = core;
            _app = app;
            _space = space;
            _isPrivate = isPrivate;
            _isClosed = isClosed;
            _logPrefix = logPrefix;
        }

        internal async Task AttachAsync()
        {
            await _core.AddScriptToExecuteOnDocumentCreatedAsync(
                BuildSpellCheckScript(_app.Settings.SpellCheckingEnabled));

            AttachNativeDialogHandlers(
                _core,
                Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher,
                () => Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w.IsVisible)
                      ?? Application.Current?.MainWindow,
                _isClosed);

            _core.PermissionRequested += (_, e) =>
            {
                e.SavesInProfile = false;
                var decision = _isPrivate ? null : PermissionService.GetDecision(
                    e.Uri, e.PermissionKind.ToString(), _app.Settings, _space.Id);
                e.State = decision == "Allow"
                    ? CoreWebView2PermissionState.Allow
                    : CoreWebView2PermissionState.Deny;
                e.Handled = true;
            };

            _core.ScreenCaptureStarting += (_, e) =>
            {
                e.Cancel = true;
            };

            _core.AddWebResourceRequestedFilter(
                "*",
                CoreWebView2WebResourceContext.All,
                CoreWebView2WebResourceRequestSourceKinds.Document);
            _core.WebResourceRequested += (_, e) =>
            {
                bool isMainDocument = IsMainFrameDocument(
                    e, _core.Source, _pendingNavigationUrl, _hasPendingTopLevelNavigation);
                if (isMainDocument)
                {
                    var cleanedUrl = TryCleanMainDocumentRequestUrl(e, _app.Settings, out bool _);
                    if (cleanedUrl != null)
                        _pendingNavigationUrl = cleanedUrl;

                    if (Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var reqUri))
                        _currentDocumentHost = reqUri.Host;
                }

                var host = !string.IsNullOrEmpty(_currentDocumentHost)
                    ? _currentDocumentHost
                    : (Uri.TryCreate(_core.Source, UriKind.Absolute, out var u) ? u.Host : null);

                ApplyFilterRequest(_core, e, _app.AdBlock, _app.Settings, host, out string _, isMainDocument);

                if (isMainDocument)
                {
                    _pendingNavigationUrl = e.Request.Uri;
                    if (Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var updatedUri))
                        _currentDocumentHost = updatedUri.Host;
                }
            };

            _core.WebMessageReceived += (_, e) => HandleGenericCosmeticWebMessage(
                _core, e, _app.FilterLists, _app.Settings, _app.Storage.LogError);

            _core.DOMContentLoaded += (_, _) =>
            {
                _hasPendingTopLevelNavigation = false;
                ApplyNativeCosmeticsAfterLoad();
            };

            _core.NavigationStarting += (_, e) =>
            {
                if (!IsSafeHttpUrl(e.Uri))
                {
                    e.Cancel = true;
                    return;
                }

                _pendingNavigationUrl = e.Uri;
                _hasPendingTopLevelNavigation = true;
                if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var navUri))
                    _currentDocumentHost = navUri.Host;
            };

            _core.SourceChanged += (_, _) =>
            {
                if (Uri.TryCreate(_core.Source, UriKind.Absolute, out var srcUri))
                    _currentDocumentHost = srcUri.Host;
            };

            _core.NavigationCompleted += (_, _) =>
            {
                _pendingNavigationUrl = null;
                _hasPendingTopLevelNavigation = false;
            };

            _core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                if (e.IsUserInitiated && IsSafeHttpUrl(e.Uri))
                    _core.Navigate(e.Uri);
            };

            if ((_app.Settings.AdBlockEnabled || _app.Settings.TrackerBlockEnabled) &&
                _app.FilterLists.IsNativeEngineAvailable)
            {
                _cspRuleInterceptor = await CspRuleInterceptor.TryEnableAsync(
                    _core, _app.FilterLists, () => _app.Settings, _app.Storage.LogError);
            }
        }

        public async Task NavigateInitialAsync(string cleanedUrl)
        {
            if (Uri.TryCreate(cleanedUrl, UriKind.Absolute, out var uri))
                _currentDocumentHost = uri.Host;
            _pendingNavigationUrl = cleanedUrl;
            _hasPendingTopLevelNavigation = true;

            await AddNativeCosmeticsBeforeNavigateAsync(cleanedUrl);
            _core.Navigate(cleanedUrl);
        }

        private async Task AddNativeCosmeticsBeforeNavigateAsync(string url)
        {
            var policy = ShieldPolicyResolver.ResolveForPage(_app.Settings, url);
            if (!policy.EnableCosmeticHiding || !Uri.TryCreate(url, UriKind.Absolute, out _))
            {
                return;
            }

            try
            {
                var resources = _app.FilterLists.GetCosmeticResources(url);
                if (resources == null || (resources.HideSelectors.Length == 0 &&
                                          resources.ProceduralActions.Length == 0 &&
                                          string.IsNullOrWhiteSpace(resources.InjectedScript)))
                    return;

                if (!string.IsNullOrEmpty(_initialCosmeticScriptId))
                {
                    try { _core.RemoveScriptToExecuteOnDocumentCreated(_initialCosmeticScriptId); } catch { }
                    _initialCosmeticScriptId = null;
                }

                _initialCosmeticScriptId = await _core.AddScriptToExecuteOnDocumentCreatedAsync(
                    AdBlockPageScriptService.BuildDocumentStartRulesScript(url, resources, policy.EnableDestructiveDomRemoval));
                _initialCosmeticUrl = url;
            }
            catch (Exception ex)
            {
                _app.Storage.LogError($"{_logPrefix}NativeCosmetics", ex);
            }
        }

        private async void ApplyNativeCosmeticsAfterLoad()
        {
            if (_isClosed())
                return;

            var policy = IsSafeHttpUrl(_core.Source)
                ? ShieldPolicyResolver.ResolveForPage(_app.Settings, _core.Source)
                : null;
            bool hideAds = policy?.EnableCosmeticHiding == true;
            try
            {
                if (hideAds && !string.Equals(_core.Source, _initialCosmeticUrl, StringComparison.OrdinalIgnoreCase))
                {
                    var resources = _app.FilterLists.GetCosmeticResources(_core.Source);
                    if (resources != null)
                    {
                        await _core.ExecuteScriptAsync(
                            AdBlockPageScriptService.BuildDocumentStartRulesScript(_core.Source, resources, policy!.EnableDestructiveDomRemoval));
                    }
                }

                _core.PostWebMessageAsJson(AdBlockPageScriptService.BuildGenericCosmeticModeMessage(
                    policy?.EnableGenericCosmeticObserver == true));
            }
            catch (Exception ex)
            {
                _app.Storage.LogError($"{_logPrefix}NativeCosmeticsAfterLoad", ex);
            }
        }

        public void Dispose()
        {
            if (!string.IsNullOrEmpty(_initialCosmeticScriptId))
            {
                try { _core.RemoveScriptToExecuteOnDocumentCreated(_initialCosmeticScriptId); } catch { }
                _initialCosmeticScriptId = null;
            }
            _cspRuleInterceptor?.Dispose();
            _cspRuleInterceptor = null;
        }
    }

    public static bool IsMainFrameDocument(
        CoreWebView2WebResourceRequestedEventArgs e,
        string? currentUrl,
        string? pendingDocumentUrl = null,
        bool hasPendingTopLevelNavigation = false)
    {
        if (e.ResourceContext != CoreWebView2WebResourceContext.Document)
            return false;

        if (e.Request.Headers.Contains("Sec-Fetch-Dest"))
            return string.Equals(e.Request.Headers.GetHeader("Sec-Fetch-Dest"), "document", StringComparison.OrdinalIgnoreCase);

        if (hasPendingTopLevelNavigation)
        {
            return !string.IsNullOrEmpty(pendingDocumentUrl) &&
                   string.Equals(e.Request.Uri, pendingDocumentUrl, StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(e.Request.Uri, currentUrl, StringComparison.OrdinalIgnoreCase);
    }

    internal static FilterResourceType MapRequestedResourceContext(
        CoreWebView2WebResourceRequestedEventArgs e,
        bool isMainDocument)
    {
        if (e.ResourceContext == CoreWebView2WebResourceContext.Document && !isMainDocument)
            return FilterResourceType.Subdocument;

        return MapResourceContext(e.ResourceContext);
    }

    private static bool TryCreateRedirectResponse(
        CoreWebView2Environment environment,
        string dataUrl,
        out CoreWebView2WebResourceResponse response)
    {
        response = null!;
        if (dataUrl.Length > 32 * 1024 * 1024 || !dataUrl.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return false;

        int comma = dataUrl.IndexOf(',');
        if (comma < 5)
            return false;

        var metadata = dataUrl[5..comma];
        bool isBase64 = metadata.EndsWith(";base64", StringComparison.OrdinalIgnoreCase);
        var mimeType = (isBase64 ? metadata[..^7] : metadata).Trim();
        if (mimeType.Length == 0)
            mimeType = "text/plain;charset=US-ASCII";
        if (mimeType.Any(char.IsControl) || mimeType.Contains('\r') || mimeType.Contains('\n'))
            return false;

        try
        {
            var payload = dataUrl[(comma + 1)..];
            var bytes = isBase64
                ? Convert.FromBase64String(payload)
                : Encoding.UTF8.GetBytes(Uri.UnescapeDataString(payload));
            if (bytes.Length > 16 * 1024 * 1024)
                return false;

            response = environment.CreateWebResourceResponse(
                new MemoryStream(bytes, writable: false),
                200,
                "OK",
                $"Content-Type: {mimeType}\r\nAccess-Control-Allow-Origin: *");
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string[] ReadCosmeticValues(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var values) || values.ValueKind != JsonValueKind.Array)
            return [];

        var result = new List<string>(Math.Min(values.GetArrayLength(), 128));
        foreach (var value in values.EnumerateArray())
        {
            if (result.Count >= 128)
                break;
            if (value.ValueKind != JsonValueKind.String)
                continue;

            var text = value.GetString();
            if (!string.IsNullOrEmpty(text) && text.Length <= 4096 && !text.Any(char.IsControl))
                result.Add(text);
        }
        return result.ToArray();
    }

    public static CoreWebView2WebResourceResponse CreateBlockedResponse(
        CoreWebView2Environment environment,
        CoreWebView2WebResourceContext context,
        string? requestUri) => context switch
    {
        CoreWebView2WebResourceContext.Image => environment.CreateWebResourceResponse(
            new MemoryStream(AdBlockService.TransparentGifBytes, writable: false),
            200,
            "OK",
            "Content-Type: image/gif"),
        CoreWebView2WebResourceContext.Script => environment.CreateWebResourceResponse(
            new MemoryStream(Encoding.UTF8.GetBytes(AdBlockService.GetBlockedScriptBody(requestUri)), writable: false),
            200,
            "OK",
            "Content-Type: application/javascript; charset=utf-8"),
        CoreWebView2WebResourceContext.Stylesheet => environment.CreateWebResourceResponse(
            Stream.Null,
            200,
            "OK",
            "Content-Type: text/css"),
        CoreWebView2WebResourceContext.Document => environment.CreateWebResourceResponse(
            Stream.Null,
            200,
            "OK",
            "Content-Type: text/html"),
        CoreWebView2WebResourceContext.XmlHttpRequest or CoreWebView2WebResourceContext.Fetch => environment.CreateWebResourceResponse(
            new MemoryStream(Encoding.UTF8.GetBytes("{}"), writable: false),
            200,
            "OK",
            "Content-Type: application/json; charset=utf-8"),
        _ when !string.IsNullOrEmpty(requestUri) && requestUri.Contains("/youtubei/v1/", StringComparison.OrdinalIgnoreCase) => environment.CreateWebResourceResponse(
            new MemoryStream(Encoding.UTF8.GetBytes("{}"), writable: false),
            200,
            "OK",
            "Content-Type: application/json; charset=utf-8"),
        _ => environment.CreateWebResourceResponse(null, 204, "No Content", string.Empty)
    };
}
