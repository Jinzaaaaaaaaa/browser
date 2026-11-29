using Microsoft.Web.WebView2.Core;

namespace SearchBrowser.Services;

/// <summary>
/// Structured display details for a failed WebView2 navigation or HTTPS-Only fallback prompt.
/// </summary>
public sealed record NavigationErrorInfo(
    string Eyebrow,
    string Title,
    string Description,
    string ErrorCode,
    string IconGlyph,
    bool IsWarningAccent,
    bool IsHttpsUpgradeWarning,
    string TargetUrl,
    string Host,
    string? SecondaryNote,
    IReadOnlyList<string> Tips);

/// <summary>
/// Maps WebView2 navigation failures and HTTPS-Only fallback states into Search Browser UI copy.
/// </summary>
public static class NavigationErrorFormatter
{
    public static bool IsHttpsUpgradeFailure(CoreWebView2WebErrorStatus status) => status is
        CoreWebView2WebErrorStatus.CertificateCommonNameIsIncorrect or
        CoreWebView2WebErrorStatus.CertificateExpired or
        CoreWebView2WebErrorStatus.ClientCertificateContainsErrors or
        CoreWebView2WebErrorStatus.CertificateRevoked or
        CoreWebView2WebErrorStatus.CertificateIsInvalid or
        CoreWebView2WebErrorStatus.CannotConnect or
        CoreWebView2WebErrorStatus.ConnectionReset or
        CoreWebView2WebErrorStatus.ConnectionAborted or
        CoreWebView2WebErrorStatus.Timeout or
        CoreWebView2WebErrorStatus.ServerUnreachable;

    public static bool ShouldShowErrorPage(
        CoreWebView2WebErrorStatus status,
        int httpStatusCode,
        bool downloadStarted = false)
    {
        if (downloadStarted && status is CoreWebView2WebErrorStatus.ConnectionAborted or CoreWebView2WebErrorStatus.OperationCanceled)
            return false;

        if (status is CoreWebView2WebErrorStatus.OperationCanceled or
            CoreWebView2WebErrorStatus.ValidAuthenticationCredentialsRequired or
            CoreWebView2WebErrorStatus.ValidProxyAuthenticationRequired)
        {
            return false;
        }

        // e.g. window.stop() after receiving an HTTP 2xx response
        if (status == CoreWebView2WebErrorStatus.ConnectionAborted && httpStatusCode is >= 200 and < 300)
            return false;

        // Let sites render their own 4xx/5xx HTML error pages instead of masking them
        if (status == CoreWebView2WebErrorStatus.Unknown && httpStatusCode >= 200)
            return false;

        return true;
    }

