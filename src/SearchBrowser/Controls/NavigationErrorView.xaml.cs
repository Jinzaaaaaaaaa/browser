using System.Windows;
using System.Windows.Controls;
using SearchBrowser.Helpers;
using SearchBrowser.Services;

namespace SearchBrowser.Controls;

/// <summary>
/// Search Browser-themed error and HTTPS-Only interstitial view shown instead of WebView2's Edge error pages.
/// </summary>
public partial class NavigationErrorView : UserControl
{
    private NavigationErrorInfo? _currentInfo;

    public event EventHandler<string>? RetryRequested;
    public event EventHandler? GoBackRequested;
    public event EventHandler<(string Host, string HttpUrl)>? AllowHttpRequested;

    public NavigationErrorView()
    {
        InitializeComponent();
    }

    public void ShowError(NavigationErrorInfo info, bool canGoBack)
    {
        _currentInfo = info;

        EyebrowText.Text = info.Eyebrow;
        ErrorCodeText.Text = info.ErrorCode;
        ErrorIconText.Text = info.IconGlyph;
        TitleText.Text = info.Title;
        DescriptionText.Text = info.Description;

        if (string.IsNullOrWhiteSpace(info.TargetUrl))
        {
            TargetUrlBorder.Visibility = Visibility.Collapsed;
            TargetUrlText.Text = string.Empty;
        }
        else
        {
            TargetUrlBorder.Visibility = Visibility.Visible;
            TargetUrlText.Text = info.TargetUrl;
            TargetUrlText.ToolTip = info.TargetUrl;
        }

        IconBadge.SetResourceReference(
            Border.BackgroundProperty,
            "BgElevatedBrush");
        ErrorIconText.SetResourceReference(
            TextBlock.ForegroundProperty,
            "TextPrimaryBrush");

        if (!string.IsNullOrWhiteSpace(info.SecondaryNote))
        {
            SecondaryNoteText.Text = info.SecondaryNote;
            SecondaryNoteBorder.Visibility = Visibility.Visible;
        }
        else
        {
            SecondaryNoteBorder.Visibility = Visibility.Collapsed;
            SecondaryNoteText.Text = string.Empty;
        }

        TipsList.ItemsSource = info.Tips;
        TipsList.Visibility = info.Tips.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        GoBackButton.Content = canGoBack ? "Go Back" : "New Tab";

        if (info.IsHttpsUpgradeWarning)
        {
            RetryButton.Visibility = Visibility.Collapsed;
            AllowHttpButton.Visibility = Visibility.Visible;
        }
        else
        {
            AllowHttpButton.Visibility = Visibility.Collapsed;
            RetryButton.Visibility = Visibility.Visible;
        }

        AnimationHelper.AnimateEntrance(ErrorCard, fromY: 8, fromScale: 0.985, ms: 160);
    }

    public void SetCanGoBack(bool canGoBack)
    {
        GoBackButton.Content = canGoBack ? "Go Back" : "New Tab";
    }

    private void Retry_Click(object sender, RoutedEventArgs e)
    {
        if (_currentInfo != null)
            RetryRequested?.Invoke(this, _currentInfo.TargetUrl);
    }

    private void GoBack_Click(object sender, RoutedEventArgs e)
    {
        GoBackRequested?.Invoke(this, EventArgs.Empty);
    }

    private void AllowHttp_Click(object sender, RoutedEventArgs e)
    {
        if (_currentInfo != null)
            AllowHttpRequested?.Invoke(this, (_currentInfo.Host, _currentInfo.TargetUrl));
    }
}
