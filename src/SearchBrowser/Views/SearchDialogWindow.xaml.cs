using System.Windows;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using SearchBrowser.Helpers;
using SearchBrowser.Services;

namespace SearchBrowser.Views;

public enum SearchDialogOutcome
{
    Primary,
    Secondary,
    Tertiary,
    Cancelled
}

/// <summary>
/// Unified monochrome Search Browser modal dialog replacing Win32 MessageBoxes and Edge WebView2 popups.
/// </summary>
public partial class SearchDialogWindow : Window
{
    public sealed class ClientCertificateItem
    {
        public required CoreWebView2ClientCertificate Certificate { get; init; }
        public required string DisplayTitle { get; init; }
        public required string DisplayDetails { get; init; }
    }

    public SearchDialogOutcome Outcome { get; private set; } = SearchDialogOutcome.Cancelled;
    public string InputText => PromptInputBox.Text;
    public string AuthUserName => AuthUsernameBox.Text;
    public string AuthPassword => AuthPasswordBox.Password;
    public CoreWebView2ClientCertificate? SelectedCertificate =>
        (CertListBox.SelectedItem as ClientCertificateItem)?.Certificate;

    private SearchDialogWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => AnimationHelper.AnimateEntrance(DialogCardBorder, fromY: 8, fromScale: 0.96, ms: 150);
    }

    private static bool IsDarkActive()
    {
        if (Application.Current is App app)
            return app.IsDarkTheme;
        return true;
    }

    private static Window? ResolveOwner(Window? owner)
    {
        if (owner != null && owner.IsLoaded && owner.IsVisible)
            return owner;

        if (Application.Current?.Windows is { } windows)
        {
            foreach (Window w in windows)
            {
                if (w.IsActive && w.IsVisible)
                    return w;
            }
            if (Application.Current.MainWindow is { IsVisible: true } main)
                return main;
        }
        return null;
    }

    private void ConfigureChrome(Window? owner)
    {
        var resolved = ResolveOwner(owner);
        if (resolved != null)
        {
            Owner = resolved;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        Loaded += (_, _) => Win32WindowHelper.ApplyWindowChromeEffects(this, IsDarkActive());
    }

    public static void ShowNotice(
        Window? owner,
        string title,
        string message,
        string eyebrow = "SEARCH BROWSER",
        string iconGlyph = "\uE946",
        string buttonLabel = "OK",
        string? origin = null)
    {
        var dlg = new SearchDialogWindow();
        dlg.ConfigureChrome(owner);
        dlg.ApplyHeader(eyebrow, iconGlyph, title, message, origin);
        dlg.PrimaryButton.Content = buttonLabel;
        dlg.ShowDialog();
    }

    public static bool Confirm(
        Window? owner,
        string title,
        string message,
        string confirmLabel = "Confirm",
        string cancelLabel = "Cancel",
        string eyebrow = "CONFIRMATION",
        string iconGlyph = "\uE7BA",
        bool isWarning = false,
        string? origin = null)
    {
        var dlg = new SearchDialogWindow();
        dlg.ConfigureChrome(owner);
        dlg.ApplyHeader(eyebrow, iconGlyph, title, message, origin);
        dlg.SecondaryButton.Content = cancelLabel;
        dlg.SecondaryButton.Visibility = Visibility.Visible;
        dlg.PrimaryButton.Content = confirmLabel;
        if (isWarning)
            dlg.HeaderIcon.Text = "\uE7BA";
        return dlg.ShowDialog() == true && dlg.Outcome == SearchDialogOutcome.Primary;
    }

    public static SearchDialogOutcome ChooseThreeWay(
        Window? owner,
        string title,
        string message,
        string primaryLabel,
        string secondaryLabel,
        string tertiaryLabel = "Cancel",
        string eyebrow = "SEARCH BROWSER",
        string iconGlyph = "\uE946")
    {
        var dlg = new SearchDialogWindow();
        dlg.ConfigureChrome(owner);
        dlg.ApplyHeader(eyebrow, iconGlyph, title, message, null);
        dlg.TertiaryButton.Content = tertiaryLabel;
        dlg.TertiaryButton.Visibility = Visibility.Visible;
        dlg.SecondaryButton.Content = secondaryLabel;
        dlg.SecondaryButton.Visibility = Visibility.Visible;
        dlg.PrimaryButton.Content = primaryLabel;
        dlg.ShowDialog();
        return dlg.Outcome;
    }

    public static (bool Accepted, string Text) PromptInput(
        Window? owner,
        string title,
        string message,
        string defaultText = "",
        string eyebrow = "PAGE PROMPT",
        string? origin = null)
    {
        var dlg = new SearchDialogWindow();
        dlg.ConfigureChrome(owner);
        dlg.ApplyHeader(eyebrow, "\uE70F", title, message, origin);
        dlg.PromptInputBox.Text = defaultText;
        dlg.PromptInputBox.Visibility = Visibility.Visible;
        dlg.SecondaryButton.Content = "Cancel";
        dlg.SecondaryButton.Visibility = Visibility.Visible;
        dlg.PrimaryButton.Content = "OK";
        dlg.Loaded += (_, _) =>
        {
            dlg.PromptInputBox.Focus();
            dlg.PromptInputBox.SelectAll();
        };

        var ok = dlg.ShowDialog() == true && dlg.Outcome == SearchDialogOutcome.Primary;
        return (ok, dlg.InputText);
    }

    public static (bool Accepted, string UserName, string Password) PromptBasicAuth(
        Window? owner,
        string host,
        string challenge)
    {
        var dlg = new SearchDialogWindow();
        dlg.ConfigureChrome(owner);
        var message = string.IsNullOrWhiteSpace(challenge)
            ? $"Enter your username and password for {host}."
            : $"Enter your username and password for {host}.\n{challenge}";
        dlg.ApplyHeader("AUTHENTICATION", "\uE72E", "Sign in required", message, host);
        dlg.AuthPanel.Visibility = Visibility.Visible;
        dlg.SecondaryButton.Content = "Cancel";
        dlg.SecondaryButton.Visibility = Visibility.Visible;
        dlg.PrimaryButton.Content = "Sign In";
        dlg.Loaded += (_, _) => dlg.AuthUsernameBox.Focus();

        var ok = dlg.ShowDialog() == true && dlg.Outcome == SearchDialogOutcome.Primary;
        return (ok, dlg.AuthUserName, dlg.AuthPassword);
    }

    public static (bool Accepted, CoreWebView2ClientCertificate? Certificate) SelectClientCertificate(
        Window? owner,
        string host,
        IReadOnlyList<CoreWebView2ClientCertificate> certificates)
    {
        var dlg = new SearchDialogWindow();
        dlg.ConfigureChrome(owner);

        if (certificates.Count == 0)
        {
            dlg.ApplyHeader("CLIENT CERTIFICATE", "\uE72E", "No matching certificate",
                $"{host} requested a client certificate, but no matching certificates were found on this device.", host);
            dlg.SecondaryButton.Content = "Cancel";
            dlg.SecondaryButton.Visibility = Visibility.Visible;
            dlg.PrimaryButton.Content = "Continue Without Certificate";
            var okEmpty = dlg.ShowDialog() == true && dlg.Outcome == SearchDialogOutcome.Primary;
            return (okEmpty, null);
        }

        var items = certificates.Select(c =>
        {
            var title = string.IsNullOrWhiteSpace(c.DisplayName) ? c.Subject : c.DisplayName;
            var expiry = c.ValidTo.ToLocalTime().ToString("yyyy-MM-dd");
            var issuer = string.IsNullOrWhiteSpace(c.Issuer) ? "Unknown issuer" : c.Issuer;
            return new ClientCertificateItem
            {
                Certificate = c,
                DisplayTitle = string.IsNullOrWhiteSpace(title) ? "Client Certificate" : title,
                DisplayDetails = $"{issuer} · Expires {expiry}"
            };
        }).ToList();

        dlg.ApplyHeader("CLIENT CERTIFICATE", "\uE72E", "Select a certificate",
            $"{host} requested a client certificate to verify your identity.", host);
        dlg.CertListBox.ItemsSource = items;
        dlg.CertListBox.SelectedIndex = 0;
        dlg.CertListBox.Visibility = Visibility.Visible;
        dlg.SecondaryButton.Content = "Cancel";
        dlg.SecondaryButton.Visibility = Visibility.Visible;
        dlg.PrimaryButton.Content = "Use Certificate";

        var ok = dlg.ShowDialog() == true && dlg.Outcome == SearchDialogOutcome.Primary;
        return (ok, dlg.SelectedCertificate);
    }

    private void ApplyHeader(string eyebrow, string iconGlyph, string title, string message, string? origin)
    {
        EyebrowText.Text = eyebrow;
        HeaderIcon.Text = iconGlyph;
        TitleText.Text = title;
        MessageText.Text = message;

        if (string.IsNullOrWhiteSpace(origin))
        {
            OriginBadge.Visibility = Visibility.Collapsed;
        }
        else
        {
            OriginText.Text = origin;
            OriginBadge.Visibility = Visibility.Visible;
        }
    }

    private void Primary_Click(object sender, RoutedEventArgs e)
    {
        Outcome = SearchDialogOutcome.Primary;
        DialogResult = true;
        Close();
    }

    private void Secondary_Click(object sender, RoutedEventArgs e)
    {
        Outcome = SearchDialogOutcome.Secondary;
        DialogResult = true;
        Close();
    }

    private void Tertiary_Click(object sender, RoutedEventArgs e)
    {
        Outcome = SearchDialogOutcome.Tertiary;
        DialogResult = true;
        Close();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Outcome = SearchDialogOutcome.Cancelled;
            DialogResult = false;
            Close();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter &&
                 CertListBox.Visibility != Visibility.Visible &&
                 Keyboard.FocusedElement is not System.Windows.Controls.Button)
        {
            Outcome = SearchDialogOutcome.Primary;
            DialogResult = true;
            Close();
            e.Handled = true;
        }
    }
}
