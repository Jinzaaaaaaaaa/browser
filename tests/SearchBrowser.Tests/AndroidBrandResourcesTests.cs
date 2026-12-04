using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class AndroidBrandResourcesTests
{
    private static string MobileRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder != null; folder = folder.Parent)
        {
            var path = Path.Combine(folder.FullName, "src", "Xer.Mobile");
            if (Directory.Exists(path)) return path;
        }
        throw new DirectoryNotFoundException("Xer.Mobile source not found.");
    }

    [Fact]
    public void LauncherForegroundContainsOnlyTransparentPaddedBrandMark()
    {
        using var stream = File.OpenRead(Path.Combine(MobileRoot(), "Resources", "AppIcon", "xer_foreground.png"));
        var image = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[image.PixelWidth * image.PixelHeight * 4];
        converted.CopyPixels(pixels, image.PixelWidth * 4, 0);
        int visible = 0;
        for (int y = 0; y < image.PixelHeight; y++)
        for (int x = 0; x < image.PixelWidth; x++)
        {
            int offset = (y * image.PixelWidth + x) * 4;
            if (pixels[offset + 3] == 0) continue;
            visible++;
            Assert.InRange(x, 40, image.PixelWidth - 40);
            Assert.InRange(y, 30, image.PixelHeight - 30);
            Assert.Equal(255, pixels[offset]);
            Assert.Equal(255, pixels[offset + 1]);
            Assert.Equal(255, pixels[offset + 2]);
        }
        Assert.InRange(visible, 500, image.PixelWidth * image.PixelHeight / 4);
    }

    [Fact]
    public void SplashAndPostSplashUseBlackWithoutChangingPackageIdentity()
    {
        var root = MobileRoot();
        var project = XDocument.Load(Path.Combine(root, "Xer.Mobile.csproj"));
        Assert.Equal("com.xer.browser", project.Descendants("ApplicationId").Single().Value);
        var icon = project.Descendants("MauiIcon").Single();
        Assert.NotNull(icon.Attribute("ForegroundFile"));
        Assert.Equal("#000000", project.Descendants("MauiSplashScreen").Single().Attribute("Color")?.Value);
        var resources = Path.Combine(root, "Platforms", "Android", "Resources", "values");
        var colors = XDocument.Load(Path.Combine(resources, "colors.xml"));
        Assert.Equal("#000000", colors.Descendants("color").Single(e => (string?)e.Attribute("name") == "maui_splash_color").Value);
        var styles = XDocument.Load(Path.Combine(resources, "styles.xml"));
        Assert.Equal("#000000", styles.Descendants("item").Single(e => (string?)e.Attribute("name") == "android:windowBackground").Value);
    }
}
