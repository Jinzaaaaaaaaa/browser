using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Web.WebView2.Core;
using SearchBrowser.Helpers;
using SearchBrowser.Models;
using SearchBrowser.Services;

namespace SearchBrowser.Views;

public partial class LinkPeekWindow : Window
{
    private readonly App _app;
    private readonly Space _space;
    private readonly bool _isPrivate;
    private string _currentUrl;
    private string? _lastNavigatedUrl;
    private bool _hasActiveError;
    private bool _closed;
    private long _navigationGeneration;
    private readonly DownloadNavigationTracker _downloadNavigation = new();
    private WebViewPrivacyPolicyService.AuxiliaryWebViewSession? _auxSession;

    public event EventHandler<string>? PromoteToTabRequested;
    public event EventHandler<string>? PromoteToSplitRequested;

    public LinkPeekWindow(App app, Window owner, Space space, string url, string? title, bool isPrivate = false)
    {
        InitializeComponent();
        _app = app;
        _space = space;
        _isPrivate = isPrivate;
        _currentUrl = url;
        Owner = owner;

        UrlText.Text = string.IsNullOrWhiteSpace(title)
            ? SearchEngineService.GetDisplayHost(url)
            : $"{SearchEngineService.GetDisplayHost(url)} — {title}";

        Loaded += async (_, _) =>
        {
            Win32WindowHelper.ApplyWindowChromeEffects(this, _app.IsDarkTheme);
            if (MotionSettings.IsMotionEnabled())
            {
                PeekTranslate.Y = 16;
                PeekRootBorder.Opacity = 0;
                var daY = new DoubleAnimation(16, 0, new Duration(TimeSpan.FromMilliseconds(180)))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                var daO = new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(180)))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                PeekTranslate.BeginAnimation(TranslateTransform.YProperty, daY);
                PeekRootBorder.BeginAnimation(OpacityProperty, daO);
            }
            else
            {
                PeekTranslate.Y = 0;
                PeekRootBorder.Opacity = 1;
            }

