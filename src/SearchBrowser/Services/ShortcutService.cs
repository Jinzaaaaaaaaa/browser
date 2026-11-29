using System.Windows.Input;
using SearchBrowser.Models;

namespace SearchBrowser.Services;

public sealed record ShortcutActionDefinition(
    string ActionId,
    string Label,
    string Category,
    string DefaultGesture);

/// <summary>
/// Manages default and user-customized keyboard shortcuts, gesture parsing, and conflict checks.
/// </summary>
public static class ShortcutService
{
    public static readonly IReadOnlyList<ShortcutActionDefinition> Actions =
    [
        new("CommandPalette", "Open Command Palette", "Navigation", "Ctrl+K"),
        new("AddressBar", "Focus Address / URL Bar", "Navigation", "Ctrl+L"),
        new("NewTab", "New Tab", "Tabs & Windows", "Ctrl+T"),
        new("NewWindow", "New Window", "Tabs & Windows", "Ctrl+N"),
        new("NewPrivateWindow", "New Private Window", "Tabs & Windows", "Ctrl+Shift+N"),
        new("CloseTab", "Close Active Tab / Split Pane", "Tabs & Windows", "Ctrl+W"),
        new("ReopenTab", "Reopen Last Closed Tab", "Tabs & Windows", "Ctrl+Shift+T"),
        new("ToggleSidebar", "Toggle Sidebar", "Layout & View", "Ctrl+B"),
        new("ToggleSidebarAlt", "Toggle Sidebar (Alt)", "Layout & View", "Ctrl+S"),
        new("SwitchLayout", "Switch Layout (Sidebar / Top Bar)", "Layout & View", "Ctrl+Shift+L"),
        new("SplitView", "Add Pane to Split View", "Layout & View", "Ctrl+\\"),
        new("ReadingMode", "Toggle Reading Mode", "Tools", "Ctrl+Shift+R"),
        new("PictureInPicture", "Picture-in-Picture", "Tools", "Ctrl+Shift+P"),
        new("ElementZapper", "Toggle Element Zapper", "Tools", "Ctrl+Shift+H"),
        new("AutofillVault", "Autofill Login from Vault", "Tools", "Ctrl+Shift+U"),
        new("FindInPage", "Find in Page", "Page", "Ctrl+F"),
        new("PrintPage", "Print Page", "Page", "Ctrl+P"),
        new("SavePageAs", "Save Page As", "Page", "Ctrl+Shift+S"),
        new("ViewSource", "View Page Source", "Tools", "Ctrl+U"),
        new("TaskManager", "Task Manager / Memory Monitor", "Tools", "Shift+Esc"),
        new("Reload", "Reload Page", "Navigation", "Ctrl+R"),
        new("Back", "Back", "Navigation", "Alt+Left"),
        new("Forward", "Forward", "Navigation", "Alt+Right"),
        new("BookmarkPage", "Bookmark Current Page", "Bookmarks", "Ctrl+D"),
        new("ToggleBookmarksBar", "Toggle Bookmarks Bar", "Bookmarks", "Ctrl+Shift+B"),
        new("Bookmarks", "Open Bookmarks Manager", "Windows & Panels", "Ctrl+Shift+O"),
        new("History", "Open History", "Windows & Panels", "Ctrl+H"),
        new("Downloads", "Open Downloads", "Windows & Panels", "Ctrl+J"),
        new("Settings", "Open Settings", "Windows & Panels", "Ctrl+,"),
        new("Fullscreen", "Toggle Fullscreen", "Layout & View", "F11"),
        new("DevTools", "Open Developer Tools", "Tools", "F12")
    ];

    public static string GetEffectiveGesture(string actionId, AppSettings? settings)
    {
        if (settings?.CustomShortcuts != null &&
            settings.CustomShortcuts.TryGetValue(actionId, out var custom) &&
            !string.IsNullOrWhiteSpace(custom))
        {
            return custom.Trim();
        }

        var def = Actions.FirstOrDefault(a => string.Equals(a.ActionId, actionId, StringComparison.OrdinalIgnoreCase));
        return def?.DefaultGesture ?? string.Empty;
    }

    public static bool Matches(Key key, ModifierKeys modifiers, string actionId, AppSettings? settings)
    {
        var gesture = GetEffectiveGesture(actionId, settings);
        if (!TryParseGesture(gesture, out var expectedMods, out var expectedKey))
            return false;

        return modifiers == expectedMods && NormalizeKey(key) == NormalizeKey(expectedKey);
    }

    public static string? FindConflictingAction(string gesture, string excludeActionId, AppSettings? settings)
    {
        if (!TryParseGesture(gesture, out var targetMods, out var targetKey))
            return null;

        var normKey = NormalizeKey(targetKey);
        foreach (var action in Actions)
        {
            if (string.Equals(action.ActionId, excludeActionId, StringComparison.OrdinalIgnoreCase))
                continue;

            var existing = GetEffectiveGesture(action.ActionId, settings);
            if (TryParseGesture(existing, out var mods, out var key) &&
                mods == targetMods &&
                NormalizeKey(key) == normKey)
            {
                return action.Label;
            }
        }

        return null;
    }

