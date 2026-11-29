using System.IO;
using SearchBrowser.Models;
using SearchBrowser.Services;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class PolishPackTests
{
    [Theory]
    [InlineData("git", "github.com")]
    [InlineData("docs", "docs.rs")]
    [InlineData("github.com/dr", "github.com/driceroland/Search")]
    [InlineData("g", null)]
    [InlineData("@gh", null)]
    [InlineData(">settings", null)]
    [InlineData("https://git", null)]
    [InlineData("search query", null)]
    public void FindInlineUrlCompletion_MatchesHostsPathsAndRejectsInvalid(string input, string? expected)
    {
        var candidates = new[]
        {
            "search://newtab",
            "https://www.github.com/driceroland/Search",
            "https://docs.rs/tokio",
            "https://duckduckgo.com/?q=test"
        };

        Assert.Equal(expected, SearchSuggestionService.FindInlineUrlCompletion(input, candidates));
    }

    [Fact]
    public void ParseOpenSearchSuggestions_DeduplicatesCapsAt6AndHandlesInvalid()
    {
        const string validJson = """
            ["wpf", ["wpf webview2", "wpf tutorial", "WPF WebView2", "wpf mvvm", "wpf styles", "wpf grid", "wpf scrollbar", "wpf extra"]]
            """;
        var list = SearchSuggestionService.ParseOpenSearchSuggestions(validJson);
        Assert.Equal(6, list.Count);
        Assert.Equal("wpf webview2", list[0]);
        Assert.Equal("wpf scrollbar", list[5]);

        Assert.Empty(SearchSuggestionService.ParseOpenSearchSuggestions(""));
        Assert.Empty(SearchSuggestionService.ParseOpenSearchSuggestions("not json {{{"));
        Assert.Empty(SearchSuggestionService.ParseOpenSearchSuggestions("{\"error\":true}"));
    }

    [Theory]
    [InlineData("DuckDuckGo", "hello world", "https://duckduckgo.com/ac/?q=hello%20world&type=list")]
    [InlineData("Google", "test", "https://suggestqueries.google.com/complete/search?client=firefox&q=test")]
    [InlineData("Brave", "privacy", "https://search.brave.com/api/suggest?q=privacy")]
    [InlineData("Bing", "win11", "https://api.bing.com/osjson.aspx?query=win11")]
    [InlineData("Kagi", "swift", null)]
    public void BuildSuggestionEndpoint_SelectsExpectedProvider(string engine, string query, string? expected)
    {
        var settings = new AppSettings { SearchEngine = engine };
        Assert.Equal(expected, SearchSuggestionService.BuildSuggestionEndpoint(query, settings));
    }

    [Fact]
    public void DownloadItem_StateTransitionsAndCapabilitiesWorkCleanly()
    {
        bool pausedCalled = false;
        bool resumedCalled = false;
        bool cancelledCalled = false;

        var item = new DownloadItem
        {
            FileName = "installer.zip",
            TotalBytes = 1000,
            BytesReceived = 250,
            State = DownloadState.InProgress
        };
        item.PauseAction = () => { pausedCalled = true; item.State = DownloadState.Paused; };
        item.ResumeAction = () => { resumedCalled = true; item.State = DownloadState.InProgress; };
        item.CancelAction = () => { cancelledCalled = true; item.State = DownloadState.Cancelled; };

        Assert.True(item.CanPause);
        Assert.False(item.CanResume);
        Assert.True(item.CanCancel);
        Assert.False(item.IsCompleted);

        item.Pause();
        Assert.True(pausedCalled);
        Assert.False(item.CanPause);
        Assert.True(item.CanResume);
        Assert.True(item.CanCancel);
        Assert.StartsWith("Paused", item.ProgressLabel);

        item.Resume();
        Assert.True(resumedCalled);
        Assert.Equal(DownloadState.InProgress, item.State);
        Assert.True(item.CanPause);

        item.Cancel();
        Assert.True(cancelledCalled);
        Assert.False(item.CanPause);
        Assert.False(item.CanCancel);
        Assert.Equal("Cancelled", item.ProgressLabel);

        item.State = DownloadState.Completed;
        Assert.True(item.IsCompleted);
    }

    [Fact]
    public void StorageService_CrashLockLifecycleDetectsUncleanExit()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"CrashLockTest_{Guid.NewGuid():N}");
        try
        {
            var storage = new StorageService(tempDir);
            Assert.False(storage.WasUncleanShutdown);

            storage.MarkSessionStarted();
            Assert.True(storage.WasUncleanShutdown);

            storage.MarkCleanShutdown();
            Assert.False(storage.WasUncleanShutdown);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ParseLatestCommitJson_ExtractsCommitOrHandlesMalformed()
    {
        const string githubJson = """
            [
              {
                "sha": "abc1234567890def",
                "commit": {
                  "message": "Improve Space switching gesture\nExtended details",
                  "committer": { "date": "2026-10-15T14:20:00Z" }
                }
              }
            ]
            """;

        var ok = AppUpdateService.ParseLatestCommitJson(githubJson);
        Assert.True(ok.Success);
        Assert.Equal("abc1234", ok.CommitSha);
        Assert.Contains("2026-10-15", ok.Summary);
        Assert.Contains("abc1234", ok.Summary);
        Assert.Contains("Improve Space switching gesture", ok.Summary);

        var bad = AppUpdateService.ParseLatestCommitJson("[]");
        Assert.False(bad.Success);

        var invalid = AppUpdateService.ParseLatestCommitJson("{broken");
        Assert.False(invalid.Success);
    }

    [Fact]
    public async Task AdBlockService_ExplicitRulesBlockImagesButPathHeuristicsSkipThem()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ScrollPerfTest_{Guid.NewGuid():N}");
        try
        {
            var storage = new StorageService(tempDir);
            var filters = new FilterListService(storage);
            File.WriteAllText(Path.Combine(storage.FilterListsDirectory, "perf.txt"), """
                /pixel.gif
                """);

            var settings = new AppSettings
            {
                AdBlockEnabled = true,
                TrackerBlockEnabled = true,
                FilterListSubscriptions =
                [
                    new FilterListSubscription { Id = "perf", Name = "Perf", FileName = "perf.txt", Enabled = true }
                ]
            };

            await filters.LoadCachedListsAsync(settings);
            var adblock = new AdBlockService(filters);

            // Explicit network rules still apply to passive images.
            Assert.True(adblock.ShouldBlock("https://scontent.fbcdn.net/v/pixel.gif", "facebook.com", false, settings, FilterResourceType.Image));
            // Heuristic-only path scans skip passive images but still scan scripts.
            Assert.False(adblock.ShouldBlock("https://thirdparty.cdn.test/ads/js", "facebook.com", false, settings, FilterResourceType.Image));
            Assert.True(adblock.ShouldBlock("https://thirdparty.cdn.test/ads/js", "facebook.com", false, settings, FilterResourceType.Script));
            // Built-in domain blocks still apply to images.
            Assert.True(adblock.ShouldBlock("https://ad.doubleclick.net/img/banner.jpg", "facebook.com", false, settings, FilterResourceType.Image));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