    public static NavigationErrorInfo Format(
        CoreWebView2WebErrorStatus status,
        string targetUrl,
        bool isHttpsUpgradeWarning = false)
    {
        var host = ResolveDisplayHost(targetUrl);
        var errorCode = MapErrorCode(status);

        if (isHttpsUpgradeWarning)
        {
            return new NavigationErrorInfo(
                Eyebrow: "HTTPS-ONLY MODE",
                Title: "Secure connection unavailable",
                Description: $"Search Browser couldn't establish an encrypted HTTPS connection to {host}.",
                ErrorCode: errorCode,
                IconGlyph: "\uE72E",
                IsWarningAccent: true,
                IsHttpsUpgradeWarning: true,
                TargetUrl: targetUrl,
                Host: host,
                SecondaryNote: $"Continuing over unencrypted HTTP will allow HTTP for {host}. Data sent to or from this site won't be encrypted.",
                Tips: []);
        }

        return status switch
        {
            CoreWebView2WebErrorStatus.Timeout => new NavigationErrorInfo(
                Eyebrow: "CONNECTION TIMED OUT",
                Title: "Can't reach this page",
                Description: $"{host} took too long to respond.",
                ErrorCode: errorCode,
                IconGlyph: "\uE774",
                IsWarningAccent: false,
                IsHttpsUpgradeWarning: false,
                TargetUrl: targetUrl,
                Host: host,
                SecondaryNote: null,
                Tips:
                [
                    "Check your internet connection or VPN",
                    "The server or custom port may currently be offline",
                    "Try reloading the page in a moment"
                ]),

            CoreWebView2WebErrorStatus.HostNameNotResolved => new NavigationErrorInfo(
                Eyebrow: "DNS LOOKUP FAILED",
                Title: "Site can't be reached",
                Description: $"Could not find the server address for {host}.",
                ErrorCode: errorCode,
                IconGlyph: "\uE774",
                IsWarningAccent: false,
                IsHttpsUpgradeWarning: false,
                TargetUrl: targetUrl,
                Host: host,
                SecondaryNote: null,
                Tips:
                [
                    "Check the web address for typos",
                    "Verify your network connection and DNS / DoH settings",
                    "Try reloading the page"
                ]),

            CoreWebView2WebErrorStatus.Disconnected => new NavigationErrorInfo(
                Eyebrow: "NO INTERNET",
                Title: "You're offline",
                Description: "Your device isn't connected to the internet right now.",
                ErrorCode: errorCode,
                IconGlyph: "\uE7BA",
                IsWarningAccent: true,
                IsHttpsUpgradeWarning: false,
                TargetUrl: targetUrl,
                Host: host,
                SecondaryNote: null,
                Tips:
                [
                    "Check your Wi-Fi, Ethernet, or mobile hotspot connection",
                    "Reconnect and click Try Again"
                ]),

            CoreWebView2WebErrorStatus.CannotConnect or
            CoreWebView2WebErrorStatus.ServerUnreachable => new NavigationErrorInfo(
                Eyebrow: "CONNECTION FAILED",
                Title: "Can't reach this page",
                Description: $"{host} refused the connection or is currently unreachable.",
                ErrorCode: errorCode,
                IconGlyph: "\uE774",
                IsWarningAccent: false,
                IsHttpsUpgradeWarning: false,
                TargetUrl: targetUrl,
                Host: host,
                SecondaryNote: null,
                Tips:
                [
                    "Verify the server or port is running and accessible",
                    "Check firewall, proxy, or VPN rules",
                    "Try again later"
                ]),

            CoreWebView2WebErrorStatus.ConnectionReset or
            CoreWebView2WebErrorStatus.ConnectionAborted => new NavigationErrorInfo(
                Eyebrow: "CONNECTION INTERRUPTED",
                Title: "Connection was interrupted",
                Description: $"The connection to {host} was reset before the page finished loading.",
                ErrorCode: errorCode,
                IconGlyph: "\uE7BA",
                IsWarningAccent: false,
                IsHttpsUpgradeWarning: false,
                TargetUrl: targetUrl,
                Host: host,
                SecondaryNote: null,
                Tips:
                [
                    "Reload the page to try connecting again",
                    "Check if a proxy, firewall, or network change interrupted the request"
                ]),

            CoreWebView2WebErrorStatus.CertificateCommonNameIsIncorrect or
            CoreWebView2WebErrorStatus.CertificateExpired or
            CoreWebView2WebErrorStatus.ClientCertificateContainsErrors or
            CoreWebView2WebErrorStatus.CertificateRevoked or
            CoreWebView2WebErrorStatus.CertificateIsInvalid => new NavigationErrorInfo(
                Eyebrow: "SECURITY WARNING",
                Title: "Your connection isn't private",
                Description: $"{host} presented a security certificate that couldn't be verified.",
                ErrorCode: errorCode,
                IconGlyph: "\uE72E",
                IsWarningAccent: true,
                IsHttpsUpgradeWarning: false,
                TargetUrl: targetUrl,
                Host: host,
                SecondaryNote: "Attackers or misconfigured servers may cause certificate errors. Verify your system clock and the site address before continuing.",
                Tips:
                [
                    "Confirm your computer's date and time are accurate",
                    "Check whether a captive portal or proxy is intercepting HTTPS"
                ]),

            CoreWebView2WebErrorStatus.RedirectFailed => new NavigationErrorInfo(
                Eyebrow: "REDIRECT ERROR",
                Title: "Page isn't redirecting properly",
                Description: $"{host} redirected the request too many times or to an invalid destination.",
                ErrorCode: errorCode,
                IconGlyph: "\uE7BA",
                IsWarningAccent: false,
                IsHttpsUpgradeWarning: false,
                TargetUrl: targetUrl,
                Host: host,
                SecondaryNote: null,
                Tips:
                [
                    "Try clearing cookies for this site if the loop persists",
                    "Try reloading the page"
                ]),

            CoreWebView2WebErrorStatus.ErrorHttpInvalidServerResponse => new NavigationErrorInfo(
                Eyebrow: "INVALID RESPONSE",
                Title: "Page isn't working",
                Description: $"{host} sent an invalid or unreadable response.",
                ErrorCode: errorCode,
                IconGlyph: "\uE7BA",
                IsWarningAccent: false,
                IsHttpsUpgradeWarning: false,
                TargetUrl: targetUrl,
                Host: host,
                SecondaryNote: null,
                Tips:
                [
                    "The remote server may be misconfigured or temporarily overloaded",
                    "Try reloading the page later"
                ]),

            _ => new NavigationErrorInfo(
                Eyebrow: "PAGE LOAD ERROR",
                Title: "Can't reach this page",
                Description: $"Search Browser couldn't load {host}.",
                ErrorCode: errorCode,
                IconGlyph: "\uE7BA",
                IsWarningAccent: false,
                IsHttpsUpgradeWarning: false,
                TargetUrl: targetUrl,
                Host: host,
                SecondaryNote: null,
                Tips:
                [
                    "Check your internet connection",
                    "Try reloading the page"
                ])
        };
    }

