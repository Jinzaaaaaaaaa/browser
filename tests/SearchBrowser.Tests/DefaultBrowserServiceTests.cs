using System.IO;
using SearchBrowser.Services;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class DefaultBrowserServiceTests
{
    [Fact]
    public void ExtractLaunchUrlFromArgs_HandlesUrlsFilesAndFlags()
    {
        Assert.Null(DefaultBrowserService.ExtractLaunchUrlFromArgs([]));
        Assert.Null(DefaultBrowserService.ExtractLaunchUrlFromArgs(["--new-window", "--profile=default"]));
        Assert.Equal(
            "https://github.com/driceroland/Search",
            DefaultBrowserService.ExtractLaunchUrlFromArgs(["--new-window", "https://github.com/driceroland/Search"]));

        var tempHtml = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.html");
        try
        {
            File.WriteAllText(tempHtml, "<html></html>");
            var parsed = DefaultBrowserService.ExtractLaunchUrlFromArgs([tempHtml]);
            Assert.NotNull(parsed);
            Assert.StartsWith("file://", parsed, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (File.Exists(tempHtml))
                File.Delete(tempHtml);
        }
    }
}
