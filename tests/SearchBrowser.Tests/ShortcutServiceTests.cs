using System.Windows.Input;
using SearchBrowser.Models;
using SearchBrowser.Services;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class ShortcutServiceTests
{
    [Theory]
    [InlineData("Ctrl+Shift+H", ModifierKeys.Control | ModifierKeys.Shift, Key.H)]
    [InlineData("Ctrl+\\", ModifierKeys.Control, Key.Oem5)]
    [InlineData("Ctrl+,", ModifierKeys.Control, Key.OemComma)]
    [InlineData("Alt+Left", ModifierKeys.Alt, Key.Left)]
    [InlineData("F12", ModifierKeys.None, Key.F12)]
    [InlineData("Shift+Esc", ModifierKeys.Shift, Key.Escape)]
    [InlineData("Ctrl+P", ModifierKeys.Control, Key.P)]
    [InlineData("Ctrl+Shift+S", ModifierKeys.Control | ModifierKeys.Shift, Key.S)]
    [InlineData("Ctrl+U", ModifierKeys.Control, Key.U)]
    public void TryParseAndFormatGesture_Roundtrips(string gesture, ModifierKeys expectedMods, Key expectedKey)
    {
        Assert.True(ShortcutService.TryParseGesture(gesture, out var mods, out var key));
        Assert.Equal(expectedMods, mods);
        Assert.Equal(expectedKey, key);
        Assert.Equal(gesture, ShortcutService.FormatKeyEvent(key, mods));
    }

    [Fact]
    public void CustomShortcut_OverridesDefaultAndDetectsConflicts()
    {
        var settings = new AppSettings();
        Assert.True(ShortcutService.Matches(Key.H, ModifierKeys.Control | ModifierKeys.Shift, "ElementZapper", settings));

        settings.CustomShortcuts["ElementZapper"] = "Ctrl+Alt+Z";
        Assert.False(ShortcutService.Matches(Key.H, ModifierKeys.Control | ModifierKeys.Shift, "ElementZapper", settings));
        Assert.True(ShortcutService.Matches(Key.Z, ModifierKeys.Control | ModifierKeys.Alt, "ElementZapper", settings));

        var conflict = ShortcutService.FindConflictingAction("Ctrl+T", "ElementZapper", settings);
        Assert.Equal("New Tab", conflict);
    }

    [Fact]
    public void NormalizeKey_HandlesNumPadAndOemMathKeys()
    {
        Assert.Equal(Key.D0, ShortcutService.NormalizeKey(Key.NumPad0));
        Assert.Equal(Key.D5, ShortcutService.NormalizeKey(Key.NumPad5));
        Assert.Equal(Key.D9, ShortcutService.NormalizeKey(Key.NumPad9));
        Assert.Equal(Key.OemPlus, ShortcutService.NormalizeKey(Key.Add));
        Assert.Equal(Key.OemMinus, ShortcutService.NormalizeKey(Key.Subtract));

        var settings = new AppSettings();
        settings.CustomShortcuts["NewTab"] = "Ctrl+1";
        Assert.True(ShortcutService.Matches(Key.NumPad1, ModifierKeys.Control, "NewTab", settings));
        Assert.Equal("Ctrl+1", ShortcutService.FormatKeyEvent(Key.NumPad1, ModifierKeys.Control));
    }

    [Theory]
    [InlineData(Key.A, ModifierKeys.None, false)]
    [InlineData(Key.Space, ModifierKeys.Shift, false)]
    [InlineData(Key.Escape, ModifierKeys.None, false)]
    [InlineData(Key.LeftCtrl, ModifierKeys.Control, false)]
    [InlineData(Key.F11, ModifierKeys.None, true)]
    [InlineData(Key.Escape, ModifierKeys.Shift, true)]
    [InlineData(Key.T, ModifierKeys.Control, true)]
    [InlineData(Key.Left, ModifierKeys.Alt, true)]
    public void IsValidCustomGesture_RequiresSafeModifiers(Key key, ModifierKeys mods, bool expected)
    {
        Assert.Equal(expected, ShortcutService.IsValidCustomGesture(key, mods));
    }
}