    /// <summary>
    /// Validates whether a key combination can safely act as a global browser shortcut without hijacking text input.
    /// </summary>
    public static bool IsValidCustomGesture(Key key, ModifierKeys modifiers)
    {
        if (IsModifierOnlyKey(key) || key is Key.DeadCharProcessed or Key.ImeProcessed)
            return false;

        if (key is >= Key.F1 and <= Key.F24)
            return true;

        if (key == Key.Escape)
            return (modifiers & (ModifierKeys.Shift | ModifierKeys.Control | ModifierKeys.Alt)) != 0;

        return (modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0;
    }

    public static string? FormatKeyEvent(Key key, ModifierKeys modifiers)
    {
        if (IsModifierOnlyKey(key))
            return null;

        var keyStr = KeyToToken(key);
        if (string.IsNullOrEmpty(keyStr))
            return null;

        var parts = new List<string>(4);
        if ((modifiers & ModifierKeys.Control) == ModifierKeys.Control) parts.Add("Ctrl");
        if ((modifiers & ModifierKeys.Alt) == ModifierKeys.Alt) parts.Add("Alt");
        if ((modifiers & ModifierKeys.Shift) == ModifierKeys.Shift) parts.Add("Shift");
        if ((modifiers & ModifierKeys.Windows) == ModifierKeys.Windows) parts.Add("Win");
        parts.Add(keyStr);

        return string.Join("+", parts);
    }

    public static bool TryParseGesture(string? gesture, out ModifierKeys modifiers, out Key key)
    {
        modifiers = ModifierKeys.None;
        key = Key.None;

        if (string.IsNullOrWhiteSpace(gesture))
            return false;

        var tokens = gesture.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
            return false;

        // Handle trailing '+' literal if someone wrote "Ctrl++"
        if (gesture.EndsWith("++", StringComparison.Ordinal))
        {
            var prefix = gesture[..^2].Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            foreach (var t in prefix)
            {
                if (!TryApplyModifier(t, ref modifiers))
                    return false;
            }
            key = Key.OemPlus;
            return true;
        }

        for (int i = 0; i < tokens.Length - 1; i++)
        {
            if (!TryApplyModifier(tokens[i], ref modifiers))
                return false;
        }

        return TryTokenToKey(tokens[^1], out key);
    }

    private static bool TryApplyModifier(string token, ref ModifierKeys modifiers)
    {
        switch (token.ToUpperInvariant())
        {
            case "CTRL":
            case "CONTROL":
                modifiers |= ModifierKeys.Control;
                return true;
            case "ALT":
                modifiers |= ModifierKeys.Alt;
                return true;
            case "SHIFT":
                modifiers |= ModifierKeys.Shift;
                return true;
            case "WIN":
            case "WINDOWS":
                modifiers |= ModifierKeys.Windows;
                return true;
            default:
                return false;
        }
    }

    private static bool IsModifierOnlyKey(Key key) => key is
        Key.LeftCtrl or Key.RightCtrl or
        Key.LeftShift or Key.RightShift or
        Key.LeftAlt or Key.RightAlt or
        Key.LWin or Key.RWin or
        Key.System or Key.None;

    public static Key NormalizeKey(Key key) => key switch
    {
        Key.Add => Key.OemPlus,
        Key.Subtract => Key.OemMinus,
        >= Key.NumPad0 and <= Key.NumPad9 => Key.D0 + (key - Key.NumPad0),
        _ => key
    };

    private static string KeyToToken(Key key) => key switch
    {
        Key.Oem5 => "\\",
        Key.OemComma => ",",
        Key.OemPeriod => ".",
        Key.OemPlus or Key.Add => "+",
        Key.OemMinus or Key.Subtract => "-",
        Key.OemQuestion => "/",
        Key.Oem1 => ";",
        Key.OemOpenBrackets => "[",
        Key.Oem6 => "]",
        Key.OemQuotes => "'",
        Key.Oem3 => "`",
        Key.Escape => "Esc",
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        >= Key.NumPad0 and <= Key.NumPad9 => ((char)('0' + (key - Key.NumPad0))).ToString(),
        _ => key.ToString()
    };

    private static bool TryTokenToKey(string token, out Key key)
    {
        key = token.ToUpperInvariant() switch
        {
            "\\" => Key.Oem5,
            "," => Key.OemComma,
            "." => Key.OemPeriod,
            "+" => Key.OemPlus,
            "-" => Key.OemMinus,
            "/" => Key.OemQuestion,
            ";" => Key.Oem1,
            "[" => Key.OemOpenBrackets,
            "]" => Key.Oem6,
            "'" => Key.OemQuotes,
            "`" => Key.Oem3,
            "ESC" or "ESCAPE" => Key.Escape,
            _ => Key.None
        };

        if (key != Key.None)
            return true;

        if (token.Length == 1 && token[0] >= '0' && token[0] <= '9')
        {
            key = Key.D0 + (token[0] - '0');
            return true;
        }

        return Enum.TryParse(token, ignoreCase: true, out key) && key != Key.None;
    }
}