    public static NavigationErrorInfo FormatProcessCrash(string targetUrl)
    {
        var host = ResolveDisplayHost(targetUrl);
        return new NavigationErrorInfo(
            Eyebrow: "TAB PROCESS ENDED",
            Title: "This tab ran into a problem",
            Description: $"The page process for {host} stopped unexpectedly.",
            ErrorCode: "STATUS_CRASHED",
            IconGlyph: "\uE7BA",
            IsWarningAccent: true,
            IsHttpsUpgradeWarning: false,
            TargetUrl: targetUrl,
            Host: host,
            SecondaryNote: null,
            Tips:
            [
                "Click Try Again to reload the page in a fresh process"
            ]);
    }

    public static string MapErrorCode(CoreWebView2WebErrorStatus status) => status switch
    {
        CoreWebView2WebErrorStatus.CertificateCommonNameIsIncorrect => "ERR_CERT_COMMON_NAME_INVALID",
        CoreWebView2WebErrorStatus.CertificateExpired => "ERR_CERT_DATE_INVALID",
        CoreWebView2WebErrorStatus.ClientCertificateContainsErrors => "ERR_BAD_SSL_CLIENT_AUTH_CERT",
        CoreWebView2WebErrorStatus.CertificateRevoked => "ERR_CERT_REVOKED",
        CoreWebView2WebErrorStatus.CertificateIsInvalid => "ERR_CERT_AUTHORITY_INVALID",
        CoreWebView2WebErrorStatus.ServerUnreachable => "ERR_ADDRESS_UNREACHABLE",
        CoreWebView2WebErrorStatus.Timeout => "ERR_CONNECTION_TIMED_OUT",
        CoreWebView2WebErrorStatus.ErrorHttpInvalidServerResponse => "ERR_INVALID_RESPONSE",
        CoreWebView2WebErrorStatus.ConnectionAborted => "ERR_CONNECTION_ABORTED",
        CoreWebView2WebErrorStatus.ConnectionReset => "ERR_CONNECTION_RESET",
        CoreWebView2WebErrorStatus.Disconnected => "ERR_INTERNET_DISCONNECTED",
        CoreWebView2WebErrorStatus.CannotConnect => "ERR_CONNECTION_REFUSED",
        CoreWebView2WebErrorStatus.HostNameNotResolved => "ERR_NAME_NOT_RESOLVED",
        CoreWebView2WebErrorStatus.OperationCanceled => "ERR_ABORTED",
        CoreWebView2WebErrorStatus.RedirectFailed => "ERR_TOO_MANY_REDIRECTS",
        CoreWebView2WebErrorStatus.ValidAuthenticationCredentialsRequired => "ERR_HTTP_401_UNAUTHORIZED",
        CoreWebView2WebErrorStatus.ValidProxyAuthenticationRequired => "ERR_PROXY_AUTH_REQUESTED",
        _ => "ERR_FAILED"
    };

    private static string ResolveDisplayHost(string targetUrl)
    {
        if (Uri.TryCreate(targetUrl, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
            return uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";

        return string.IsNullOrWhiteSpace(targetUrl) ? "this site" : targetUrl;
    }
}
