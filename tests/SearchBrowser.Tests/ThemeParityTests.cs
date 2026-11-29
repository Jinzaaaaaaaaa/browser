using System.IO;
using System.Xml.Linq;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class ThemeParityTests
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static string FindThemesDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "SearchBrowser", "Themes");
            if (Directory.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate src/SearchBrowser/Themes from test output directory.");
    }

    private static HashSet<string> ReadResourceKeys(string xamlPath)
    {
        var doc = XDocument.Load(xamlPath);
        return doc.Root!
            .Elements()
            .Select(e => e.Attribute(XamlNs + "Key")?.Value)
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => k!)
            .ToHashSet(StringComparer.Ordinal);
    }

    [Fact]
    public void DarkAndLightThemes_DefineIdenticalResourceKeys()
    {
        var themesDir = FindThemesDirectory();
        var darkKeys = ReadResourceKeys(Path.Combine(themesDir, "DarkTheme.xaml"));
        var lightKeys = ReadResourceKeys(Path.Combine(themesDir, "LightTheme.xaml"));

        var missingInLight = darkKeys.Except(lightKeys).ToList();
        var missingInDark = lightKeys.Except(darkKeys).ToList();

        Assert.True(missingInLight.Count == 0, $"Keys missing in LightTheme.xaml: {string.Join(", ", missingInLight)}");
        Assert.True(missingInDark.Count == 0, $"Keys missing in DarkTheme.xaml: {string.Join(", ", missingInDark)}");
        Assert.NotEmpty(darkKeys);
    }

    [Fact]
    public void DarkAndLightThemes_IncludeAllSharedStyleRequiredTokens()
    {
        var themesDir = FindThemesDirectory();
        var darkKeys = ReadResourceKeys(Path.Combine(themesDir, "DarkTheme.xaml"));
        var lightKeys = ReadResourceKeys(Path.Combine(themesDir, "LightTheme.xaml"));

        string[] requiredTokens =
        [
            "BgCanvasBrush", "BgSidebarBrush", "BgCardBrush", "BgElevatedBrush",
            "BgHoverBrush", "BgActiveTabBrush", "BgChromeHoverBrush",
            "BgOmniboxBrush", "BgOmniboxHoverBrush",
            "BorderHairlineBrush", "BorderStrongBrush",
            "TextPrimaryBrush", "TextSecondaryBrush", "TextMutedBrush",
            "AccentBrush", "FocusRingBrush", "AccentFillBrush", "AccentFillHoverBrush",
            "AccentSoftBrush", "BadgeGreenBrush", "BadgeGreenSoftBrush",
            "DangerBrush", "DangerSoftBrush", "SwitchTrackOffBrush", "SwitchThumbBrush",
            "HeroGlowPrimaryBrush", "HeroGlowSecondaryBrush", "ModalBackdropBrush"
        ];

        foreach (var token in requiredTokens)
        {
            Assert.Contains(token, darkKeys);
            Assert.Contains(token, lightKeys);
        }
    }
}
