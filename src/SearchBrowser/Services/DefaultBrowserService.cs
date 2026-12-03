using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace SearchBrowser.Services;

/// <summary>
/// Registers Search Browser under HKCU as a Windows browser handler and parses launch URL arguments.
/// </summary>
public static class DefaultBrowserService
{
    private const string AppName = "Xer";
    private const string LegacyAppName = "Search Browser";
    private const string HtmlProgId = "SearchBrowserHTML";
    private const string UrlProgId = "SearchBrowserURL";
    private const string StartMenuClientKey = @"Software\Clients\StartMenuInternet\Xer";
    private const string LegacyStartMenuClientKey = @"Software\Clients\StartMenuInternet\Search Browser";
    private const string RegisteredAppsKey = @"Software\RegisteredApplications";

    private static readonly string[] FileExtensions =
    [
        ".htm", ".html", ".shtml", ".xhtml", ".webp", ".svg", ".pdf"
    ];

    public static bool IsRegistered()
    {
        try
        {
            using var regApps = Registry.CurrentUser.OpenSubKey(RegisteredAppsKey, writable: false);
            return regApps?.GetValue(AppName) is string val && !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public static void RegisterAsBrowser(string exePath, string? iconPath = null)
    {
        var resolvedIcon = !string.IsNullOrWhiteSpace(iconPath) && File.Exists(iconPath)
            ? $"{iconPath},0"
            : $"{exePath},0";
        var openCommand = $"\"{exePath}\" \"%1\"";

        // File ProgId
        using (var htmlKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{HtmlProgId}"))
        {
            htmlKey.SetValue(null, "Xer HTML Document");
            using var iconKey = htmlKey.CreateSubKey("DefaultIcon");
            iconKey.SetValue(null, resolvedIcon);
            using var cmdKey = htmlKey.CreateSubKey(@"shell\open\command");
            cmdKey.SetValue(null, openCommand);
        }

        // URL ProgId
        using (var urlKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{UrlProgId}"))
        {
            urlKey.SetValue(null, "Xer URL");
            urlKey.SetValue("URL Protocol", string.Empty);
            using var iconKey = urlKey.CreateSubKey("DefaultIcon");
            iconKey.SetValue(null, resolvedIcon);
            using var cmdKey = urlKey.CreateSubKey(@"shell\open\command");
            cmdKey.SetValue(null, openCommand);
        }

        // StartMenuInternet Capabilities
        using (var clientKey = Registry.CurrentUser.CreateSubKey(StartMenuClientKey))
        {
            clientKey.SetValue(null, AppName);
            using var defIcon = clientKey.CreateSubKey("DefaultIcon");
            defIcon.SetValue(null, resolvedIcon);
            using var cmdKey = clientKey.CreateSubKey(@"shell\open\command");
            cmdKey.SetValue(null, $"\"{exePath}\"");

            using var capKey = clientKey.CreateSubKey("Capabilities");
            capKey.SetValue("ApplicationName", AppName);
            capKey.SetValue("ApplicationDescription", "Lightweight local-first minimalist browser for Windows.");
            capKey.SetValue("ApplicationIcon", resolvedIcon);

            using var fileAssoc = capKey.CreateSubKey("FileAssociations");
            foreach (var ext in FileExtensions)
                fileAssoc.SetValue(ext, HtmlProgId);

            using var urlAssoc = capKey.CreateSubKey("URLAssociations");
            urlAssoc.SetValue("http", UrlProgId);
            urlAssoc.SetValue("https", UrlProgId);
        }

        // Register in RegisteredApplications and remove stale legacy registration if present
        using (var regApps = Registry.CurrentUser.CreateSubKey(RegisteredAppsKey))
        {
            regApps.SetValue(AppName, $@"{StartMenuClientKey}\Capabilities");
            regApps.DeleteValue(LegacyAppName, throwOnMissingValue: false);
        }
        try { Registry.CurrentUser.DeleteSubKeyTree(LegacyStartMenuClientKey, throwOnMissingSubKey: false); } catch { }
    }

    public static void UnregisterBrowser()
    {
        try
        {
            using var regApps = Registry.CurrentUser.OpenSubKey(RegisteredAppsKey, writable: true);
            regApps?.DeleteValue(AppName, throwOnMissingValue: false);
            regApps?.DeleteValue(LegacyAppName, throwOnMissingValue: false);
        }
        catch { }

        try { Registry.CurrentUser.DeleteSubKeyTree(StartMenuClientKey, throwOnMissingSubKey: false); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(LegacyStartMenuClientKey, throwOnMissingSubKey: false); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\{HtmlProgId}", throwOnMissingSubKey: false); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\{UrlProgId}", throwOnMissingSubKey: false); } catch { }
    }

    public static void OpenWindowsDefaultAppsSettings()
    {
        Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true });
    }

    public static string? ExtractLaunchUrlFromArgs(string[]? args)
    {
        if (args == null || args.Length == 0)
            return null;

        foreach (var raw in args)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            var trimmed = raw.Trim().Trim('"');
            if (trimmed.StartsWith('-'))
                continue;

            if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed;
            }

            if (Path.IsPathRooted(trimmed) && File.Exists(trimmed))
            {
                try
                {
                    return new Uri(trimmed).AbsoluteUri;
                }
                catch
                {
                    // Ignore invalid path
                }
            }
        }

        return null;
    }
}