            await InitAsync(url);
        };

        Closed += (_, _) =>
        {
            _closed = true;
            _downloadNavigation.Dispose();
            _auxSession?.Dispose();
            _auxSession = null;
            PeekWebView.PreviewKeyDown -= PeekWebView_KeyDown;
            PeekWebView.Dispose();
        };
        PeekWebView.PreviewKeyDown += PeekWebView_KeyDown;
    }

    private async Task InitAsync(string url)
    {
        try
        {
            PeekWebView.DefaultBackgroundColor = _app.IsDarkTheme
                ? System.Drawing.Color.FromArgb(255, 17, 17, 19)
                : System.Drawing.Color.White;

            await WebViewPrivacyPolicyService.EnsureInitializedWithSpaceEnvironmentAsync(
                PeekWebView, _app.EnvironmentManager, _space, _isPrivate);

            var core = PeekWebView.CoreWebView2;
            if (_closed || core == null)
                return;

            core.Settings.IsBuiltInErrorPageEnabled = false;
            core.Settings.AreDefaultScriptDialogsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.ContextMenuRequested += (_, e) =>
            {
                var deferral = e.GetDeferral();
                e.Handled = true;
                var completed = false;
                void CompleteOnce()
                {
                    if (completed) return;
                    completed = true;
                    try { deferral.Complete(); } catch { }
                }

                Dispatcher.BeginInvoke(() =>
                {
                    if (_closed)
                    {
                        CompleteOnce();
                        return;
                    }
                    try
                    {
                        var menu = new System.Windows.Controls.ContextMenu
                        {
                            PlacementTarget = PeekWebView,
                            Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint
                        };
                        menu.Items.Add(WebContextMenuHelper.CreateActionItem("Open in Tab", () =>
                        {
                            PromoteToTabRequested?.Invoke(this, _currentUrl);
                            Close();
                        }));
                        WebContextMenuHelper.AddSeparatorIfNeeded(menu.Items);
                        WebContextMenuHelper.PopulateNativeItems(
                            menu.Items,
                            e.MenuItems,
                            _app.Settings.SpellCheckingEnabled,
                            commandId => e.SelectedCommandId = commandId);
                        WebContextMenuHelper.TrimTrailingSeparators(menu.Items);
                        menu.Closed += (_, _) => CompleteOnce();
                        menu.IsOpen = true;
                    }
                    catch
                    {
                        CompleteOnce();
                    }
                });
            };
            await WebViewPrivacyPolicyService.ApplyCorePrivacyAndAdBlockBootstrapAsync(
                core, _app.EnvironmentManager, _app.Settings, _isPrivate, _app.IsDarkTheme);

            _auxSession = await WebViewPrivacyPolicyService.AttachAuxiliarySessionAsync(
                core, _app, _space, _isPrivate, () => _closed, "LinkPeek");

            PeekErrorView.RetryRequested += (_, retryUrl) =>
            {
                _hasActiveError = false;
                PeekErrorView.Visibility = Visibility.Collapsed;
                PeekWebView.Visibility = Visibility.Visible;
                PeekWebView.CoreWebView2?.Navigate(retryUrl);
            };
            PeekErrorView.GoBackRequested += (_, _) => Back_Click(this, new RoutedEventArgs());

            core.NavigationStarting += (_, e) =>
            {
                long navGen = System.Threading.Interlocked.Increment(ref _navigationGeneration);
                _downloadNavigation.BeginNavigation(navGen);
                _lastNavigatedUrl = e.Uri;
                _hasActiveError = false;
                PeekErrorView.Visibility = Visibility.Collapsed;
                PeekWebView.Visibility = Visibility.Visible;
            };
            core.DownloadStarting += (_, _) =>
            {
                if (_downloadNavigation.MarkDownloadStarting())
                    RecoverPeekFromDownloadAbort(core);
            };
            core.NavigationCompleted += (_, e) =>
            {
                long completedNavGen = System.Threading.Interlocked.Read(ref _navigationGeneration);
                if (e.IsSuccess)
                {
                    _downloadNavigation.OnNavigationSucceeded(completedNavGen);
                    _hasActiveError = false;
                    PeekErrorView.Visibility = Visibility.Collapsed;
                    PeekWebView.Visibility = Visibility.Visible;
                    return;
                }

                var failedUrl = !string.IsNullOrWhiteSpace(_lastNavigatedUrl) ? _lastNavigatedUrl : _currentUrl;
                switch (_downloadNavigation.EvaluateNavigationFailure(
                    completedNavGen,
                    e.WebErrorStatus,
                    e.HttpStatusCode,
                    hasPendingHttpsFallback: false))
                {
                    case DownloadNavigationFailureDecision.AbortedForDownload:
                        RecoverPeekFromDownloadAbort(core);
                        break;

                    case DownloadNavigationFailureDecision.Defer:
                        var deferToken = _downloadNavigation.BeginPendingFailure(completedNavGen);
                        _ = CompleteDeferredPeekFailureAsync(core, completedNavGen, e.WebErrorStatus, failedUrl, deferToken);
                        break;

                    case DownloadNavigationFailureDecision.ShowImmediately:
                        ShowPeekError(core, completedNavGen, e.WebErrorStatus, failedUrl);
                        break;
                }
            };
            core.SourceChanged += (_, _) =>
            {
                _currentUrl = core.Source;
                UrlText.Text = SearchEngineService.GetDisplayHost(_currentUrl);
                BackBtn.IsEnabled = core.CanGoBack;
                ForwardBtn.IsEnabled = core.CanGoForward;
            };
            core.DocumentTitleChanged += (_, _) =>
            {
                var host = SearchEngineService.GetDisplayHost(_currentUrl);
                UrlText.Text = string.IsNullOrWhiteSpace(core.DocumentTitle) ? host : $"{host} — {core.DocumentTitle}";
            };

            if (!WebViewPrivacyPolicyService.IsSafeHttpUrl(url) ||
                !Uri.TryCreate(url, UriKind.Absolute, out var targetUri))
            {
                return;
            }

            var cleanedUrl = WebViewPrivacyPolicyService.CleanNavigationUrl(targetUri.AbsoluteUri, _app.Settings, out _, out _);
            _lastNavigatedUrl = cleanedUrl;
            await _auxSession.NavigateInitialAsync(cleanedUrl);
        }
        catch (Exception ex)
        {
            _app.Storage.LogError("LinkPeekWindow.InitAsync", ex);
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e) => HandlePeekShortcut(e);
    private void PeekWebView_KeyDown(object sender, KeyEventArgs e) => HandlePeekShortcut(e);

    private void HandlePeekShortcut(KeyEventArgs e)
    {
        if (e.Handled)
            return;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
        else if (key == Key.O && Keyboard.Modifiers == ModifierKeys.Control)
        {
            PromoteToTabRequested?.Invoke(this, _currentUrl);
            Close();
            e.Handled = true;
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_hasActiveError)
        {
            var core = PeekWebView.CoreWebView2;
            if (core != null &&
                !string.IsNullOrEmpty(core.Source) &&
                !core.Source.Equals("about:blank", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(core.Source, _currentUrl, StringComparison.OrdinalIgnoreCase))
            {
                _hasActiveError = false;
                PeekErrorView.Visibility = Visibility.Collapsed;
                PeekWebView.Visibility = Visibility.Visible;
                _currentUrl = core.Source;
                UrlText.Text = string.IsNullOrWhiteSpace(core.DocumentTitle)
                    ? SearchEngineService.GetDisplayHost(core.Source)
                    : $"{SearchEngineService.GetDisplayHost(core.Source)} — {core.DocumentTitle}";
                BackBtn.IsEnabled = core.CanGoBack;
                ForwardBtn.IsEnabled = core.CanGoForward;
                return;
            }
            if (core?.CanGoBack == true)
            {
                _hasActiveError = false;
                PeekErrorView.Visibility = Visibility.Collapsed;
                PeekWebView.Visibility = Visibility.Visible;
                core.GoBack();
                return;
            }
            Close();
            return;
        }

        if (PeekWebView.CoreWebView2?.CanGoBack == true)
            PeekWebView.CoreWebView2.GoBack();
    }

    private void Forward_Click(object sender, RoutedEventArgs e)
    {
        if (PeekWebView.CoreWebView2?.CanGoForward == true)
        {
            _hasActiveError = false;
            PeekErrorView.Visibility = Visibility.Collapsed;
            PeekWebView.Visibility = Visibility.Visible;
            PeekWebView.CoreWebView2.GoForward();
        }
    }

    private void Reload_Click(object sender, RoutedEventArgs e)
    {
        if (_hasActiveError && !string.IsNullOrWhiteSpace(_currentUrl))
        {
            _hasActiveError = false;
            PeekErrorView.Visibility = Visibility.Collapsed;
            PeekWebView.Visibility = Visibility.Visible;
            PeekWebView.CoreWebView2?.Navigate(_currentUrl);
            return;
        }
        PeekWebView.CoreWebView2?.Reload();
    }

    private void OpenInTab_Click(object sender, RoutedEventArgs e)
    {
        PromoteToTabRequested?.Invoke(this, _currentUrl);
        Close();
    }

    private void SplitView_Click(object sender, RoutedEventArgs e)
    {
        PromoteToSplitRequested?.Invoke(this, _currentUrl);
        Close();
    }

    private void CopyUrl_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_currentUrl))
            Clipboard.SetText(_currentUrl);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private async Task CompleteDeferredPeekFailureAsync(
        CoreWebView2 core,
        long navGen,
        CoreWebView2WebErrorStatus status,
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

        if (_closed || !_downloadNavigation.TryConsumePendingFailure(navGen))
            return;

        ShowPeekError(core, navGen, status, failedUrl);
    }

    private void ShowPeekError(
        CoreWebView2 core,
        long navGen,
        CoreWebView2WebErrorStatus status,
        string failedUrl)
    {
        _downloadNavigation.MarkErrorShown(navGen, status);
        _currentUrl = failedUrl;
        _hasActiveError = true;
        PeekWebView.Visibility = Visibility.Collapsed;
        PeekErrorView.Visibility = Visibility.Visible;
        UrlText.Text = SearchEngineService.GetDisplayHost(failedUrl);
        var canGoBack = core.CanGoBack ||
                        (!string.IsNullOrEmpty(core.Source) &&
                         !core.Source.Equals("about:blank", StringComparison.OrdinalIgnoreCase) &&
                         !string.Equals(core.Source, failedUrl, StringComparison.OrdinalIgnoreCase));
        BackBtn.IsEnabled = canGoBack;
        PeekErrorView.ShowError(NavigationErrorFormatter.Format(status, failedUrl), canGoBack);
    }

    private void RecoverPeekFromDownloadAbort(CoreWebView2 core)
    {
        _hasActiveError = false;
        PeekErrorView.Visibility = Visibility.Collapsed;
        PeekWebView.Visibility = Visibility.Visible;

        if (string.IsNullOrEmpty(core.Source) || core.Source.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
        {
            Close();
            return;
        }

        _currentUrl = core.Source;
        var host = SearchEngineService.GetDisplayHost(core.Source);
        UrlText.Text = string.IsNullOrWhiteSpace(core.DocumentTitle) ? host : $"{host} — {core.DocumentTitle}";
        BackBtn.IsEnabled = core.CanGoBack;
        ForwardBtn.IsEnabled = core.CanGoForward;
    }
}
