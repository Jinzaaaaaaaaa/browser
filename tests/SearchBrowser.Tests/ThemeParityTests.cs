using System.IO;
using System.Xml.Linq;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class ThemeParityTests
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace MauiXamlNs = "http://schemas.microsoft.com/winfx/2009/xaml";

    private static string? GetXamlKey(XElement e) =>
        e.Attribute(XamlNs + "Key")?.Value ?? e.Attribute(MauiXamlNs + "Key")?.Value;

    private static string FindThemesDirectory(string projectFolder = "SearchBrowser")
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "src", projectFolder, "Themes");
            if (Directory.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException($"Could not locate src/{projectFolder}/Themes from test output directory.");
    }

    private static Dictionary<string, string> ReadColorValues(string xamlPath)
    {
        var doc = XDocument.Load(xamlPath);
        return doc.Root!
            .Elements()
            .Where(e => e.Name.LocalName == "Color")
            .Select(e => (Key: GetXamlKey(e), Value: e.Value?.Trim()))
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
            .ToDictionary(pair => pair.Key!, pair => pair.Value!, StringComparer.Ordinal);
    }

    private static double ContrastRatio(string hexA, string hexB)
    {
        static double RelLum(string hex)
        {
            var clean = hex.TrimStart('#');
            if (clean.Length == 8) clean = clean[2..];
            double Channel(int offset)
            {
                double v = Convert.ToInt32(clean.Substring(offset, 2), 16) / 255.0;
                return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Channel(0) + 0.7152 * Channel(2) + 0.0722 * Channel(4);
        }

        double l1 = RelLum(hexA);
        double l2 = RelLum(hexB);
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
    }

    private static HashSet<string> ReadResourceKeys(string xamlPath)
    {
        var doc = XDocument.Load(xamlPath);
        return doc.Root!
            .Elements()
            .Select(GetXamlKey)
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

    [Fact]
    public void MobileDarkAndLightThemes_DefineIdenticalResourceKeys()
    {
        var mobileThemesDir = FindThemesDirectory("Xer.Mobile");
        var darkKeys = ReadResourceKeys(Path.Combine(mobileThemesDir, "DarkTheme.xaml"));
        var lightKeys = ReadResourceKeys(Path.Combine(mobileThemesDir, "LightTheme.xaml"));

        var missingInLight = darkKeys.Except(lightKeys).ToList();
        var missingInDark = lightKeys.Except(darkKeys).ToList();

        Assert.True(missingInLight.Count == 0, $"Keys missing in Xer.Mobile LightTheme.xaml: {string.Join(", ", missingInLight)}");
        Assert.True(missingInDark.Count == 0, $"Keys missing in Xer.Mobile DarkTheme.xaml: {string.Join(", ", missingInDark)}");
    }

    [Fact]
    public void MobileThemes_MatchDesktopPaletteAndContrastTargets()
    {
        var desktopThemesDir = FindThemesDirectory("SearchBrowser");
        var mobileThemesDir = FindThemesDirectory("Xer.Mobile");

        foreach (var file in new[] { "DarkTheme.xaml", "LightTheme.xaml" })
        {
            var desktopColors = ReadColorValues(Path.Combine(desktopThemesDir, file));
            var mobileColors = ReadColorValues(Path.Combine(mobileThemesDir, file));

            string[] sharedColorKeys =
            [
                "BgCanvasColor", "BgSidebarColor", "BgCardColor", "BgElevatedColor",
                "BgHoverColor", "BgActiveTabColor", "BgOmniboxColor",
                "BorderHairlineColor", "BorderStrongColor",
                "TextPrimaryColor", "TextSecondaryColor", "TextMutedColor",
                "BadgeGreenColor", "DangerColor",
                "SwitchTrackOffColor", "SwitchThumbColor", "SwitchTrackOnColor", "SwitchThumbOnColor"
            ];

            foreach (var key in sharedColorKeys)
            {
                Assert.True(mobileColors.ContainsKey(key), $"{key} missing from Xer.Mobile {file}");
                Assert.Equal(desktopColors[key], mobileColors[key]);
            }

            Assert.True(ContrastRatio(mobileColors["TextPrimaryColor"], mobileColors["BgCanvasColor"]) >= 4.5);
            Assert.True(ContrastRatio(mobileColors["TextPrimaryColor"], mobileColors["BgCardColor"]) >= 4.5);
            Assert.True(ContrastRatio(mobileColors["TextSecondaryColor"], mobileColors["BgCardColor"]) >= 4.5);
            Assert.True(ContrastRatio(mobileColors["TextMutedColor"], mobileColors["BgCanvasColor"]) >= 4.5);
            Assert.True(ContrastRatio(mobileColors["TextMutedColor"], mobileColors["BgCardColor"]) >= 4.5);
            Assert.True(ContrastRatio(mobileColors["PrimaryActionTextColor"], mobileColors["PrimaryActionBgColor"]) >= 4.5);
        }
    }
}
