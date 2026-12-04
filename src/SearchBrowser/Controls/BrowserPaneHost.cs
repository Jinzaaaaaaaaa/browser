using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using SearchBrowser.Helpers;
using SearchBrowser.Models;
using SearchBrowser.Services;

namespace SearchBrowser.Controls;

/// <summary>
/// Hosts a single tab's instant NewTabView and lazy-initialized WebView2 control.
/// </summary>
public sealed class BrowserPaneHost : Grid, IDisposable
{
    public void SetUpdateActionStatus(string status) => _newTabView.SetUpdateActionStatus(status);
    private readonly App _app;
    private Space _space;
    private readonly bool _isPrivate;
    private readonly NewTabView _newTabView;
    private readonly NavigationErrorView _errorView;
    private readonly Grid _contentHost;
    private readonly Border _splitHeader;
    private readonly Border _focusBar;
    private readonly TextBlock _splitHostText;
    private readonly TextBlock _splitTitleText;

    private WebView2? _webView;
    private Task<bool>? _initTask;
    private string? _pendingUrl;
    private string? _currentDocumentHost;
    private string? _pendingHttpsFallbackUrl;
    private string? _upgradedFromNavigateTarget;
    private string? _bypassHttpsOnceUrl;
    private bool _bypassHttpsForPendingNavigate;
    private ulong? _bypassHttpsNavigationId;
    private string? _autoFallbackDownloadUrl;
    private string? _pendingDownloadHintUrl;
    private DateTime _pendingDownloadHintExpiresUtc;
    private string? _lastNavigatedUrl;
    private string? _activeErrorUrl;
    private bool _hasActiveError;
    private bool _activeErrorUsedHttpBypass;
    private readonly DownloadNavigationTracker _downloadNavigation = new();
    private ulong? _pendingDocumentNavigationId;
    private string? _pendingDocumentNavigationUrl;
    private string? _spellCheckScriptId;
    private string? _linkPeekScriptId;
    private string? _downloadHintScriptId;
    private string? _passwordCaptureScriptId;
    private string? _fingerprintScriptId;
    private string? _fingerprintScriptKey;
    private IDisposable? _dialogSubscription;
    private readonly SemaphoreSlim _fingerprintScriptGate = new(1, 1);
    private readonly Dictionary<string, string> _preloadedAdBlockScripts = new(StringComparer.Ordinal);
    private readonly Dictionary<ulong, Dictionary<string, string>> _adBlockNavigationScripts = [];
    private CspRuleInterceptor? _cspRuleInterceptor;
    private CoreWebView2DevToolsProtocolEventReceiver? _consoleEventReceiver;
    private bool _webResourceResponseDiagnosticsAttached;
    private bool _consoleRuntimeEnabled;
    private bool _disposed;
    private int _adBlockNotifyPending;
    private int _pendingBlockedCount;
    private int _pendingAdsBlockedCount;
    private int _pendingTrackersBlockedCount;
    private readonly Queue<DateTime> _recentPopupRequests = new();
    private readonly SemaphoreSlim _permissionPromptGate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private bool _isPopup;
    private long _permissionDocumentVersion;
    private long _navigationGeneration;
    private long _preloadGeneration;
    private readonly Popup _hoverStatusPopup;
    private readonly TextBlock _hoverStatusText;

    public BrowserTab Tab { get; }
    public Space Space => _space;
    public bool IsZapperActive { get; private set; }
    public bool IsWebViewInitialized => _webView?.CoreWebView2 != null;
    public bool IsSuspended => _webView?.CoreWebView2?.IsSuspended == true;
    public uint? FrameId => _webView?.CoreWebView2?.FrameId;

    public Func<string, CoreWebView2PermissionKind, Task<(bool Allow, bool Remember)>>? PermissionPromptHandler { get; set; }
    public Func<IReadOnlyList<Space>>? SpacesProvider { get; set; }
    public Func<BrowserPaneHost?>? CreatePopupPaneHandler { get; set; }

    public event EventHandler<string>? OpenNewTabRequested;
    public event EventHandler? CloseRequested;
    public event EventHandler<string>? OpenLinkInSplitRequested;
    public event EventHandler<(string TargetSpaceId, string? Url)>? SendToSpaceRequested;
    public event EventHandler<string>? NavigateInputRequested;
    public event EventHandler<string>? StatusTextChanged;
    public event EventHandler<bool>? FullScreenElementChanged;
    public event EventHandler<KeyEventArgs>? ShortcutKeyPressed;
    public event EventHandler? PaneFocused;
    public event EventHandler? CloseSplitPaneRequested;
    public event EventHandler? AdBlocked;
    public event EventHandler? NavigationSucceeded;
    public event EventHandler? DocumentTitleUpdated;
    public event EventHandler<(string Url, string Title)>? LinkPeekRequested;
    public event EventHandler<(string Host, string Selector)>? ElementZapped;
    public event EventHandler<bool>? ZapperStateChanged;
    public event EventHandler? ToggleReadingModeRequested;
    public event EventHandler? TogglePiPRequested;
    public event EventHandler? ToggleZapperRequested;
    public event EventHandler<(string Host, string Username, string Password)>? PasswordSavePromptRequested;
    public event EventHandler<AppUpdateService.ReleaseCheckResult>? UpdateRequested;
    public event EventHandler<double>? ZoomChanged;

