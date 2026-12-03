using System.Diagnostics;
using System.IO;
using System.Windows;
using SearchBrowser.Views;
using System.Windows.Media;

namespace SearchBrowser.Helpers;

/// <summary>
/// Shared WPF visual-tree, resource-lookup, and executable-download helpers for window chrome.
/// </summary>
public static class UiShellHelper
{
    private static readonly HashSet<string> ExecutableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".bat", ".cmd", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh",
        ".msc", ".scr", ".pif", ".cpl", ".hta", ".ps1", ".psm1", ".com", ".msi", ".msp"
    };

    public static DependencyObject? GetParent(DependencyObject? current) => current switch
    {
        Visual or System.Windows.Media.Media3D.Visual3D => VisualTreeHelper.GetParent(current),
        FrameworkContentElement fce => fce.Parent ?? ContentOperations.GetParent(fce),
        ContentElement ce => ContentOperations.GetParent(ce),
        not null => LogicalTreeHelper.GetParent(current),
        null => null
    };

    public static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current != null)
        {
            if (current is T match)
                return match;

            current = GetParent(current);
        }

        return null;
    }

    public static Brush GetResourceBrush(FrameworkElement element, string resourceKey, Brush fallback)
        => element.TryFindResource(resourceKey) as Brush ?? fallback;

    public static void OpenDownloadedFileWithPrompt(
        Window owner,
        string? path,
        Action<string, Exception>? logError,
        string logContext)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return;

        var ext = Path.GetExtension(path);
        if (ExecutableExtensions.Contains(ext))
        {
            if (!SearchDialogWindow.Confirm(
                    owner,
                    "Open executable file?",
                    $"\"{Path.GetFileName(path)}\" is an executable file which can run code on your computer.\n\nAre you sure you want to open it?",
                    confirmLabel: "Open File",
                    cancelLabel: "Cancel",
                    eyebrow: "EXECUTABLE FILE WARNING",
                    isWarning: true))
                return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            logError?.Invoke(logContext, ex);
        }
    }
}
