using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using Microsoft.Web.WebView2.Core;
using SearchBrowser.Helpers;
using SearchBrowser.Models;
using SearchBrowser.Services;

namespace SearchBrowser.Views;

public partial class PiPWindow : Window
{
    private readonly App _app;
    private readonly Space _space;
    private readonly bool _isPrivate;
    private bool _dimmed;
    private bool _closed;
    private WebViewPrivacyPolicyService.AuxiliaryWebViewSession? _auxSession;

    public string CurrentUrl { get; private set; }
    public event EventHandler<string>? ReturnToTabRequested;

    public PiPWindow(App app, Space space, string url, string title, bool isPrivate = false)
    {
        InitializeComponent();
        _app = app;
        _space = space;
        _isPrivate = isPrivate;
        CurrentUrl = url;
        TitleText.Text = string.IsNullOrWhiteSpace(title) ? "Picture-in-Picture" : title;

        Loaded += async (_, _) =>
        {
            Win32WindowHelper.ApplyWindowChromeEffects(this, _app.IsDarkTheme);
            AnimationHelper.AnimateEntrance(PipRootBorder, fromY: 8, fromScale: 0.96, ms: 155);
            await InitAsync(url);
        };

        Closed += (_, _) =>
        {
            _closed = true;
            _auxSession?.Dispose();
            _auxSession = null;
            PipWebView.Dispose();
        };
    }

    private async Task InitAsync(string url)
    {
        try
        {
            await WebViewPrivacyPolicyService.EnsureInitializedWithSpaceEnvironmentAsync(
                PipWebView, _app.EnvironmentManager, _space, _isPrivate);

            if (_closed || PipWebView.CoreWebView2 == null)
                return;

            var core = PipWebView.CoreWebView2;
            core.Settings.IsBuiltInErrorPageEnabled = false;
            core.Settings.AreDefaultScriptDialogsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;

            await WebViewPrivacyPolicyService.ApplyCorePrivacyAndAdBlockBootstrapAsync(
                core, _app.EnvironmentManager, _app.Settings, _isPrivate, _app.IsDarkTheme);

            _auxSession = await WebViewPrivacyPolicyService.AttachAuxiliarySessionAsync(
                core, _app, _space, _isPrivate, () => _closed, "PiP");

            PipErrorView.RetryRequested += (_, retryUrl) =>
            {
                PipErrorView.Visibility = Visibility.Collapsed;
                PipWebView.Visibility = Visibility.Visible;
                PipWebView.CoreWebView2?.Navigate(retryUrl);
            };
            PipErrorView.GoBackRequested += (_, _) =>
            {
                if (PipWebView.CoreWebView2?.CanGoBack == true)
                {
                    PipErrorView.Visibility = Visibility.Collapsed;
                    PipWebView.Visibility = Visibility.Visible;
                    PipWebView.CoreWebView2.GoBack();
                }
                else
                {
                    Close();
                }
            };
            core.NavigationStarting += (_, _) =>
            {
                PipErrorView.Visibility = Visibility.Collapsed;
                PipWebView.Visibility = Visibility.Visible;
            };
            core.NavigationCompleted += (_, e) =>
            {
                if (!e.IsSuccess && NavigationErrorFormatter.ShouldShowErrorPage(e.WebErrorStatus, e.HttpStatusCode))
                {
                    PipWebView.Visibility = Visibility.Collapsed;
                    PipErrorView.Visibility = Visibility.Visible;
                    PipErrorView.ShowError(NavigationErrorFormatter.Format(e.WebErrorStatus, CurrentUrl), core.CanGoBack);
                }
            };

            core.DocumentTitleChanged += (_, _) =>
            {
                if (!string.IsNullOrWhiteSpace(core.DocumentTitle))
                    TitleText.Text = core.DocumentTitle;
            };
            core.SourceChanged += (_, _) =>
            {
                CurrentUrl = core.Source;
            };
            if (WebViewPrivacyPolicyService.IsSafeHttpUrl(url))
            {
                var cleanedUrl = WebViewPrivacyPolicyService.CleanNavigationUrl(url, _app.Settings, out _, out _);
                await _auxSession.NavigateInitialAsync(cleanedUrl);
            }
        }
        catch (Exception ex)
        {
            _app.Storage.LogError("PiPWindow.InitAsync", ex);
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void Return_Click(object sender, RoutedEventArgs e)
    {
        ReturnToTabRequested?.Invoke(this, CurrentUrl);
        Close();
    }

    private void Opacity_Click(object sender, RoutedEventArgs e)
    {
        _dimmed = !_dimmed;
        var targetOpacity = _dimmed ? 0.78 : 1.0;
        if (MotionSettings.IsMotionEnabled())
        {
            BeginAnimation(OpacityProperty, new DoubleAnimation(targetOpacity, new Duration(TimeSpan.FromMilliseconds(160)))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
        }
        else
        {
            BeginAnimation(OpacityProperty, null);
            Opacity = targetOpacity;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
