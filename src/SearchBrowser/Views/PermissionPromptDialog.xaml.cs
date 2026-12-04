using System.Windows;
using Microsoft.Web.WebView2.Core;
using SearchBrowser.Helpers;
using SearchBrowser.Services;

namespace SearchBrowser.Views;

public partial class PermissionPromptDialog : Window
{
    public bool Allowed { get; private set; }
    public bool RememberDecision => RememberCheck.IsChecked == true;

    public PermissionPromptDialog(string host, CoreWebView2PermissionKind kind)
    {
        InitializeComponent();
        var displayHost = string.IsNullOrWhiteSpace(host) ? "This page" : host;
        PromptText.Text = $"{displayHost} wants to access {WebView2PermissionService.GetFriendlyName(kind)}.";
        Loaded += (_, _) => AnimationHelper.AnimateEntrance(DialogCardBorder, fromY: 8, fromScale: 0.955, ms: 155);
    }

    private void Block_Click(object sender, RoutedEventArgs e)
    {
        Allowed = false;
        DialogResult = true;
        Close();
    }

    private void Allow_Click(object sender, RoutedEventArgs e)
    {
        Allowed = true;
        DialogResult = true;
        Close();
    }
}
