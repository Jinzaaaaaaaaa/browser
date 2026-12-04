using System.IO;
using System.Xml.Linq;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class MobileTabChromeTests
{
    private static XDocument ReadPage(string name)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !Directory.Exists(Path.Combine(root.FullName, "src", "Xer.Mobile"))) root = root.Parent;
        Assert.NotNull(root);
        return XDocument.Load(Path.Combine(root!.FullName, "src", "Xer.Mobile", name + ".xaml"));
    }

    [Fact]
    public void TabCounterOccupiesCenterOfFiveActionToolbarOnly()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2009/xaml";
        var page = ReadPage("MainPage");
        var counter = Assert.Single(page.Descendants(), e => (string?)e.Attribute(x + "Name") == "TabCountButton");
        Assert.Equal("2", (string?)counter.Attribute("Grid.Column"));
        Assert.Equal("*,*,*,*,*", (string?)counter.Parent!.Attribute("ColumnDefinitions"));
        Assert.Equal("TabsButton_Clicked", (string?)Assert.Single(counter.Descendants(), e => e.Name.LocalName == "TapGestureRecognizer").Attribute("Tapped"));
        Assert.DoesNotContain(page.Descendants(), e => (string?)e.Attribute(x + "Name") == "LibraryButton");
    }

    [Fact]
    public void GridCardsKeepPreviewsAndOnlyCenteredBottomAction()
    {
        var page = ReadPage("TabsSpacesPage");
        var template = Assert.Single(page.Descendants(), e => e.Name.LocalName == "DataTemplate");
        Assert.DoesNotContain(page.Descendants(), e => new[] { "NewSpace_Clicked", "Layout_Clicked", "Overflow_Clicked", "TabActions_Clicked" }.Contains((string?)e.Attribute("Clicked")));
        var add = Assert.Single(page.Descendants(), e => (string?)e.Attribute("Clicked") == "NewTab_Clicked");
        Assert.Equal("Center", (string?)add.Attribute("HorizontalOptions"));
        Assert.Null(add.Parent!.Attribute("ColumnDefinitions"));
        Assert.Contains(template.Descendants(), e => (string?)e.Attribute("Source") == "{Binding Preview}");
        Assert.Contains(template.Descendants(), e => (string?)e.Attribute("LongPressed") == "TabCard_LongPressed");
        var title = Assert.Single(template.Descendants(), e => e.Name.LocalName == "Label" && (string?)e.Attribute("Text") == "{Binding Tab.Title}");
        Assert.Equal("1", (string?)title.Attribute("MaxLines"));
    }
}
