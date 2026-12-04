using Microsoft.Web.WebView2.Core;

namespace SearchBrowser.Services;

public static class WebView2PermissionService
{
    public static bool CanRequestPermission(string? requestUri, string? topLevelUri,
        CoreWebView2PermissionKind kind, bool isUserInitiated, bool isForeground)
    {
        var origin = PermissionService.NormalizeOrigin(requestUri);
        return isForeground && origin != null &&
               string.Equals(origin, PermissionService.NormalizeOrigin(topLevelUri), StringComparison.OrdinalIgnoreCase) &&
               (isUserInitiated || kind is CoreWebView2PermissionKind.Microphone or
                   CoreWebView2PermissionKind.Camera or CoreWebView2PermissionKind.Autoplay);
    }

    public static string GetFriendlyName(CoreWebView2PermissionKind kind) => kind switch
    {
        CoreWebView2PermissionKind.Camera => "Camera",
        CoreWebView2PermissionKind.Microphone => "Microphone",
        CoreWebView2PermissionKind.Geolocation => "Location",
        CoreWebView2PermissionKind.Notifications => "Notifications",
        CoreWebView2PermissionKind.OtherSensors => "Motion & Sensors",
        CoreWebView2PermissionKind.ClipboardRead => "Clipboard",
        CoreWebView2PermissionKind.MultipleAutomaticDownloads => "Automatic Downloads",
        CoreWebView2PermissionKind.FileReadWrite => "File Read/Write",
        CoreWebView2PermissionKind.Autoplay => "Media Autoplay",
        CoreWebView2PermissionKind.LocalFonts => "Local Fonts",
        CoreWebView2PermissionKind.MidiSystemExclusiveMessages => "MIDI Devices",
        CoreWebView2PermissionKind.WindowManagement => "Window Management",
        CoreWebView2PermissionKind.PersistentStorage => "Persistent Storage",
        _ => kind.ToString()
    };
}
