using SearchBrowser.Models;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class DesktopToolbarPolicyTests
{
    [Fact]
    public void MissingPreferencesUseOriginalDefaults()
    {
        var result = DesktopToolbarPolicy.Normalize(null);
        Assert.Equal(DesktopToolbarPolicy.Commands.Select(c => c.Id), result.Order);
        Assert.Empty(result.Hidden);
    }
    [Fact]
    public void MergesNewCommandsAndRejectsUnknownDuplicatesAndProtectedHiding()
    {
        var result = DesktopToolbarPolicy.Normalize(new() { Order = ["downloads", "unknown", "downloads"], Hidden = ["shield", "unknown", "reader", "reader"] });
        Assert.Equal("downloads", result.Order[0]);
        Assert.Equal(DesktopToolbarPolicy.Commands.Count, result.Order.Distinct().Count());
        Assert.Equal(new[] { "reader" }, result.Hidden);
    }
    [Fact]
    public void UnsupportedSchemaRecoversDefaultsWithoutMutatingInput()
    {
        var source = new DesktopToolbarPreferences { Version = 99, Order = ["downloads"], Hidden = ["reader"] };
        var result = DesktopToolbarPolicy.Normalize(source);
        Assert.Equal("bookmark", result.Order[0]); Assert.Empty(result.Hidden);
        Assert.Single(source.Hidden);
    }
}
