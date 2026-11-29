using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using SearchBrowser.Models;

namespace SearchBrowser.Services;

/// <summary>
/// Builds monochrome Search Browser WPF ContextMenus from WebView2 ContextMenuRequested arguments,
/// filtering out Microsoft Edge branding and wiring native WebView2 commands via SelectedCommandId.
/// </summary>
public static class WebContextMenuHelper
{
    private static readonly HashSet<string> ExcludedEdgeCommandNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "searchTheWebFor",
        "searchWebFor",
        "edgeSearch",
        "smartSearch",
        "openLinkInNewWindow",
        "openLinkInInPrivateWindow",
        "share",
        "webCapture",
        "readAloud",
        "openInSidebar",
        "visualSearch",
        "miniMenu",
        "moreTools",
        "createQrCode",
        "sendToDevices",
        "edgeWorkspaces",
        "magnifyImage",
        "editImage",
        "inspectDropDown",
        "writingTools",
        "emoji"
    };

    public static void PopulateNativeItems(
        ItemCollection targetItems,
        IList<CoreWebView2ContextMenuItem> sourceItems,
        bool spellCheckingEnabled,
        Action<int> selectCommand)
    {
        foreach (var raw in sourceItems)
        {
            if (raw.Kind == CoreWebView2ContextMenuItemKind.Separator)
            {
                AddSeparatorIfNeeded(targetItems);
                continue;
            }

            if (!string.IsNullOrWhiteSpace(raw.Name))
            {
                if (ExcludedEdgeCommandNames.Contains(raw.Name))
                    continue;
                if (!spellCheckingEnabled && raw.Name.Equals("spellCheck", StringComparison.OrdinalIgnoreCase))
                    continue;
            }

            var menuItem = BuildMenuItem(raw, spellCheckingEnabled, selectCommand);
            if (menuItem != null)
                targetItems.Add(menuItem);
        }

        TrimTrailingSeparators(targetItems);
    }

    public static void AddSeparatorIfNeeded(ItemCollection items)
    {
        if (items.Count == 0 || items[^1] is Separator)
            return;
        items.Add(new Separator());
    }

    public static void TrimTrailingSeparators(ItemCollection items)
    {
        while (items.Count > 0 && items[^1] is Separator)
            items.RemoveAt(items.Count - 1);
    }

    public static string CleanMenuLabel(string? rawLabel)
    {
        if (string.IsNullOrEmpty(rawLabel))
            return string.Empty;

        // Convert Win32 '&' mnemonics to plain text (preserving escaped '&&' as '&').
        return rawLabel
            .Replace("&&", "\u0001", StringComparison.Ordinal)
            .Replace("&", string.Empty, StringComparison.Ordinal)
            .Replace("\u0001", "&", StringComparison.Ordinal)
            .Trim();
    }

    private static MenuItem? BuildMenuItem(
        CoreWebView2ContextMenuItem source,
        bool spellCheckingEnabled,
        Action<int> selectCommand)
    {
        var label = CleanMenuLabel(source.Label);
        if (string.IsNullOrWhiteSpace(label))
            return null;

        var menuItem = new MenuItem
        {
            Header = label,
            IsEnabled = source.IsEnabled
        };

        if (!string.IsNullOrWhiteSpace(source.ShortcutKeyDescription))
            menuItem.InputGestureText = source.ShortcutKeyDescription;

        if (source.Kind is CoreWebView2ContextMenuItemKind.CheckBox or CoreWebView2ContextMenuItemKind.Radio)
        {
            menuItem.IsCheckable = true;
            menuItem.IsChecked = source.IsChecked;
        }

        if (source.Kind == CoreWebView2ContextMenuItemKind.Submenu && source.Children != null)
        {
            PopulateNativeItems(menuItem.Items, source.Children, spellCheckingEnabled, selectCommand);
            if (menuItem.Items.Count == 0)
                return null;
        }
        else
        {
            var commandId = source.CommandId;
            menuItem.Click += (_, _) => selectCommand(commandId);
        }

        return menuItem;
    }

    public static MenuItem CreateActionItem(string header, Action action, string? gestureText = null, bool isEnabled = true)
    {
        var item = new MenuItem
        {
            Header = header,
            IsEnabled = isEnabled
        };
        if (!string.IsNullOrWhiteSpace(gestureText))
            item.InputGestureText = gestureText;
        item.Click += (_, _) => action();
        return item;
    }

    public static MenuItem? CreateSendToSpaceSubmenu(
        string header,
        IReadOnlyList<Space> otherSpaces,
        Action<string> onSelectSpace)
    {
        if (otherSpaces.Count == 0)
            return null;

        var submenu = new MenuItem { Header = header };
        foreach (var sp in otherSpaces)
        {
            var targetId = sp.Id;
            submenu.Items.Add(CreateActionItem(sp.Name, () => onSelectSpace(targetId)));
        }
        return submenu;
    }
}