    public BrowserPaneHost(App app, Space space, BrowserTab tab, bool isPrivate = false)
    {
        _app = app;
        _space = space;
        _isPrivate = isPrivate;
        Tab = tab;

        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Minimal split-view pane header (hidden unless >1 pane in Split View)
        _splitHeader = new Border
        {
            Visibility = Visibility.Collapsed,
            Padding = new Thickness(8, 0, 6, 0),
            Height = 28
        };
        _splitHeader.SetResourceReference(Border.BackgroundProperty, "BgSidebarBrush");
        _splitHeader.SetResourceReference(Border.BorderBrushProperty, "BorderHairlineBrush");
        _splitHeader.BorderThickness = new Thickness(0, 0, 0, 1);

        var headerGrid = new Grid();
        headerGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2) });
        headerGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _focusBar = new Border
        {
            Height = 2,
            CornerRadius = new CornerRadius(1),
            Visibility = Visibility.Collapsed,
            RenderTransformOrigin = new Point(0, 0.5),
            RenderTransform = new ScaleTransform(1, 1)
        };
        _focusBar.SetResourceReference(Border.BackgroundProperty, "FocusRingBrush");
        SetColumnSpan(_focusBar, 3);
        headerGrid.Children.Add(_focusBar);

        _splitHostText = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 8, 0)
        };
        _splitHostText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        SetRow(_splitHostText, 1);
        headerGrid.Children.Add(_splitHostText);

        _splitTitleText = new TextBlock
        {
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        _splitTitleText.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        SetRow(_splitTitleText, 1);
        SetColumn(_splitTitleText, 1);
        headerGrid.Children.Add(_splitTitleText);

        var closeBtn = new Button
        {
            Content = "\uE711",
            FontFamily = (TryFindResource("IconFont") as FontFamily) ?? new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 9.5,
            Width = 22,
            Height = 22,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Close Split Pane"
        };
        closeBtn.SetResourceReference(StyleProperty, "MinimalIconButtonStyle");
        closeBtn.Click += (_, _) => CloseSplitPaneRequested?.Invoke(this, EventArgs.Empty);
        SetRow(closeBtn, 1);
        SetColumn(closeBtn, 2);
        headerGrid.Children.Add(closeBtn);

        _splitHeader.Child = headerGrid;
        _splitHeader.MouseLeftButtonDown += (_, _) => PaneFocused?.Invoke(this, EventArgs.Empty);
        Children.Add(_splitHeader);

        // Content stack: NewTabView + lazy WebView2
        _contentHost = new Grid();
        SetRow(_contentHost, 1);
        Children.Add(_contentHost);

        _newTabView = new NewTabView();
        _newTabView.SetPrivateMode(_isPrivate);
        _newTabView.NavigateRequested += (_, raw) => NavigateInputRequested?.Invoke(this, raw);
        _newTabView.UpdateActionRequested += (_, rel) => UpdateRequested?.Invoke(this, rel);
        _newTabView.UpdateDismissRequested += (_, _) => _app.DismissUpdateNotification();
        _contentHost.Children.Add(_newTabView);

        _app.UpdateAvailable += App_UpdateAvailable;
        _app.UpdateBannerDismissalChanged += App_UpdateBannerDismissalChanged;

        _errorView = new NavigationErrorView { Visibility = Visibility.Collapsed };
        _errorView.RetryRequested += (_, _) => Reload();
        _errorView.GoBackRequested += (_, _) => GoBack();
        _errorView.AllowHttpRequested += (_, data) => AllowHttpAndNavigate(data.HttpUrl);
        _contentHost.Children.Add(_errorView);

        _hoverStatusText = new TextBlock
        {
            FontFamily = (TryFindResource("MonoFont") as FontFamily) ?? new FontFamily("Cascadia Code, Consolas, monospace"),
            FontSize = 11,
            MaxWidth = 520,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        _hoverStatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

        var hoverBorder = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(9, 4, 9, 4),
            Child = _hoverStatusText
        };
        hoverBorder.SetResourceReference(Border.BackgroundProperty, "BgCardBrush");
        hoverBorder.SetResourceReference(Border.BorderBrushProperty, "BorderStrongBrush");

        _hoverStatusPopup = new Popup
        {
            PlacementTarget = _contentHost,
            Placement = PlacementMode.Custom,
            AllowsTransparency = true,
            Focusable = false,
            StaysOpen = true,
            Child = hoverBorder,
            CustomPopupPlacementCallback = (popupSize, targetSize, _) =>
            [
                new CustomPopupPlacement(new Point(8, Math.Max(0, targetSize.Height - popupSize.Height - 8)), PopupPrimaryAxis.Horizontal)
            ]
        };
        _hoverStatusPopup.Opened += (_, _) =>
        {
            if (_hoverStatusPopup.Child != null &&
                PresentationSource.FromVisual(_hoverStatusPopup.Child) is HwndSource source)
            {
                Win32WindowHelper.MakeWindowClickThrough(source.Handle);
            }
        };
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible)
                _hoverStatusPopup.IsOpen = false;
        };

        PreviewMouseDown += (_, _) => PaneFocused?.Invoke(this, EventArgs.Empty);
        GotFocus += (_, _) => PaneFocused?.Invoke(this, EventArgs.Empty);

        RefreshNewTabData();
        UpdateSplitHeaderLabels();

        if (!Tab.IsNewTabPage)
        {
            _newTabView.Visibility = Visibility.Collapsed;
            _ = NavigateAsync(Tab.Url);
        }
    }

    public void UpdateSpace(Space space) => _space = space;

    public void SetSplitChrome(bool showHeader, bool isActivePane)
    {
        bool wasVisible = _focusBar.Visibility == Visibility.Visible;
        bool willShow = showHeader && isActivePane;
        _splitHeader.Visibility = showHeader ? Visibility.Visible : Visibility.Collapsed;
        _splitHeader.SetResourceReference(Border.BackgroundProperty, willShow ? "BgElevatedBrush" : "BgSidebarBrush");
        _focusBar.Visibility = willShow ? Visibility.Visible : Visibility.Collapsed;

        if (!wasVisible && willShow && MotionSettings.IsMotionEnabled() && _focusBar.RenderTransform is ScaleTransform scale)
        {
            var anim = new DoubleAnimation(0.25, 1.0, TimeSpan.FromMilliseconds(170))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            scale.ScaleX = 1.0;
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        }
    }

    public void RefreshNewTabData()
    {
        _newTabView.RefreshData(_space, _app.History, _app.Settings, _app.Session.TotalAdsBlocked, _app.Bookmarks);
        _newTabView.UpdateReleaseState(_isPrivate || _app.UpdateBannerDismissed ? null : _app.AvailableUpdate);
    }

    private void App_UpdateAvailable(object? sender, AppUpdateService.ReleaseCheckResult release)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!_disposed)
                _newTabView.UpdateReleaseState(_isPrivate || _app.UpdateBannerDismissed ? null : release);
        });
    }

    private void App_UpdateBannerDismissalChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!_disposed)
                _newTabView.UpdateReleaseState(_isPrivate || _app.UpdateBannerDismissed ? null : _app.AvailableUpdate);
        });
    }

    public void UpdateSplitHeaderLabels()
    {
        _splitHostText.Text = string.IsNullOrWhiteSpace(Tab.DisplayHost) ? "New Tab" : Tab.DisplayHost;
        _splitTitleText.Text = Tab.Title;
    }

    public async Task NavigateAsync(string url)
    {
        if (_disposed)
            return;

        if (string.IsNullOrWhiteSpace(url) || url.Equals("search://newtab", StringComparison.OrdinalIgnoreCase))
        {
            _downloadNavigation.Reset();
            ClearErrorState();
            _hoverStatusPopup.IsOpen = false;
            _pendingHttpsFallbackUrl = null;
            _upgradedFromNavigateTarget = null;
            _bypassHttpsOnceUrl = null;
            _bypassHttpsForPendingNavigate = false;
            _bypassHttpsNavigationId = null;
            _autoFallbackDownloadUrl = null;
            Tab.Url = "search://newtab";
            Tab.Title = "New Tab";
            Tab.DisplayHost = "New Tab";
            Tab.Monogram = "X";
            Tab.IsLoading = false;
            Tab.IsReadingMode = false;
            Tab.FaviconImage = null;
            Tab.PreviewImage = null;
            _newTabView.Visibility = Visibility.Visible;
            if (_webView != null)
                _webView.Visibility = Visibility.Collapsed;
            RefreshNewTabData();
            UpdateSplitHeaderLabels();
            _newTabView.FocusInput();
            return;
        }

        if (!WebViewPrivacyPolicyService.IsSafeTopLevelNavigationUrl(url))
        {
            await NavigateAsync("search://newtab");
            return;
        }

        WakeIfSleeping();
        ClearErrorState();

        if (!string.Equals(url, _bypassHttpsOnceUrl, StringComparison.OrdinalIgnoreCase) &&
            !_bypassHttpsForPendingNavigate)
        {
            var cleaned = WebViewPrivacyPolicyService.CleanNavigationUrl(url, _app.Settings, out bool mod, out bool upgraded);
            _pendingHttpsFallbackUrl = upgraded ? url : null;
            _upgradedFromNavigateTarget = upgraded ? cleaned : null;
            if (mod) url = cleaned;
        }
        else
        {
            _pendingHttpsFallbackUrl = null;
            _upgradedFromNavigateTarget = null;
        }

        _lastNavigatedUrl = url;
        Tab.Url = url;
        Tab.DisplayHost = SearchEngineService.GetDisplayHost(url);
        Tab.Monogram = SearchEngineService.GetMonogram(Tab.Title, url);
        Tab.FaviconImage = _isPrivate ? null : _app.Favicons.TryGetCached(Tab.DisplayHost);
        UpdateSplitHeaderLabels();

        _newTabView.Visibility = Visibility.Collapsed;
        _pendingUrl = url;

        var ready = await EnsureWebViewInitializedAsync();
        if (!ready || _disposed || _webView?.CoreWebView2 == null)
            return;

        _webView.Visibility = Visibility.Visible;
        var target = _pendingUrl ?? url;
        _pendingUrl = null;
        try
        {
            await EnsureFingerprintScriptAsync(_webView.CoreWebView2, target);
            await PrepareAdBlockDocumentScriptAsync(_webView.CoreWebView2, target);
            _webView.CoreWebView2.Navigate(target);
        }
        catch (Exception ex)
        {
            _app.Storage.LogError($"Navigate({target})", ex);
        }
    }

    private Task<bool> EnsureWebViewInitializedAsync(CoreWebView2? popupOpener = null)
    {
        if (_disposed)
            return Task.FromResult(false);
        if (_webView?.CoreWebView2 != null)
            return Task.FromResult(true);

        if (_initTask != null)
            return _initTask;

        _initTask = InitializeWebViewInternalAsync(popupOpener);
        return _initTask;
    }

    private async Task<bool> InitializeWebViewInternalAsync(CoreWebView2? popupOpener)
    {
        try
        {
            await _app.FilterListsReady.WaitAsync(_lifetime.Token);
            if (_disposed)
                return false;

            _webView = new WebView2
            {
                AllowExternalDrop = true,
                Visibility = Tab.IsNewTabPage ? Visibility.Collapsed : Visibility.Visible,
                DefaultBackgroundColor = _app.IsDarkTheme
                    ? System.Drawing.Color.FromArgb(255, 18, 20, 20)
                    : System.Drawing.Color.FromArgb(255, 250, 249, 249)
            };
            _webView.PreviewKeyDown += WebView_KeyDown;
            _webView.KeyDown += WebView_KeyDown;
            _webView.ZoomFactorChanged += WebView_ZoomFactorChanged;
            _webView.PreviewMouseDown += WebView_PreviewMouseDown;
            _webView.GotFocus += WebView_GotFocus;
            _contentHost.Children.Add(_webView);

            if (popupOpener != null)
            {
                var options = popupOpener.Environment.CreateCoreWebView2ControllerOptions();
                options.ProfileName = popupOpener.Profile.ProfileName;
                options.IsInPrivateModeEnabled = popupOpener.Profile.IsInPrivateModeEnabled;
                await _webView.EnsureCoreWebView2Async(popupOpener.Environment, options);
            }
            else
            {
                await WebViewPrivacyPolicyService.EnsureInitializedWithSpaceEnvironmentAsync(
                    _webView, _app.EnvironmentManager, _space, _isPrivate);
            }

            if (_disposed || _webView.CoreWebView2 == null)
                return false;

            var core = _webView.CoreWebView2;
            WebViewPrivacyPolicyService.DetachDefaultWindowCloseHandler(_webView, core, _app.Storage.LogError);
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.Settings.AreDevToolsEnabled = true;
            core.Settings.IsZoomControlEnabled = true;
            await WebViewPrivacyPolicyService.ApplyCorePrivacyAndAdBlockBootstrapAsync(
                core,
                _app.EnvironmentManager,
                _app.Settings,
                _isPrivate,
                _app.IsDarkTheme);
            _dialogSubscription = WebViewPrivacyPolicyService.AttachNativeDialogHandlers(
                core,
                Dispatcher,
                () => Window.GetWindow(this),
                () => _disposed);

            _webView.ZoomFactor = Tab.ZoomFactor;
            core.IsMuted = Tab.IsMuted;

            _linkPeekScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(BuildLinkPeekScript(_app.Settings.PeekModifier));
            _downloadHintScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(BuildDownloadLinkHintScript());
            _spellCheckScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(WebViewPrivacyPolicyService.BuildSpellCheckScript(_app.Settings.SpellCheckingEnabled));
            if (!_isPrivate)
                _passwordCaptureScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(BuildPasswordCaptureScript());

            core.AddWebResourceRequestedFilter(
                "*",
                CoreWebView2WebResourceContext.All,
                CoreWebView2WebResourceRequestSourceKinds.Document);
            core.WebResourceRequested += Core_WebResourceRequested;
            core.DOMContentLoaded += Core_DOMContentLoaded;
            core.NewWindowRequested += Core_NewWindowRequested;
            core.WindowCloseRequested += Core_WindowCloseRequested;
            core.NavigationStarting += Core_NavigationStarting;
            core.SourceChanged += Core_SourceChanged;
            core.HistoryChanged += Core_HistoryChanged;
            core.DocumentTitleChanged += Core_DocumentTitleChanged;
            core.NavigationCompleted += Core_NavigationCompleted;
            core.ProcessFailed += Core_ProcessFailed;
            core.FaviconChanged += Core_FaviconChanged;
            core.IsDocumentPlayingAudioChanged += Core_IsDocumentPlayingAudioChanged;
            core.DownloadStarting += Core_DownloadStarting;
            core.ContainsFullScreenElementChanged += Core_ContainsFullScreenElementChanged;
            core.WebMessageReceived += Core_WebMessageReceived;
            core.PermissionRequested += Core_PermissionRequested;
            core.ScreenCaptureStarting += Core_ScreenCaptureStarting;
            core.ContextMenuRequested += Core_ContextMenuRequested;
            core.StatusBarTextChanged += Core_StatusBarTextChanged;

            await ConfigureSiteDiagnosticCaptureAsync(core);
            await ConfigureCspRuleInterceptorAsync(core);

            SetMemoryUsageTarget(Visibility != Visibility.Visible && !Tab.IsPlayingAudio);

            return true;
        }
        catch (OperationCanceledException) when (_disposed)
        {
            return false;
        }
        catch (Exception ex)
        {
            _app.Storage.LogError("InitializeWebViewInternalAsync", ex);
            return false;
        }
    }

    private void WebView_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled)
            return;
        ShortcutKeyPressed?.Invoke(this, e);
    }

    private void WebView_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        => PaneFocused?.Invoke(this, EventArgs.Empty);

    private void WebView_GotFocus(object sender, RoutedEventArgs e)
        => PaneFocused?.Invoke(this, EventArgs.Empty);

    private void Core_WebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (sender is not CoreWebView2 core)
            return;

        bool isMainDocument = WebViewPrivacyPolicyService.IsMainFrameDocument(
            e,
            core.Source,
            _pendingDocumentNavigationUrl,
            _pendingDocumentNavigationId.HasValue);
        if (isMainDocument)
            CleanMainDocumentRequestUrl(e);

        ProcessWebResourceRequested(core, e, isMainDocument);
    }

    private void ProcessWebResourceRequested(CoreWebView2 core, CoreWebView2WebResourceRequestedEventArgs e, bool isMainDocument)
    {
        if (isMainDocument && Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var docUri))
            _currentDocumentHost = docUri.Host;

        var pageHost = _currentDocumentHost;
        if (string.IsNullOrEmpty(pageHost) && Uri.TryCreate(core.Source, UriKind.Absolute, out var srcUri))
            pageHost = srcUri.Host;

        if (WebViewPrivacyPolicyService.ApplyFilterRequest(
            core,
            e,
            _app.AdBlock,
            _app.Settings,
            pageHost,
            out var blockSource,
            out var blockKind,
            out var policy,
            out var decisionReason,
            isMainDocument))
        {
            var mappedContext = WebViewPrivacyPolicyService.MapRequestedResourceContext(e, isMainDocument);
            _app.AdaptiveShield.RecordBlockedResource(Tab.Id, pageHost, mappedContext);
            if (!_isPrivate)
            {
                _app.SiteDiagnostics.RecordBlockedRequest(
                    pageHost,
                    e.Request.Uri,
                    mappedContext.ToString(),
                    blockSource,
                    policy.EffectiveMode);
            }

            System.Threading.Interlocked.Increment(ref _pendingBlockedCount);
            if (blockKind == FilterBlockKind.Tracker)
                System.Threading.Interlocked.Increment(ref _pendingTrackersBlockedCount);
            else
                System.Threading.Interlocked.Increment(ref _pendingAdsBlockedCount);

            if (System.Threading.Interlocked.Exchange(ref _adBlockNotifyPending, 1) == 0)
            {
                long scheduledNavGen = System.Threading.Interlocked.Read(ref _navigationGeneration);
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
                {
                    System.Threading.Interlocked.Exchange(ref _adBlockNotifyPending, 0);
                    var delta = System.Threading.Interlocked.Exchange(ref _pendingBlockedCount, 0);
                    var adsDelta = System.Threading.Interlocked.Exchange(ref _pendingAdsBlockedCount, 0);
                    var trackersDelta = System.Threading.Interlocked.Exchange(ref _pendingTrackersBlockedCount, 0);
                    if (_disposed || scheduledNavGen != System.Threading.Interlocked.Read(ref _navigationGeneration))
                        return;

                    if (delta > 0)
                    {
                        Tab.BlockedCount += delta;
                        Tab.AdsBlockedCount += adsDelta;
                        Tab.TrackersBlockedCount += trackersDelta;
                    }
                    AdBlocked?.Invoke(this, EventArgs.Empty);
                });
            }
            return;
        }

        if (!_isPrivate && policy.CompatibilityRuleId != null)
        {
            _app.SiteDiagnostics.RecordCompatibilityException(
                pageHost,
                e.Request.Uri,
                WebViewPrivacyPolicyService.MapResourceContext(e.ResourceContext).ToString(),
                policy.CompatibilityRuleId,
                policy.CompatibilityCategory,
                policy.EffectiveMode);
        }

        if (!_isPrivate && _app.Settings.SiteDiagnosticsEnabled)
        {
            _app.SiteDiagnostics.RecordAllowedRequest(
                pageHost,
                e.Request.Uri,
                WebViewPrivacyPolicyService.MapRequestedResourceContext(e, isMainDocument).ToString(),
                decisionReason,
                policy.EffectiveMode);
        }

        if (isMainDocument)
        {
            _pendingDocumentNavigationUrl = e.Request.Uri;
            if (Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var finalDocUri))
                _currentDocumentHost = finalDocUri.Host;
        }
    }

    private async Task EnsureFingerprintScriptAsync(CoreWebView2 core, string pageUrl)
    {
        await _fingerprintScriptGate.WaitAsync(_lifetime.Token);
        try
        {
            Uri.TryCreate(pageUrl, UriKind.Absolute, out var uri);
            var host = uri?.Host;
            var mode = FingerprintProtectionModeStore.GetMode(_app.Settings, host);
            var origin = uri != null && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                ? uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant()
                : string.Empty;
            var profileKey = _space.Id;
            var scriptKey = $"{origin}|{profileKey}|{mode}|{_isPrivate}";
            if (string.Equals(_fingerprintScriptKey, scriptKey, StringComparison.Ordinal))
                return;

            if (_fingerprintScriptId != null)
            {
                try { core.RemoveScriptToExecuteOnDocumentCreated(_fingerprintScriptId); } catch { }
                _fingerprintScriptId = null;
            }
            _fingerprintScriptKey = null;

            var script = _app.FingerprintProtection.BuildDocumentScript(_app.Settings, pageUrl, profileKey, _isPrivate);
            if (script.Length == 0)
            {
                _fingerprintScriptKey = scriptKey;
                return;
            }

            var scriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(script);
            if (_disposed || _lifetime.IsCancellationRequested)
            {
                try { core.RemoveScriptToExecuteOnDocumentCreated(scriptId); } catch { }
                return;
            }

            _fingerprintScriptId = scriptId;
            _fingerprintScriptKey = scriptKey;
        }
        finally
        {
            _fingerprintScriptGate.Release();
        }
    }

    private async Task RegisterFingerprintScriptForNavigationAsync(CoreWebView2 core, string pageUrl)
    {
        try { await EnsureFingerprintScriptAsync(core, pageUrl); }
        catch (OperationCanceledException) when (_disposed) { }
        catch (Exception ex) when (!_disposed) { _app.Storage.LogError("RegisterFingerprintScript", ex); }
    }

    private async void Core_DOMContentLoaded(object? sender, CoreWebView2DOMContentLoadedEventArgs e)
    {
        if (sender is not CoreWebView2 core)
            return;

        var policy = ShieldPolicyResolver.ResolveForPage(_app.Settings, core.Source);
        Tab.ActiveShieldMode = policy.EffectiveMode;
        try
        {
            if (policy.EnableCosmeticHiding)
            {
                bool alreadyInjected = _adBlockNavigationScripts.Values.Any(scripts =>
                    scripts.ContainsKey(GetDocumentScriptKey(core.Source)));
                if (!alreadyInjected)
                {
                    var pageRules = _app.FilterLists.GetCosmeticResources(core.Source);
                    if (pageRules != null)
                    {
                        if (pageRules.HideSelectors.Length > 0 || pageRules.ProceduralActions.Length > 0 ||
                            !string.IsNullOrWhiteSpace(pageRules.InjectedScript))
                        {
                            await core.ExecuteScriptAsync(
                                AdBlockPageScriptService.BuildDocumentStartRulesScript(
                                    core.Source,
                                    pageRules,
                                    policy.EnableDestructiveDomRemoval));
                        }
                    }
                    else
                    {
                        await core.ExecuteScriptAsync(AdBlockService.CosmeticHideScript);
                    }
                }

                if (policy.EnableCookieBannerHiding)
                    await core.ExecuteScriptAsync(AdBlockService.CookieBannerHideScript);
            }
            await RefreshZappedStylesAsync();
        }
        catch
        {
            // Ignore transient navigation races
        }

        try
        {
            core.PostWebMessageAsJson(AdBlockPageScriptService.BuildGenericCosmeticModeMessage(policy.EnableGenericCosmeticObserver));
        }
        catch
        {
            // Ignore transient navigation races
        }
    }

    public async Task<CoreWebView2?> InitializePopupAsync(CoreWebView2 opener)
    {
        // NewWindow requires a fresh, unnavigated WebView in the opener's exact environment/profile.
        if (_disposed || _initTask != null || _webView != null)
            return null;
        _isPopup = true;
        var ready = await EnsureWebViewInitializedAsync(opener).WaitAsync(_lifetime.Token);
        if (!ready || _disposed || _webView?.CoreWebView2 == null)
            return null;
        Tab.Url = "about:blank";
        _newTabView.Visibility = Visibility.Collapsed;
        _webView.Visibility = Visibility.Visible;
        return _webView.CoreWebView2;
    }

    private void Core_WindowCloseRequested(object? sender, object e)
    {
        if (_isPopup && !_disposed)
            CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private async void Core_NewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        if (!_isPrivate && _app.Settings.SiteDiagnosticsEnabled)
            _app.SiteDiagnostics.RecordPopup(_currentDocumentHost, e.Uri);

        e.Handled = true;
        if (_disposed || sender is not CoreWebView2 opener || !e.IsUserInitiated ||
            !WebViewPrivacyPolicyService.IsSafePopupUrl(e.Uri))
            return;

        var now = DateTime.UtcNow;
        while (_recentPopupRequests.TryPeek(out var oldest) && now - oldest >= TimeSpan.FromSeconds(10))
            _recentPopupRequests.Dequeue();
        if (_recentPopupRequests.Count >= 5)
            return;
        _recentPopupRequests.Enqueue(now);
        if (string.Equals(e.Name, "__searchbrowser_peek", StringComparison.Ordinal))
        {
            if (WebViewPrivacyPolicyService.IsSafeHttpUrl(e.Uri))
                LinkPeekRequested?.Invoke(this, (e.Uri, string.Empty));
            return;
        }

        var deferral = e.GetDeferral();
        BrowserPaneHost? target = null;
        bool fulfilled = false;
        try
        {
            target = CreatePopupPaneHandler?.Invoke();
            if (target == null)
                return;
            var core = await target.InitializePopupAsync(opener)
                .WaitAsync(TimeSpan.FromSeconds(20), _lifetime.Token);
            if (_disposed || target._disposed || core == null)
                return;
            if (IsPendingDownloadHint(e.Uri))
                target.MarkPendingDownloadHint(e.Uri);
            e.NewWindow = core;
            fulfilled = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _app.Storage.LogError("InitializePopup", ex);
        }
        finally
        {
            if (!fulfilled && target != null && !target._disposed)
            {
                target.CloseRequested?.Invoke(target, EventArgs.Empty);
                target.Dispose();
            }
            deferral.Complete();
        }
    }

    private void Core_NavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!WebViewPrivacyPolicyService.IsSafeTopLevelNavigationUrl(e.Uri))
        {
            e.Cancel = true;
            return;
        }

        if (sender is CoreWebView2 fingerprintCore)
            _ = RegisterFingerprintScriptForNavigationAsync(fingerprintCore, e.Uri);

        _permissionDocumentVersion++;

        if (!string.Equals(e.Uri, _upgradedFromNavigateTarget, StringComparison.OrdinalIgnoreCase))
            _pendingHttpsFallbackUrl = null;
        _upgradedFromNavigateTarget = null;

        if (_bypassHttpsForPendingNavigate)
        {
            _bypassHttpsForPendingNavigate = false;
            _bypassHttpsNavigationId = e.NavigationId;
        }
        else if (_bypassHttpsNavigationId.HasValue && _bypassHttpsNavigationId.Value != e.NavigationId)
        {
            _bypassHttpsNavigationId = null;
        }

        ClearErrorState();
        _hoverStatusPopup.IsOpen = false;
        if (_webView != null && !Tab.IsNewTabPage)
            _webView.Visibility = Visibility.Visible;

        bool bypassHttps = _bypassHttpsNavigationId == e.NavigationId ||
                           (!string.IsNullOrEmpty(e.Uri) &&
                            string.Equals(e.Uri, _bypassHttpsOnceUrl, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(e.Uri) && !bypassHttps)
        {
            WebViewPrivacyPolicyService.CleanNavigationUrl(e.Uri, _app.Settings, out _, out bool upgraded);
            if (upgraded)
                _pendingHttpsFallbackUrl = e.Uri;
        }

        if (_isPopup &&
            (string.IsNullOrEmpty(Tab.Url) || Tab.Url.Equals("about:blank", StringComparison.OrdinalIgnoreCase)) &&
            WebViewPrivacyPolicyService.IsSafeHttpUrl(e.Uri))
        {
            Tab.Url = e.Uri;
            Tab.DisplayHost = SearchEngineService.GetDisplayHost(e.Uri);
            Tab.Monogram = SearchEngineService.GetMonogram(Tab.Title, e.Uri);
            UpdateSplitHeaderLabels();
        }

        _lastNavigatedUrl = e.Uri;
        _pendingDocumentNavigationId = e.NavigationId;
        _pendingDocumentNavigationUrl = e.Uri;

        var scriptKey = GetDocumentScriptKey(e.Uri);
        if (_preloadedAdBlockScripts.Remove(scriptKey, out var scriptId))
        {
            if (!_adBlockNavigationScripts.TryGetValue(e.NavigationId, out var scripts))
            {
                scripts = new Dictionary<string, string>(StringComparer.Ordinal);
                _adBlockNavigationScripts.Add(e.NavigationId, scripts);
            }
            scripts[scriptKey] = scriptId;
        }
        if (sender is CoreWebView2 navCore)
        {
            ClearUnconsumedPreloadedScripts(navCore);
            PruneStaleNavigationScripts(navCore, e.NavigationId);
        }

        long navGen = System.Threading.Interlocked.Increment(ref _navigationGeneration);
        _downloadNavigation.BeginNavigation(navGen);
        System.Threading.Interlocked.Exchange(ref _pendingBlockedCount, 0);
        System.Threading.Interlocked.Exchange(ref _pendingAdsBlockedCount, 0);
        System.Threading.Interlocked.Exchange(ref _pendingTrackersBlockedCount, 0);

        Tab.IsLoading = true;
        Tab.IsReadingMode = false;
        Tab.IsSleeping = false;
        Tab.BlockedCount = 0;
        Tab.AdsBlockedCount = 0;
        Tab.TrackersBlockedCount = 0;
        var navHost = Uri.TryCreate(e.Uri, UriKind.Absolute, out var navTargetUri) ? navTargetUri.Host : _currentDocumentHost;
        Tab.ActiveShieldMode = SiteShieldModeStore.GetMode(_app.Settings, navHost);
        Tab.SuggestedRecoveryMode = null;
        Tab.BreakageSummary = null;
        Tab.IsStateSensitive = SiteCompatibilityService.IsCheckoutOrAuthPageContext(navHost, navTargetUri?.AbsolutePath);
        _app.AdaptiveShield.BeginNavigation(Tab.Id, e.Uri, navHost);
        if (IsZapperActive)
        {
            IsZapperActive = false;
            ZapperStateChanged?.Invoke(this, false);
        }

        if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri))
        {
            _currentDocumentHost = uri.Host;
        }
    }

    private void CleanMainDocumentRequestUrl(CoreWebView2WebResourceRequestedEventArgs e)
    {
        var originalUrl = e.Request.Uri;
        var bypassUrl = _bypassHttpsNavigationId.HasValue && _pendingDocumentNavigationId == _bypassHttpsNavigationId
            ? originalUrl
            : _bypassHttpsOnceUrl;
        var cleanedUrl = WebViewPrivacyPolicyService.TryCleanMainDocumentRequestUrl(
            e,
            _app.Settings,
            out bool upgraded,
            bypassUrl);
        if (cleanedUrl == null)
            return;

        if (upgraded)
            _pendingHttpsFallbackUrl = originalUrl;

        _pendingDocumentNavigationUrl = cleanedUrl;
    }

    private void ClearUnconsumedPreloadedScripts(CoreWebView2 core)
    {
        if (_preloadedAdBlockScripts.Count == 0)
            return;

        foreach (var staleScriptId in _preloadedAdBlockScripts.Values)
        {
            try { core.RemoveScriptToExecuteOnDocumentCreated(staleScriptId); } catch { }
        }
        _preloadedAdBlockScripts.Clear();
    }

    private void PruneStaleNavigationScripts(CoreWebView2 core, ulong activeNavigationId)
    {
        if (_adBlockNavigationScripts.Count == 0)
            return;

        List<ulong>? staleIds = null;
        foreach (var navId in _adBlockNavigationScripts.Keys)
        {
            if (navId != activeNavigationId)
                (staleIds ??= []).Add(navId);
        }

        if (staleIds == null)
            return;

        foreach (var staleId in staleIds)
        {
            if (_adBlockNavigationScripts.Remove(staleId, out var scripts))
            {
                foreach (var scriptId in scripts.Values)
                {
                    try { core.RemoveScriptToExecuteOnDocumentCreated(scriptId); } catch { }
                }
            }
        }
    }

    private async Task PrepareAdBlockDocumentScriptAsync(CoreWebView2 core, string url)
    {
        ClearUnconsumedPreloadedScripts(core);
        long preloadGen = System.Threading.Interlocked.Increment(ref _preloadGeneration);
        var policy = ShieldPolicyResolver.ResolveForPage(_app.Settings, url);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var target) ||
            (target.Scheme != Uri.UriSchemeHttp && target.Scheme != Uri.UriSchemeHttps) ||
            !policy.EnableCosmeticHiding)
        {
            return;
        }

        try
        {
            var pageRules = _app.FilterLists.GetCosmeticResources(url);
            if (pageRules == null ||
                (pageRules.HideSelectors.Length == 0 && pageRules.ProceduralActions.Length == 0 &&
                 string.IsNullOrWhiteSpace(pageRules.InjectedScript)))
            {
                return;
            }

            var scriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(
                AdBlockPageScriptService.BuildDocumentStartRulesScript(url, pageRules, policy.EnableDestructiveDomRemoval));
            if (_disposed || _webView?.CoreWebView2 != core || preloadGen != System.Threading.Interlocked.Read(ref _preloadGeneration))
            {
                core.RemoveScriptToExecuteOnDocumentCreated(scriptId);
                return;
            }

            var scriptKey = GetDocumentScriptKey(url);
            if (_preloadedAdBlockScripts.Remove(scriptKey, out var previousScriptId))
                core.RemoveScriptToExecuteOnDocumentCreated(previousScriptId);
            _preloadedAdBlockScripts[scriptKey] = scriptId;
        }
        catch (Exception ex)
        {
            _app.Storage.LogError("PrepareAdBlockNavigation", ex);
        }
    }

    private static string GetDocumentScriptKey(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return url;
        var builder = new UriBuilder(uri) { Fragment = string.Empty };
        return builder.Uri.AbsoluteUri;
    }

    private void Core_SourceChanged(object? sender, CoreWebView2SourceChangedEventArgs e)
    {
        if (sender is not CoreWebView2 core)
            return;

        Tab.Url = core.Source;
        Tab.DisplayHost = SearchEngineService.GetDisplayHost(core.Source);
        Tab.Monogram = SearchEngineService.GetMonogram(Tab.Title, core.Source);
        Tab.CanGoBack = core.CanGoBack;
        Tab.CanGoForward = core.CanGoForward;

        if (Uri.TryCreate(core.Source, UriKind.Absolute, out var uri))
            _currentDocumentHost = uri.Host;

        if (!_isPrivate && Tab.FaviconImage == null)
            Tab.FaviconImage = _app.Favicons.TryGetCached(Tab.DisplayHost);

        UpdateSplitHeaderLabels();
    }

    private void Core_HistoryChanged(object? sender, object e)
    {
        if (sender is not CoreWebView2 core)
            return;

        Tab.CanGoBack = core.CanGoBack;
        Tab.CanGoForward = core.CanGoForward;
    }

    private void Core_DocumentTitleChanged(object? sender, object e)
    {
        if (sender is not CoreWebView2 core)
            return;

        Tab.Title = string.IsNullOrWhiteSpace(core.DocumentTitle)
            ? SearchEngineService.GetDisplayHost(core.Source)
            : core.DocumentTitle;
        Tab.Monogram = SearchEngineService.GetMonogram(Tab.Title, Tab.Url);
        UpdateSplitHeaderLabels();
        DocumentTitleUpdated?.Invoke(this, EventArgs.Empty);
    }

    private void Core_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (sender is not CoreWebView2 core)
            return;

        if (_adBlockNavigationScripts.Remove(e.NavigationId, out var navigationScripts))
        {
            foreach (var scriptId in navigationScripts.Values)
            {
                try { core.RemoveScriptToExecuteOnDocumentCreated(scriptId); } catch { }
            }
        }

        if (_pendingDocumentNavigationId == e.NavigationId)
        {
            _pendingDocumentNavigationId = null;
            _pendingDocumentNavigationUrl = null;
        }

        long completedNavGen = System.Threading.Interlocked.Read(ref _navigationGeneration);
        bool downloadClaimed = _downloadNavigation.IsDownloadClaimedForActiveGeneration &&
                               _downloadNavigation.ActiveGeneration == completedNavGen;

        Tab.IsLoading = false;
        Tab.CanGoBack = core.CanGoBack;
        Tab.CanGoForward = core.CanGoForward;
        UpdateSplitHeaderLabels();

        var pendingFallback = _pendingHttpsFallbackUrl;
        _pendingHttpsFallbackUrl = null;
        var bypassedUrl = _bypassHttpsOnceUrl;
        bool wasBypassedNavigation = _bypassHttpsNavigationId == e.NavigationId ||
                                     (!string.IsNullOrEmpty(bypassedUrl) &&
                                      string.Equals(bypassedUrl, _lastNavigatedUrl, StringComparison.OrdinalIgnoreCase));
        _bypassHttpsOnceUrl = null;
        _bypassHttpsForPendingNavigate = false;
        if (_bypassHttpsNavigationId == e.NavigationId)
            _bypassHttpsNavigationId = null;

        if (e.IsSuccess)
        {
            _downloadNavigation.OnNavigationSucceeded(completedNavGen);
            _autoFallbackDownloadUrl = null;
            ClearErrorState();
            if (_isPopup && downloadClaimed &&
                (string.IsNullOrEmpty(core.Source) || core.Source.Equals("about:blank", StringComparison.OrdinalIgnoreCase)))
            {
                CloseRequested?.Invoke(this, EventArgs.Empty);
                return;
            }

            if (_webView != null && !Tab.IsNewTabPage)
                _webView.Visibility = Visibility.Visible;

            if (!Tab.IsNewTabPage)
            {
                NavigationSucceeded?.Invoke(this, EventArgs.Empty);
                if (!_isPrivate)
                    _ = CapturePreviewAfterLoadAsync();
            }
            return;
        }

        var failedUrl = !string.IsNullOrEmpty(_lastNavigatedUrl)
            ? _lastNavigatedUrl
            : (!string.IsNullOrEmpty(_pendingDocumentNavigationUrl) ? _pendingDocumentNavigationUrl : Tab.Url);

        switch (_downloadNavigation.EvaluateNavigationFailure(
            completedNavGen,
            e.WebErrorStatus,
            e.HttpStatusCode,
            !string.IsNullOrEmpty(pendingFallback)))
        {
            case DownloadNavigationFailureDecision.AbortedForDownload:
                RestorePaneAfterDownloadAbort(core);
                break;

            case DownloadNavigationFailureDecision.Defer:
                var deferToken = _downloadNavigation.BeginPendingFailure(completedNavGen);
                _ = CompleteDeferredNavigationFailureAsync(
                    completedNavGen,
                    e.WebErrorStatus,
                    pendingFallback,
                    wasBypassedNavigation,
                    failedUrl,
                    deferToken);
                break;

            case DownloadNavigationFailureDecision.ShowImmediately:
                ApplyNavigationFailure(
                    completedNavGen,
                    e.WebErrorStatus,
                    pendingFallback,
                    wasBypassedNavigation,
                    failedUrl);
                break;

            case DownloadNavigationFailureDecision.Suppress:
                _autoFallbackDownloadUrl = null;
                break;
        }
    }

    private async Task CompleteDeferredNavigationFailureAsync(
        long navGen,
        CoreWebView2WebErrorStatus status,
        string? pendingFallback,
        bool wasBypassedNavigation,
        string failedUrl,
        CancellationToken token)
    {
        try
        {
            await Task.Delay(DownloadNavigationTracker.DefaultGracePeriod, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (_disposed || !_downloadNavigation.TryConsumePendingFailure(navGen))
            return;

        ApplyNavigationFailure(navGen, status, pendingFallback, wasBypassedNavigation, failedUrl);
    }

    private void ApplyNavigationFailure(
        long navGen,
        CoreWebView2WebErrorStatus status,
        string? pendingFallback,
        bool wasBypassedNavigation,
        string failedUrl)
    {
        var errName = status.ToString();
        _app.AdaptiveShield.RecordBlockedNavigationFailure(Tab.Id, errName);
        EvaluateAdaptiveRecoveryPrompt();
        if (!_isPrivate && _app.Settings.SiteDiagnosticsEnabled)
            _app.SiteDiagnostics.RecordNavigationFailure(_currentDocumentHost, errName);

        if (!string.IsNullOrEmpty(pendingFallback) && NavigationErrorFormatter.IsHttpsUpgradeFailure(status))
        {
            if (IsDownloadFallbackCandidate(pendingFallback) &&
                !string.Equals(_autoFallbackDownloadUrl, pendingFallback, StringComparison.OrdinalIgnoreCase))
            {
                _autoFallbackDownloadUrl = pendingFallback;
                NavigateBypassingHttpsOnce(pendingFallback);
                return;
            }

            _autoFallbackDownloadUrl = null;
            _activeErrorUsedHttpBypass = false;
            _downloadNavigation.MarkErrorShown(navGen, status);
            ShowErrorState(NavigationErrorFormatter.Format(status, pendingFallback, isHttpsUpgradeWarning: true));
            return;
        }

        _autoFallbackDownloadUrl = null;
        _activeErrorUsedHttpBypass = wasBypassedNavigation;
        _downloadNavigation.MarkErrorShown(navGen, status);
        ShowErrorState(NavigationErrorFormatter.Format(status, failedUrl, isHttpsUpgradeWarning: false));
    }

    private void RestorePaneAfterDownloadAbort(CoreWebView2 core)
    {
        _autoFallbackDownloadUrl = null;
        Tab.IsLoading = false;
        ClearErrorState();
        Tab.SuggestedRecoveryMode = null;
        Tab.BreakageSummary = null;

        if (string.IsNullOrEmpty(core.Source) || core.Source.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
        {
            if (_isPopup)
                CloseRequested?.Invoke(this, EventArgs.Empty);
            else
                _ = NavigateAsync("search://newtab");
            return;
        }

        Tab.Url = core.Source;
        Tab.DisplayHost = SearchEngineService.GetDisplayHost(core.Source);
        Tab.Title = string.IsNullOrWhiteSpace(core.DocumentTitle) ? Tab.DisplayHost : core.DocumentTitle;
        Tab.Monogram = SearchEngineService.GetMonogram(Tab.Title, Tab.Url);
        Tab.CanGoBack = core.CanGoBack;
        Tab.CanGoForward = core.CanGoForward;
        _currentDocumentHost = Uri.TryCreate(core.Source, UriKind.Absolute, out var srcUri) ? srcUri.Host : null;
        UpdateSplitHeaderLabels();
        if (_webView != null && !Tab.IsNewTabPage)
            _webView.Visibility = Visibility.Visible;
    }

    private void Core_ProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        if (e.ProcessFailedKind is
            CoreWebView2ProcessFailedKind.RenderProcessExited or
            CoreWebView2ProcessFailedKind.RenderProcessUnresponsive or
            CoreWebView2ProcessFailedKind.BrowserProcessExited)
        {
            Tab.IsLoading = false;
            _activeErrorUsedHttpBypass = false;
            var url = !string.IsNullOrWhiteSpace(Tab.Url) && !Tab.IsNewTabPage
                ? Tab.Url
                : (_lastNavigatedUrl ?? string.Empty);

            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
            {
                if (!_isPrivate)
                    _app.EnvironmentManager.InvalidateSpaceEnvironment(_space);
                TearDownWebView();
            }

            _downloadNavigation.Reset();
            ShowErrorState(NavigationErrorFormatter.FormatProcessCrash(url));
        }
    }

    private void ShowErrorState(NavigationErrorInfo info)
    {
        _hasActiveError = true;
        _activeErrorUrl = info.TargetUrl;

        if (_webView != null)
            _webView.Visibility = Visibility.Collapsed;
        _newTabView.Visibility = Visibility.Collapsed;
        _errorView.Visibility = Visibility.Visible;

        if (!string.IsNullOrWhiteSpace(info.TargetUrl))
        {
            Tab.Url = info.TargetUrl;
            Tab.DisplayHost = SearchEngineService.GetDisplayHost(info.TargetUrl);
        }
        Tab.Title = info.IsHttpsUpgradeWarning ? "HTTPS-Only Mode" : info.Title;
        Tab.Monogram = SearchEngineService.GetMonogram(Tab.Title, Tab.Url);
        Tab.CanGoBack = CanGoBackFromErrorOrWebView();
        Tab.CanGoForward = _webView?.CoreWebView2?.CanGoForward == true;
        UpdateSplitHeaderLabels();

        _errorView.ShowError(info, Tab.CanGoBack);
    }

    private void ClearErrorState()
    {
        _downloadNavigation.ClearShownError();
        if (!_hasActiveError && _errorView.Visibility != Visibility.Visible)
            return;

        _hasActiveError = false;
        _activeErrorUrl = null;
        _activeErrorUsedHttpBypass = false;
        _errorView.Visibility = Visibility.Collapsed;
    }

    private bool CanGoBackFromErrorOrWebView()
    {
        var core = _webView?.CoreWebView2;
        if (core == null)
            return false;

        if (core.CanGoBack)
            return true;

        return _hasActiveError &&
               !string.IsNullOrEmpty(core.Source) &&
               !core.Source.Equals("about:blank", StringComparison.OrdinalIgnoreCase) &&
               !string.Equals(core.Source, _activeErrorUrl, StringComparison.OrdinalIgnoreCase);
    }

    private void AllowHttpAndNavigate(string httpUrl)
    {
        if (Uri.TryCreate(httpUrl, UriKind.Absolute, out var uri) &&
            !_isPrivate &&
            !string.IsNullOrWhiteSpace(uri.Host))
        {
            var norm = AdBlockService.NormalizeHost(uri.Host);
            if (!_app.Settings.HttpAllowlist.Contains(norm, StringComparer.OrdinalIgnoreCase))
            {
                _app.Settings.HttpAllowlist.Add(norm);
                _app.Storage.SaveSettings(_app.Settings);
            }
        }

        NavigateBypassingHttpsOnce(httpUrl);
    }

    private bool IsForegroundPane() => !_disposed && IsVisible && Tab.IsActive &&
        Window.GetWindow(this) is { IsActive: true, IsVisible: true };

    private async void Core_PermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs e)
    {
        e.SavesInProfile = false;
        e.Handled = true;
        e.State = CoreWebView2PermissionState.Deny;
        var origin = PermissionService.NormalizeOrigin(e.Uri);
        if (origin == null || sender is not CoreWebView2 core)
            return;
        var kind = e.PermissionKind;
        var userInitiated = e.IsUserInitiated;
        var documentVersion = _permissionDocumentVersion;
        var spaceId = _space.Id;
        bool CanDecide() => !_disposed && documentVersion == _permissionDocumentVersion &&
            spaceId == _space.Id && ReferenceEquals(core, _webView?.CoreWebView2) &&
            WebView2PermissionService.CanRequestPermission(origin, core.Source, kind, userInitiated, IsForegroundPane());

        if (!CanDecide()) return;
        var deferral = e.GetDeferral();
        bool entered = false;
        try
        {
            await _permissionPromptGate.WaitAsync(_lifetime.Token);
            entered = true;
            // WebView2 event callbacks must unwind before opening a modal dialog.
            await System.Windows.Threading.Dispatcher.Yield();
            if (!CanDecide()) return;

            var kindName = kind.ToString();
            var saved = _isPrivate ? null : PermissionService.GetDecision(origin, kindName, _app.Settings, spaceId);
            if (saved is "Allow" or "Deny")
            {
                e.State = saved == "Allow" ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
                return;
            }
            if (kind == CoreWebView2PermissionKind.Autoplay)
            {
                e.State = CoreWebView2PermissionState.Allow;
                return;
            }
            if (PermissionPromptHandler == null) return;

            var (allow, remember) = await PermissionPromptHandler(origin, kind).WaitAsync(_lifetime.Token);
            if (!CanDecide()) return;
            e.State = allow ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
            if (remember && !_isPrivate)
            {
                PermissionService.SetDecision(origin, kindName, allow ? "Allow" : "Deny", _app.Settings, spaceId);
                _app.Storage.SaveSettings(_app.Settings);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _app.Storage.LogError("PermissionRequested", ex);
        }
        finally
        {
            if (entered) _permissionPromptGate.Release();
            deferral.Complete();
        }
    }

    private void Core_ScreenCaptureStarting(object? sender, CoreWebView2ScreenCaptureStartingEventArgs e)
    {
        if (_disposed || sender is not CoreWebView2 core)
        {
            e.Cancel = true;
            return;
        }

        bool allowed = PermissionService.CanRequestScreenCapture(
            e.OriginalSourceFrameInfo?.Source,
            core.Source,
            IsForegroundPane(),
            _app.Settings,
            _space.Id);

        // Preserve WebView2's native screen-sharing permission/picker UI when allowed;
        // block background tabs and cross-origin untrusted frames.
        e.Cancel = !allowed;
    }

    private async void Core_FaviconChanged(object? sender, object e)
    {
        if (sender is not CoreWebView2 core)
            return;

        try
        {
            Tab.FaviconUrl = core.FaviconUri;

            using var stream = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
            if (_isPrivate)
            {
                if (stream != null && stream.Length > 0)
                {
                    var privImg = _app.Favicons.LoadFromStreamInMemory(stream);
                    if (privImg != null)
                        Tab.FaviconImage = privImg;
                }
                return;
            }

            var hostKey = SearchEngineService.GetDisplayHost(core.Source);
            ImageSource? resolvedImg = null;
            if (stream != null && stream.Length > 0)
            {
                var img = _app.Favicons.SaveFromStream(hostKey, stream);
                if (img != null)
                {
                    resolvedImg = img;
                    Tab.FaviconImage = img;
                }
            }

            if (resolvedImg != null)
            {
                foreach (var bm in _app.Bookmarks.Where(b => string.Equals(b.DisplayHost, hostKey, StringComparison.OrdinalIgnoreCase)))
                {
                    bm.FaviconImage = resolvedImg;
                }
            }
        }
        catch
        {
            // Keep monogram fallback
        }
    }

    private void Core_IsDocumentPlayingAudioChanged(object? sender, object e)
    {
        if (sender is CoreWebView2 core)
        {
            Tab.IsPlayingAudio = core.IsDocumentPlayingAudio;
            if (Visibility != Visibility.Visible && !IsSuspended)
                SetMemoryUsageTarget(lowMemory: !core.IsDocumentPlayingAudio);
        }
    }

    private void Core_DownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        bool shouldRecoverPane = _downloadNavigation.MarkDownloadStarting();
        e.Handled = true;
        AttachDownloadTracking(e);

        if (shouldRecoverPane && sender is CoreWebView2 core)
            RestorePaneAfterDownloadAbort(core);
    }

    private void AttachDownloadTracking(CoreWebView2DownloadStartingEventArgs e)
    {
        var op = e.DownloadOperation;
        var app = _app;
        var resultPath = e.ResultFilePath ?? string.Empty;
        var fileName = string.IsNullOrWhiteSpace(resultPath) ? "download" : Path.GetFileName(resultPath);
        if (_isPrivate)
        {
            void PrivateStateChanged(object? s, object args)
            {
                try
                {
                    var state = op.State;
                    if (state is CoreWebView2DownloadState.Completed or CoreWebView2DownloadState.Interrupted)
                    {
                        op.StateChanged -= PrivateStateChanged;
                        if (state == CoreWebView2DownloadState.Completed)
                        {
                            app.Dispatcher.BeginInvoke(() =>
                            {
                                if (!_disposed)
                                    StatusTextChanged?.Invoke(this, $"Private download complete: {fileName}");
                            });
                        }
                    }
                }
                catch
                {
                    op.StateChanged -= PrivateStateChanged;
                }
            }

            op.StateChanged += PrivateStateChanged;
            return;
        }

        string downloadUrl = string.Empty;
        long totalBytes = 0;
        long initialBytes = 0;
        try
        {
            downloadUrl = op.Uri ?? string.Empty;
            totalBytes = (long)(op.TotalBytesToReceive ?? 0);
            initialBytes = op.BytesReceived;
        }
        catch
        {
            // Ignore metadata read issues on short-lived download objects.
        }

        var item = new DownloadItem
        {
            FileName = fileName,
            FullPath = resultPath,
            Url = downloadUrl,
            TotalBytes = totalBytes,
            BytesReceived = initialBytes,
            State = DownloadState.InProgress
        };
        item.PauseAction = () =>
        {
            try
            {
                op.Pause();
                item.State = DownloadState.Paused;
                app.QueueSaveDownloads();
            }
            catch { }
        };
        item.ResumeAction = () =>
        {
            try
            {
                if (op.CanResume)
                {
                    op.Resume();
                    item.State = DownloadState.InProgress;
                    app.QueueSaveDownloads();
                }
            }
            catch { }
        };
        item.CancelAction = () =>
        {
            try
            {
                op.Cancel();
                item.State = DownloadState.Cancelled;
                app.QueueSaveDownloads();
            }
            catch { }
        };
        app.Downloads.Insert(0, item);

        long lastProgressTick = 0;
        int progressDispatchPending = 0;

        void BytesReceivedHandler(object? s, object args)
        {
            var now = Environment.TickCount64;
            if (now - Volatile.Read(ref lastProgressTick) < 100)
                return;
            if (Interlocked.Exchange(ref progressDispatchPending, 1) != 0)
                return;

            app.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
            {
                Interlocked.Exchange(ref progressDispatchPending, 0);
                Volatile.Write(ref lastProgressTick, Environment.TickCount64);
                try
                {
                    if (item.State is DownloadState.Completed or DownloadState.Cancelled)
                        return;
                    item.BytesReceived = op.BytesReceived;
                    if (op.TotalBytesToReceive is ulong total && total > 0)
                        item.TotalBytes = (long)total;
                }
                catch
                {
                    // Download operation may already be finalized or disposed.
                }
            });
        }

        void StateChangedHandler(object? s, object args)
        {
            app.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    item.BytesReceived = op.BytesReceived;
                    if (op.TotalBytesToReceive is ulong total && total > 0)
                        item.TotalBytes = (long)total;

                    var nextState = op.State switch
                    {
                        CoreWebView2DownloadState.Completed => DownloadState.Completed,
                        CoreWebView2DownloadState.Interrupted when
                            op.InterruptReason == CoreWebView2DownloadInterruptReason.UserPaused ||
                            (op.CanResume && item.State == DownloadState.Paused) => DownloadState.Paused,
                        CoreWebView2DownloadState.Interrupted when
                            op.InterruptReason == CoreWebView2DownloadInterruptReason.UserCanceled &&
                            !op.CanResume => DownloadState.Cancelled,
                        CoreWebView2DownloadState.Interrupted => DownloadState.Interrupted,
                        _ => DownloadState.InProgress
                    };
                    item.State = nextState;
                    item.FailureReason = nextState == DownloadState.Interrupted ? op.InterruptReason.ToString() : string.Empty;

                    if (nextState is DownloadState.Completed or DownloadState.Cancelled ||
                        (nextState == DownloadState.Interrupted && !op.CanResume))
                    {
                        item.PauseAction = null;
                        item.ResumeAction = null;
                        item.CancelAction = null;
                        op.BytesReceivedChanged -= BytesReceivedHandler;
                        op.StateChanged -= StateChangedHandler;
                    }

                    app.QueueSaveDownloads();
                }
                catch
                {
                    op.BytesReceivedChanged -= BytesReceivedHandler;
                    op.StateChanged -= StateChangedHandler;
                    if (item.State == DownloadState.InProgress)
                        item.State = DownloadState.Interrupted;
                    app.QueueSaveDownloads();
                }
            });
        }

        op.BytesReceivedChanged += BytesReceivedHandler;
        op.StateChanged += StateChangedHandler;
    }

    private void Core_StatusBarTextChanged(object? sender, object e)
    {
        if (sender is not CoreWebView2 core || _disposed)
            return;

        var text = core.StatusBarText;
        if (string.IsNullOrWhiteSpace(text) || _hasActiveError || Tab.IsNewTabPage || !IsVisible)
        {
            _hoverStatusPopup.IsOpen = false;
            return;
        }

        _hoverStatusText.Text = text;
        if (!_hoverStatusPopup.IsOpen)
            _hoverStatusPopup.IsOpen = true;
        else
        {
            // Refresh placement when width changes on a different hovered URL.
            var offset = _hoverStatusPopup.HorizontalOffset;
            _hoverStatusPopup.HorizontalOffset = offset + 0.01;
            _hoverStatusPopup.HorizontalOffset = offset;
        }
    }

    private void Core_ContextMenuRequested(object? sender, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        if (sender is not CoreWebView2 core)
            return;

        var deferral = e.GetDeferral();
        e.Handled = true;
        var completed = false;
        void CompleteOnce()
        {
            if (completed) return;
            completed = true;
            try { deferral.Complete(); } catch { }
        }

        bool hasHttpLink = e.ContextMenuTarget.HasLinkUri &&
                           !string.IsNullOrWhiteSpace(e.ContextMenuTarget.LinkUri) &&
                           (e.ContextMenuTarget.LinkUri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                            e.ContextMenuTarget.LinkUri.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
        var linkUri = hasHttpLink ? e.ContextMenuTarget.LinkUri : null;
        var linkText = hasHttpLink && e.ContextMenuTarget.HasLinkText ? e.ContextMenuTarget.LinkText : string.Empty;

        bool hasSelection = e.ContextMenuTarget.HasSelection &&
                            !string.IsNullOrWhiteSpace(e.ContextMenuTarget.SelectionText);
        var selectionText = hasSelection ? e.ContextMenuTarget.SelectionText.Trim() : null;

        var spaces = SpacesProvider?.Invoke() ?? [];
        var otherSpaces = _isPrivate ? new List<Space>() : spaces.Where(s => s.Id != _space.Id).ToList();

        Dispatcher.BeginInvoke(() =>
        {
            if (_disposed || _webView == null)
            {
                CompleteOnce();
                return;
            }

            try
            {
                var menu = new ContextMenu
                {
                    PlacementTarget = _webView,
                    Placement = PlacementMode.MousePoint
                };

                if (hasHttpLink && linkUri != null)
                {
                    menu.Items.Add(WebContextMenuHelper.CreateActionItem(
                        "Open Link in Peek",
                        () => LinkPeekRequested?.Invoke(this, (linkUri, linkText)),
                        $"{_app.Settings.PeekModifier}+Click"));
                    menu.Items.Add(WebContextMenuHelper.CreateActionItem(
                        "Open Link in Split View",
                        () => OpenLinkInSplitRequested?.Invoke(this, linkUri)));
                    menu.Items.Add(WebContextMenuHelper.CreateActionItem(
                        "Open Link in New Tab",
                        () => OpenNewTabRequested?.Invoke(this, linkUri)));

                    var sendLinkMenu = WebContextMenuHelper.CreateSendToSpaceSubmenu(
                        "Send Link to Space",
                        otherSpaces,
                        targetId => SendToSpaceRequested?.Invoke(this, (targetId, linkUri)));
                    if (sendLinkMenu != null)
                        menu.Items.Add(sendLinkMenu);

                    WebContextMenuHelper.AddSeparatorIfNeeded(menu.Items);
                }

                if (hasSelection && !string.IsNullOrWhiteSpace(selectionText))
                {
                    var engineName = SearchEngineService.GetDisplayName(_app.Settings.SearchEngine);
                    var preview = selectionText.Length > 28 ? selectionText[..28] + "…" : selectionText;
                    menu.Items.Add(WebContextMenuHelper.CreateActionItem(
                        $"Search {engineName} for \"{preview}\"",
                        () => OpenNewTabRequested?.Invoke(this, SearchEngineService.ResolveInput(selectionText, _app.Settings))));
                    WebContextMenuHelper.AddSeparatorIfNeeded(menu.Items);
                }

                WebContextMenuHelper.PopulateNativeItems(
                    menu.Items,
                    e.MenuItems,
                    _app.Settings.SpellCheckingEnabled,
                    commandId => e.SelectedCommandId = commandId);

                WebContextMenuHelper.AddSeparatorIfNeeded(menu.Items);
                menu.Items.Add(WebContextMenuHelper.CreateActionItem(
                    "Toggle Reading Mode",
                    () => ToggleReadingModeRequested?.Invoke(this, EventArgs.Empty)));
                menu.Items.Add(WebContextMenuHelper.CreateActionItem(
                    "Picture-in-Picture",
                    () => TogglePiPRequested?.Invoke(this, EventArgs.Empty)));
                menu.Items.Add(WebContextMenuHelper.CreateActionItem(
                    "Zap / Hide Element",
                    () => ToggleZapperRequested?.Invoke(this, EventArgs.Empty)));

                if (!hasHttpLink)
                {
                    var sendTabMenu = WebContextMenuHelper.CreateSendToSpaceSubmenu(
                        "Send Tab to Space",
                        otherSpaces,
                        targetId => SendToSpaceRequested?.Invoke(this, (targetId, null)));
                    if (sendTabMenu != null)
                        menu.Items.Add(sendTabMenu);
                }

                WebContextMenuHelper.TrimTrailingSeparators(menu.Items);

                menu.Closed += (_, _) => CompleteOnce();
                menu.IsOpen = true;
            }
            catch
            {
                CompleteOnce();
            }
        });
    }

    private async Task CapturePreviewAfterLoadAsync()
    {
        try
        {
            await Task.Delay(600, _lifetime.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        await CaptureTabPreviewAsync();
    }

    public async Task CaptureTabPreviewAsync()
    {
        if (_disposed || _isPrivate || Tab.IsNewTabPage || IsSuspended || Visibility != Visibility.Visible || _webView?.CoreWebView2 == null)
            return;

        try
        {
            using var ms = new MemoryStream();
            await _webView.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg, ms);
            if (_disposed || ms.Length == 0)
                return;

            ms.Position = 0;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 360;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            Tab.PreviewImage = bmp;
        }
        catch
        {
            // Ignore transient preview failures before first ContentLoading
        }
    }

    private void Core_ContainsFullScreenElementChanged(object? sender, object e)
    {
        if (sender is CoreWebView2 core)
            FullScreenElementChanged?.Invoke(this, core.ContainsFullScreenElement);
    }

    private void Core_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var t))
                return;

            switch (t.GetString())
            {
                case "adblock-generic":
                    HandleGenericCosmeticMessage(sender, e, root);
                    break;
                case "close-reader":
                    Tab.IsReadingMode = false;
                    break;
                case "link-peek":
                    // Page messages cannot prove a user gesture. Peek opens through a user-initiated native NewWindowRequested event.
                    break;
                case "download-link-clicked":
                    if (sender is CoreWebView2 dlCore)
                    {
                        var dlOrigin = PermissionService.NormalizeOrigin(e.Source);
                        var docOrigin = PermissionService.NormalizeOrigin(dlCore.Source);
                        if (dlOrigin != null && string.Equals(dlOrigin, docOrigin, StringComparison.OrdinalIgnoreCase))
                        {
                            var href = root.TryGetProperty("href", out var h) ? h.GetString() : null;
                            if (WebViewPrivacyPolicyService.IsSafeHttpUrl(href))
                                MarkPendingDownloadHint(href!);
                        }
                    }
                    break;
                case "zap-add":
                    if (!IsZapperActive)
                        return;

                    var sel = root.TryGetProperty("selector", out var s) ? s.GetString() : null;
                    // Never trust caller-supplied host: bind strictly to verified current document host
                    var zappedHost = !string.IsNullOrWhiteSpace(_currentDocumentHost)
                        ? _currentDocumentHost
                        : (Uri.TryCreate(e.Source, UriKind.Absolute, out var srcUri) ? srcUri.Host : null);
                    if (!string.IsNullOrWhiteSpace(zappedHost) && !string.IsNullOrWhiteSpace(sel))
                        ElementZapped?.Invoke(this, (AdBlockService.NormalizeHost(zappedHost), sel));
                    break;
                case "zap-exit":
                    IsZapperActive = false;
                    ZapperStateChanged?.Invoke(this, false);
                    break;
                case "login-form-submitted":
                    if (_isPrivate)
                        return;

                    // Derive host strictly from message sender origin (e.Source) or active document, never payload
                    var validatedOrigin = PermissionService.NormalizeOrigin(e.Source);
                    var currentOrigin = sender is CoreWebView2 sourceCore ? PermissionService.NormalizeOrigin(sourceCore.Source) : null;
                    if (validatedOrigin == null || !validatedOrigin.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(validatedOrigin, currentOrigin, StringComparison.OrdinalIgnoreCase))
                        return;

                    var user = root.TryGetProperty("username", out var lu) ? lu.GetString() : "";
                    var pass = root.TryGetProperty("password", out var lp) ? lp.GetString() : "";
                    if (!string.IsNullOrWhiteSpace(pass))
                    {
                        PasswordSavePromptRequested?.Invoke(this, (validatedOrigin, user ?? "", pass));
                    }
                    break;
            }
        }
        catch
        {
            // Ignore unrelated web messages
        }
    }

    private void HandleGenericCosmeticMessage(
        object? sender,
        CoreWebView2WebMessageReceivedEventArgs e,
        JsonElement root)
    {
        if (sender is not CoreWebView2 core)
            return;

        try
        {
            WebViewPrivacyPolicyService.RespondToGenericCosmeticRequest(core, e, root, _app.FilterLists, _app.Settings);
        }
        catch (Exception ex)
        {
            _app.Storage.LogError("QueryGenericCosmeticRules", ex);
        }
    }

    private static string BuildDownloadLinkHintScript()
    {
        return """
            (() => {
                if (window.__searchDownloadHintInstalled) return;
                window.__searchDownloadHintInstalled = true;
                document.addEventListener('click', (e) => {
                    if (!e.isTrusted || e.button !== 0) return;
                    const anchor = e.target?.closest?.('a[href][download]');
                    if (!anchor) return;
                    const href = anchor.href;
                    if (!href || (!href.startsWith('http://') && !href.startsWith('https://'))) return;
                    try {
                        window.chrome?.webview?.postMessage({
                            type: 'download-link-clicked',
                            href
                        });
                    } catch {}
                }, true);
            })();
            """;
    }

    internal void MarkPendingDownloadHint(string url)
    {
        _pendingDownloadHintUrl = url;
        _pendingDownloadHintExpiresUtc = DateTime.UtcNow.AddSeconds(15);
    }

    private bool IsPendingDownloadHint(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(_pendingDownloadHintUrl))
            return false;
        if (DateTime.UtcNow > _pendingDownloadHintExpiresUtc)
        {
            _pendingDownloadHintUrl = null;
            return false;
        }
        if (string.Equals(url, _pendingDownloadHintUrl, StringComparison.OrdinalIgnoreCase))
            return true;
        return Uri.TryCreate(url, UriKind.Absolute, out var a) &&
               Uri.TryCreate(_pendingDownloadHintUrl, UriKind.Absolute, out var b) &&
               string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(a.PathAndQuery, b.PathAndQuery, StringComparison.OrdinalIgnoreCase);
    }

    private bool IsDownloadFallbackCandidate(string url) =>
        UrlPrivacyService.IsLikelyDownloadUrl(url) || IsPendingDownloadHint(url);

    private static string BuildLinkPeekScript(string peekModifier)
    {
        var mod = string.Equals(peekModifier, "Alt", StringComparison.OrdinalIgnoreCase) ? "Alt" : "Shift";
        return $$"""
            (() => {
                window.__searchPeekModifier = '{{mod}}';
                if (window.__searchPeekInstalled) return;
                window.__searchPeekInstalled = true;
                document.addEventListener('click', (e) => {
                    if (!e.isTrusted || e.button !== 0 || e.ctrlKey || e.metaKey) return;
                    const wantAlt = window.__searchPeekModifier === 'Alt';
                    if (wantAlt ? (!e.altKey || e.shiftKey) : (!e.shiftKey || e.altKey)) return;
                    const anchor = e.target?.closest?.('a[href]');
                    if (!anchor) return;
                    const href = anchor.href;
                    if (!href || (!href.startsWith('http://') && !href.startsWith('https://'))) return;
                    e.preventDefault();
                    e.stopPropagation();
                    e.stopImmediatePropagation();
                    try {
                        window.open(href, '__searchbrowser_peek');
                    } catch {}
                }, true);
            })();
            """;
    }

    private static string BuildPasswordCaptureScript()
    {
        return """
            (() => {
                window.addEventListener('submit', (e) => {
                    try {
                        const form = e.target;
                        if (!form) return;
                        const passInput = form.querySelector('input[type="password"]');
                        if (!passInput || !passInput.value) return;
                        const userInput = form.querySelector('input[type="email"], input[type="text"], input[name*="user"], input[name*="login"], input[id*="user"]');
                        const userVal = userInput ? userInput.value : '';
                        window.chrome?.webview?.postMessage({
                            type: 'login-form-submitted',
                            username: userVal,
                            password: passInput.value,
                            host: window.location.hostname
                        });
                    } catch(err) {}
                }, true);
            })();
            """;
    }

    public void ApplyTheme(bool isDark)
    {
        if (_webView == null)
            return;

        _webView.DefaultBackgroundColor = isDark
            ? System.Drawing.Color.FromArgb(255, 17, 17, 19)
            : System.Drawing.Color.White;

        if (!IsSuspended && _webView.CoreWebView2 != null)
        {
            _webView.CoreWebView2.Profile.PreferredColorScheme = isDark
                ? CoreWebView2PreferredColorScheme.Dark
                : CoreWebView2PreferredColorScheme.Light;
        }
    }

    private void EvaluateAdaptiveRecoveryPrompt()
    {
        bool hasActiveDownload = _app.Downloads.Any(d => d.State == DownloadState.InProgress);
        var rec = _app.AdaptiveShield.Evaluate(_app.Settings, Tab, hasActiveDownload);
        if (rec.ShouldPrompt && rec.RecommendedMode.HasValue)
        {
            if (Tab.SuggestedRecoveryMode != rec.RecommendedMode)
            {
                Tab.SuggestedRecoveryMode = rec.RecommendedMode;
                Tab.BreakageSummary = rec.Reason;
                if (!_isPrivate)
                {
                    _app.SiteDiagnostics.RecordRecoverySignal(
                        _currentDocumentHost ?? Tab.DisplayHost,
                        "breakage-corroborated",
                        Tab.ActiveShieldMode,
                        rec.RecommendedMode.Value);
                }
                AdBlocked?.Invoke(this, EventArgs.Empty);
            }
        }
        else if (Tab.SuggestedRecoveryMode != null)
        {
            Tab.SuggestedRecoveryMode = null;
            Tab.BreakageSummary = null;
        }
    }

    public async void RefreshCosmeticAdBlock()
    {
        if (IsSuspended || _webView?.CoreWebView2 == null)
            return;

        try
        {
            var policy = ShieldPolicyResolver.ResolveForPage(_app.Settings, _webView.CoreWebView2.Source);
            Tab.ActiveShieldMode = policy.EffectiveMode;

            await _webView.CoreWebView2.ExecuteScriptAsync(
                policy.EnableCosmeticHiding
                    ? _app.AdBlock.BuildCosmeticHideScript(_webView.CoreWebView2.Source, policy.EnableCookieBannerHiding)
                    : AdBlockService.CosmeticRemoveScript);
            _webView.CoreWebView2.PostWebMessageAsJson(
                AdBlockPageScriptService.BuildGenericCosmeticModeMessage(policy.EnableGenericCosmeticObserver));
            if (!policy.EnableCookieBannerHiding)
                await _webView.CoreWebView2.ExecuteScriptAsync(AdBlockService.CookieBannerRemoveScript);
        }
        catch
        {
            // Ignore
        }
    }

    public void GoBack()
    {
        if (_hasActiveError)
        {
            var core = _webView?.CoreWebView2;
            if (core != null &&
                !string.IsNullOrEmpty(core.Source) &&
                !core.Source.Equals("about:blank", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(core.Source, _activeErrorUrl, StringComparison.OrdinalIgnoreCase))
            {
                ClearErrorState();
                _webView!.Visibility = Visibility.Visible;
                Tab.Url = core.Source;
                Tab.DisplayHost = SearchEngineService.GetDisplayHost(core.Source);
                Tab.Title = string.IsNullOrWhiteSpace(core.DocumentTitle)
                    ? Tab.DisplayHost
                    : core.DocumentTitle;
                Tab.Monogram = SearchEngineService.GetMonogram(Tab.Title, core.Source);
                Tab.CanGoBack = core.CanGoBack;
                Tab.CanGoForward = core.CanGoForward;
                Tab.FaviconImage = _isPrivate ? null : _app.Favicons.TryGetCached(Tab.DisplayHost);
                if (Uri.TryCreate(core.Source, UriKind.Absolute, out var sourceUri))
                    _currentDocumentHost = sourceUri.Host;
                UpdateSplitHeaderLabels();
                return;
            }

            if (core?.CanGoBack == true)
            {
                ClearErrorState();
                _webView!.Visibility = Visibility.Visible;
                core.GoBack();
                return;
            }

            _ = NavigateAsync("search://newtab");
            return;
        }

        if (_webView?.CoreWebView2?.CanGoBack == true)
            _webView.CoreWebView2.GoBack();
    }

    public void GoForward()
    {
        if (_webView?.CoreWebView2?.CanGoForward == true)
        {
            ClearErrorState();
            _webView.Visibility = Visibility.Visible;
            _webView.CoreWebView2.GoForward();
        }
    }

    public void Reload()
    {
        if (Tab.IsNewTabPage)
        {
            RefreshNewTabData();
            return;
        }

        _app.AdaptiveShield.RecordUserReload(Tab.Id, Tab.Url);
        EvaluateAdaptiveRecoveryPrompt();

        if (_hasActiveError && !string.IsNullOrWhiteSpace(_activeErrorUrl))
        {
            if (_activeErrorUsedHttpBypass)
                NavigateBypassingHttpsOnce(_activeErrorUrl);
            else
                _ = NavigateAsync(_activeErrorUrl);
            return;
        }

        _webView?.CoreWebView2?.Reload();
    }

    public void Stop()
    {
        _webView?.CoreWebView2?.Stop();
        Tab.IsLoading = false;
    }

    public void ToggleMute()
    {
        Tab.IsMuted = !Tab.IsMuted;
        if (_webView?.CoreWebView2 != null)
            _webView.CoreWebView2.IsMuted = Tab.IsMuted;
    }

    public void SetZoom(double zoom)
    {
        Tab.ZoomFactor = Math.Clamp(Math.Round(zoom, 2), 0.25, 5.0);
        if (_webView != null)
            _webView.ZoomFactor = Tab.ZoomFactor;
        ZoomChanged?.Invoke(this, Tab.ZoomFactor);
    }

    private void WebView_ZoomFactorChanged(object? sender, EventArgs e)
    {
        if (_disposed || _webView == null)
            return;

        double clamped = Math.Clamp(Math.Round(_webView.ZoomFactor, 2), 0.25, 5.0);
        if (Math.Abs(Tab.ZoomFactor - clamped) >= 0.005)
        {
            Tab.ZoomFactor = clamped;
            ZoomChanged?.Invoke(this, clamped);
        }
    }

    public async Task<bool> ToggleReadingModeAsync(bool isDarkTheme)
    {
        if (Tab.IsNewTabPage || _hasActiveError || _webView?.CoreWebView2 == null)
            return false;

        bool enable = !Tab.IsReadingMode;
        var script = ReadingModeService.GetToggleReadingModeScript(enable, isDarkTheme);
        try
        {
            var raw = await _webView.CoreWebView2.ExecuteScriptAsync(script);
            var json = JsonSerializer.Deserialize<string>(raw);
            if (!string.IsNullOrEmpty(json))
            {
                using var doc = JsonDocument.Parse(json);
                var status = doc.RootElement.TryGetProperty("status", out var s) ? s.GetString() : null;
                if (status == "entered")
                {
                    Tab.IsReadingMode = true;
                    return true;
                }
                if (status == "exited")
                {
                    Tab.IsReadingMode = false;
                    return false;
                }
            }
        }
        catch (Exception ex)
        {
            _app.Storage.LogError("ToggleReadingModeAsync", ex);
        }

        return Tab.IsReadingMode;
    }

    public async Task<bool> TryNativePiPAsync()
    {
        if (Tab.IsNewTabPage || _webView?.CoreWebView2 == null)
            return false;

        const string script = """
            (async () => {
                try {
                    const videos = Array.from(document.querySelectorAll('video'))
                        .filter(v => v.readyState >= 1 && !v.disablePictureInPicture);
                    const active = videos.find(v => !v.paused && !v.ended) || videos[0];
                    if (!active) return 'none';
                    if (document.pictureInPictureElement === active) {
                        await document.exitPictureInPicture();
                        return 'ok';
                    }
                    await active.requestPictureInPicture();
                    return 'ok';
                } catch {
                    return 'fail';
                }
            })();
            """;

        try
        {
            var raw = await _webView.CoreWebView2.ExecuteScriptAsync(script);
            var result = JsonSerializer.Deserialize<string>(raw);
            return result == "ok";
        }
        catch
        {
            return false;
        }
    }

    public async Task<string> FindInPageAsync(string query, bool forward = true)
    {
        if (Tab.IsNewTabPage || _webView?.CoreWebView2 == null || string.IsNullOrEmpty(query))
            return "";

        var encodedQuery = JsonSerializer.Serialize(query);
        var backFlag = forward ? "false" : "true";
        var script = $$"""
            (() => {
                const q = {{encodedQuery}};
                let count = 0;
                try {
                    const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
                    let node;
                    const lowerQ = q.toLowerCase();
                    while (node = walker.nextNode()) {
                        const text = (node.nodeValue || '').toLowerCase();
                        let idx = 0;
                        while ((idx = text.indexOf(lowerQ, idx)) !== -1) {
                            count++;
                            idx += lowerQ.length;
                        }
                    }
                } catch(e) {}
                const found = window.find(q, false, {{backFlag}}, true, false, false, false);
                return found ? (count > 0 ? String(count) : 'found') : 'none';
            })();
            """;
        try
        {
            var raw = await _webView.CoreWebView2.ExecuteScriptAsync(script);
            return JsonSerializer.Deserialize<string>(raw) ?? "";
        }
        catch
        {
            return "";
        }
    }

    public async Task ClearFindInPageAsync()
    {
        if (_webView?.CoreWebView2 == null)
            return;

        try
        {
            await _webView.CoreWebView2.ExecuteScriptAsync("window.getSelection()?.removeAllRanges();");
        }
        catch
        {
            // Ignore
        }
    }

    public void OpenDevTools()
    {
        _webView?.CoreWebView2?.OpenDevToolsWindow();
    }

    public async Task ClearProfileBrowsingDataAsync()
    {
        if (_webView?.CoreWebView2 != null)
        {
            await _webView.CoreWebView2.Profile.ClearBrowsingDataAsync();
        }
    }

    public async Task ClearProfileBrowsingDataAsync(CoreWebView2BrowsingDataKinds dataKinds)
    {
        if (_webView?.CoreWebView2 != null)
        {
            await _webView.CoreWebView2.Profile.ClearBrowsingDataAsync(dataKinds);
        }
    }

    public async Task<CoreWebView2Profile?> EnsureProfileReadyAsync()
    {
        if (_webView?.CoreWebView2 == null)
        {
            var ready = await EnsureWebViewInitializedAsync();
            if (!ready) return null;
        }
        return _webView?.CoreWebView2?.Profile;
    }

    public async Task ToggleElementZapperAsync()
    {
        if (Tab.IsNewTabPage || _webView?.CoreWebView2 == null)
            return;

        IsZapperActive = !IsZapperActive;
        ZapperStateChanged?.Invoke(this, IsZapperActive);
        try
        {
            await _webView.CoreWebView2.ExecuteScriptAsync(ElementZapperService.GetInteractiveZapperScript(IsZapperActive));
        }
        catch
        {
            IsZapperActive = false;
            ZapperStateChanged?.Invoke(this, false);
        }
    }

    public async Task RefreshZappedStylesAsync()
    {
        if (IsSuspended || Tab.IsNewTabPage || _webView?.CoreWebView2 == null || string.IsNullOrWhiteSpace(_currentDocumentHost))
            return;

        var normHost = AdBlockService.NormalizeHost(_currentDocumentHost);
        _app.Settings.HiddenSelectorsByHost.TryGetValue(normHost, out var selectors);
        try
        {
            await _webView.CoreWebView2.ExecuteScriptAsync(ElementZapperService.GetApplyHiddenSelectorsScript(selectors));
        }
        catch
        {
            // Ignore
        }
    }

    public async Task AutofillCredentialsAsync(string expectedSite, string username, string password)
    {
        if (Tab.IsNewTabPage || _webView?.CoreWebView2 is not { } core ||
            !Uri.TryCreate(core.Source, UriKind.Absolute, out var current) ||
            current.Scheme != Uri.UriSchemeHttps || string.IsNullOrWhiteSpace(expectedSite))
            return;

        // Host-only vault entries belong to HTTPS on its default port. Never widen them to subdomains or other ports.
        var expectedOrigin = PasswordVaultService.NormalizeCredentialOrigin(expectedSite);
        if (expectedOrigin == null || !string.Equals(expectedOrigin, PermissionService.NormalizeOrigin(current.AbsoluteUri), StringComparison.OrdinalIgnoreCase))
            return;

        try
        {
            // Recheck inside the evaluated document so a navigation between the native check and script execution cannot receive credentials.
            var originJson = JsonSerializer.Serialize(expectedOrigin);
            var script = "(() => { if (location.origin !== " + originJson + ") return; " +
                         PasswordVaultService.GetAutofillScript(username, password) + " })();";
            await core.ExecuteScriptAsync(script);
        }
        catch
        {
            // Ignore
        }
    }

    public async void ApplySettingsUpdate()
    {
        RefreshNewTabData();

        if (_webView?.CoreWebView2 == null)
            return;

        var core = _webView.CoreWebView2;
        await ConfigureSiteDiagnosticCaptureAsync(core);
        await ConfigureCspRuleInterceptorAsync(core);
        if (IsSuspended)
            return;

        core.Settings.IsPasswordAutosaveEnabled = !_isPrivate && _app.Settings.PasswordAutosaveEnabled;
        core.Settings.IsGeneralAutofillEnabled = !_isPrivate && _app.Settings.GeneralAutofillEnabled;
        core.Profile.PreferredTrackingPreventionLevel =
            WebView2PrivacyHeaderService.ParseTrackingPreventionLevel(_app.Settings.TrackingPreventionLevel);

        var mod = string.Equals(_app.Settings.PeekModifier, "Alt", StringComparison.OrdinalIgnoreCase) ? "Alt" : "Shift";
        var gpc = _app.Settings.SendGlobalPrivacyControl ? "true" : "false";
        var spell = _app.Settings.SpellCheckingEnabled ? "true" : "false";
        try
        {
            if (!string.IsNullOrEmpty(_spellCheckScriptId))
                core.RemoveScriptToExecuteOnDocumentCreated(_spellCheckScriptId);
            _spellCheckScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(WebViewPrivacyPolicyService.BuildSpellCheckScript(_app.Settings.SpellCheckingEnabled));
            await core.ExecuteScriptAsync($"window.__searchPeekModifier = '{mod}'; window.__searchGpcEnabled = {gpc}; window.__searchApplySpellCheck?.({spell});");
        }
        catch
        {
            // Ignore
        }
    }

    public void PrintPage()
    {
        if (!Tab.IsNewTabPage)
            _webView?.CoreWebView2?.ShowPrintUI(CoreWebView2PrintDialogKind.Browser);
    }

    public async Task SavePageAsAsync()
    {
        if (!Tab.IsNewTabPage && _webView?.CoreWebView2 != null)
        {
            try { await _webView.CoreWebView2.ShowSaveAsUIAsync(); } catch { }
        }
    }

    public void NavigateBypassingHttpsOnce(string httpUrl)
    {
        _bypassHttpsOnceUrl = httpUrl;
        _bypassHttpsForPendingNavigate = true;
        _ = NavigateAsync(httpUrl);
    }

    public async Task<bool> TrySleepAsync()
    {
        if (_disposed || Tab.IsNewTabPage || Tab.IsPlayingAudio || Visibility == Visibility.Visible)
            return false;

        if (_webView?.CoreWebView2 == null || _webView.CoreWebView2.IsSuspended)
            return false;

        try
        {
            bool suspended = await _webView.CoreWebView2.TrySuspendAsync();
            if (suspended)
            {
                Tab.IsSleeping = true;
                Tab.IsLoading = false;
                SetMemoryUsageTarget(lowMemory: true);
            }
            return suspended;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Discards the backing WebView2 instance for an idle non-state-sensitive tab, releasing its renderer process.
    /// </summary>
    public Task<bool> TryDiscardAsync()
    {
        if (_disposed || Tab.IsNewTabPage || Tab.IsPlayingAudio || Visibility == Visibility.Visible)
            return Task.FromResult(false);

        if (_webView == null)
            return Task.FromResult(false);

        string? effectiveHost = Uri.TryCreate(Tab.Url, UriKind.Absolute, out var discardUri) && !string.IsNullOrWhiteSpace(discardUri.Host)
            ? discardUri.Host
            : (string.IsNullOrWhiteSpace(Tab.DisplayHost) ? null : Tab.DisplayHost);

        if (AdaptiveShieldService.IsStateSensitiveSession(Tab, Tab.Url, effectiveHost))
            return Task.FromResult(false);

        TearDownWebView();
        Tab.IsSleeping = true;
        Tab.IsLoading = false;
        return Task.FromResult(true);
    }

    public void WakeIfSleeping()
    {
        if (_disposed)
            return;

        if (_webView?.CoreWebView2 is { IsSuspended: true } core)
        {
            try { core.Resume(); } catch { }
            SetMemoryUsageTarget(lowMemory: false);
            Tab.IsSleeping = false;
            return;
        }

        if (_webView == null && Tab.IsSleeping)
        {
            Tab.IsSleeping = false;
            if (!Tab.IsNewTabPage && !string.IsNullOrWhiteSpace(Tab.Url))
            {
                _ = NavigateAsync(Tab.Url);
            }
            return;
        }

        SetMemoryUsageTarget(lowMemory: false);
        Tab.IsSleeping = false;
    }

    /// <summary>
    /// Hints WebView2 to trim or restore internal renderer/V8 caches based on foreground visibility.
    /// </summary>
    public void SetMemoryUsageTarget(bool lowMemory)
    {
        if (_disposed || _webView?.CoreWebView2 is not { } core)
            return;

        var target = lowMemory
            ? CoreWebView2MemoryUsageTargetLevel.Low
            : CoreWebView2MemoryUsageTargetLevel.Normal;

        if (core.MemoryUsageTargetLevel != target)
        {
            try { core.MemoryUsageTargetLevel = target; } catch { }
        }
    }

    public void FocusContent()
    {
        if (Tab.IsNewTabPage)
        {
            _newTabView.FocusInput();
        }
        else if (_webView != null)
        {
            _webView.Focus();
            Keyboard.Focus(_webView);
        }
    }

    public void FocusNewTabAndType(string text)
    {
        if (Tab.IsNewTabPage)
            _newTabView.FocusAndAppendText(text);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _app.AdaptiveShield.RemoveTab(Tab.Id);
        _lifetime.Cancel();
        _downloadNavigation.Dispose();
        _app.UpdateAvailable -= App_UpdateAvailable;
        _app.UpdateBannerDismissalChanged -= App_UpdateBannerDismissalChanged;
        _newTabView.Dispose();
        TearDownWebView();
        _hoverStatusPopup.IsOpen = false;
        _hoverStatusPopup.PlacementTarget = null;
        _hoverStatusPopup.Child = null;
        _contentHost.Children.Clear();
        Children.Clear();
        PermissionPromptHandler = null;
        SpacesProvider = null;
        CreatePopupPaneHandler = null;
        Tab.PreviewImage = null;
    }

    private void TearDownWebView()
    {
        _downloadNavigation.Reset();
        _dialogSubscription?.Dispose();
        _dialogSubscription = null;
        _cspRuleInterceptor?.Dispose();
        _cspRuleInterceptor = null;
        _initTask = null;
        _pendingDocumentNavigationId = null;
        _pendingDocumentNavigationUrl = null;
        _currentDocumentHost = null;

        if (_consoleEventReceiver != null)
        {
            try { _consoleEventReceiver.DevToolsProtocolEventReceived -= Core_RuntimeConsoleAPICalled; } catch { }
            _consoleEventReceiver = null;
        }
        _consoleRuntimeEnabled = false;
        _webResourceResponseDiagnosticsAttached = false;

        _hoverStatusPopup.IsOpen = false;

        if (_webView != null)
        {
            _webView.PreviewKeyDown -= WebView_KeyDown;
            _webView.KeyDown -= WebView_KeyDown;
            _webView.ZoomFactorChanged -= WebView_ZoomFactorChanged;
            _webView.PreviewMouseDown -= WebView_PreviewMouseDown;
            _webView.GotFocus -= WebView_GotFocus;
            try
            {
                var core = _webView.CoreWebView2;
                if (core != null)
                {
                    foreach (var scriptId in _preloadedAdBlockScripts.Values)
                    {
                        try { core.RemoveScriptToExecuteOnDocumentCreated(scriptId); } catch { }
                    }
                    foreach (var scriptId in _adBlockNavigationScripts.Values.SelectMany(scripts => scripts.Values))
                    {
                        try { core.RemoveScriptToExecuteOnDocumentCreated(scriptId); } catch { }
                    }
                    foreach (var scriptId in new[] { _spellCheckScriptId, _linkPeekScriptId, _downloadHintScriptId, _passwordCaptureScriptId, _fingerprintScriptId })
                    {
                        if (!string.IsNullOrEmpty(scriptId))
                        {
                            try { core.RemoveScriptToExecuteOnDocumentCreated(scriptId); } catch { }
                        }
                    }
                    core.WebResourceRequested -= Core_WebResourceRequested;
                    core.WebResourceResponseReceived -= Core_WebResourceResponseReceived;
                    core.DOMContentLoaded -= Core_DOMContentLoaded;
                    core.NewWindowRequested -= Core_NewWindowRequested;
                    core.WindowCloseRequested -= Core_WindowCloseRequested;
                    core.NavigationStarting -= Core_NavigationStarting;
                    core.SourceChanged -= Core_SourceChanged;
                    core.HistoryChanged -= Core_HistoryChanged;
                    core.DocumentTitleChanged -= Core_DocumentTitleChanged;
                    core.NavigationCompleted -= Core_NavigationCompleted;
                    core.ProcessFailed -= Core_ProcessFailed;
                    core.FaviconChanged -= Core_FaviconChanged;
                    core.IsDocumentPlayingAudioChanged -= Core_IsDocumentPlayingAudioChanged;
                    core.DownloadStarting -= Core_DownloadStarting;
                    core.ContainsFullScreenElementChanged -= Core_ContainsFullScreenElementChanged;
                    core.WebMessageReceived -= Core_WebMessageReceived;
                    core.PermissionRequested -= Core_PermissionRequested;
                    core.ScreenCaptureStarting -= Core_ScreenCaptureStarting;
                    core.ContextMenuRequested -= Core_ContextMenuRequested;
                    core.StatusBarTextChanged -= Core_StatusBarTextChanged;
                }
            }
            catch
            {
                // Ignore COM/CoreWebView2 errors when tearing down after a browser process exit.
            }
            finally
            {
                _spellCheckScriptId = null;
                _linkPeekScriptId = null;
                _downloadHintScriptId = null;
                _passwordCaptureScriptId = null;
                _fingerprintScriptId = null;
                _fingerprintScriptKey = null;
                _preloadedAdBlockScripts.Clear();
                _adBlockNavigationScripts.Clear();
                _contentHost.Children.Remove(_webView);
                try { _webView.Dispose(); } catch { }
                _webView = null;
            }
        }
    }

    private async Task ConfigureCspRuleInterceptorAsync(CoreWebView2 core)
    {
        bool shouldEnable = (_app.Settings.AdBlockEnabled || _app.Settings.TrackerBlockEnabled) &&
                            _app.FilterLists.IsNativeEngineAvailable;
        if (shouldEnable)
        {
            _cspRuleInterceptor ??= await CspRuleInterceptor.TryEnableAsync(
                core,
                _app.FilterLists,
                () => _app.Settings,
                _app.Storage.LogError);
        }
        else if (_cspRuleInterceptor != null)
        {
            _cspRuleInterceptor.Dispose();
            _cspRuleInterceptor = null;
        }
    }

    private async Task ConfigureSiteDiagnosticCaptureAsync(CoreWebView2 core)
    {
        bool enabled = !_isPrivate && _app.Settings.SiteDiagnosticsEnabled;
        if (enabled)
        {
            if (!_webResourceResponseDiagnosticsAttached)
            {
                core.WebResourceResponseReceived += Core_WebResourceResponseReceived;
                _webResourceResponseDiagnosticsAttached = true;
            }

            if (_consoleEventReceiver == null)
            {
                try
                {
                    var receiver = core.GetDevToolsProtocolEventReceiver("Runtime.consoleAPICalled");
                    receiver.DevToolsProtocolEventReceived += Core_RuntimeConsoleAPICalled;
                    _consoleEventReceiver = receiver;

                    if (!_consoleRuntimeEnabled)
                    {
                        await core.CallDevToolsProtocolMethodAsync("Runtime.enable", "{}");
                        _consoleRuntimeEnabled = true;
                    }
                }
                catch
                {
                    if (_consoleEventReceiver != null)
                    {
                        _consoleEventReceiver.DevToolsProtocolEventReceived -= Core_RuntimeConsoleAPICalled;
                        _consoleEventReceiver = null;
                    }
                }
            }

            return;
        }

        if (_webResourceResponseDiagnosticsAttached)
        {
            core.WebResourceResponseReceived -= Core_WebResourceResponseReceived;
            _webResourceResponseDiagnosticsAttached = false;
        }

        if (_consoleEventReceiver != null)
        {
            _consoleEventReceiver.DevToolsProtocolEventReceived -= Core_RuntimeConsoleAPICalled;
            _consoleEventReceiver = null;
        }

        if (_consoleRuntimeEnabled)
        {
            try
            {
                await core.CallDevToolsProtocolMethodAsync("Runtime.disable", "{}");
                _consoleRuntimeEnabled = false;
            }
            catch
            {
                // Keep the enabled flag set so a later settings update can retry.
            }
        }
    }

    private void Core_WebResourceResponseReceived(object? sender, CoreWebView2WebResourceResponseReceivedEventArgs e)
    {
        if (_isPrivate || !_app.Settings.SiteDiagnosticsEnabled || e.Response == null || e.Response.StatusCode < 400)
            return;

        _app.SiteDiagnostics.RecordHttpFailure(
            _currentDocumentHost,
            e.Request.Uri,
            "http",
            e.Response.StatusCode);
    }

    private void Core_RuntimeConsoleAPICalled(object? sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
    {
        if (_isPrivate || !_app.Settings.SiteDiagnosticsEnabled)
            return;

        if (!string.IsNullOrEmpty(e.ParameterObjectAsJson) &&
            e.ParameterObjectAsJson.Contains("\"type\":\"error\"", StringComparison.Ordinal))
        {
            _app.AdaptiveShield.RecordConsoleError(Tab.Id);
            EvaluateAdaptiveRecoveryPrompt();
        }
        _app.SiteDiagnostics.RecordConsoleProtocolEvent(_currentDocumentHost, e.ParameterObjectAsJson);
    }
}
