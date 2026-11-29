using SearchBrowser.Models;
using SearchBrowser.Services;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class SearchEngineServiceTests
{
    private static AppSettings DefaultSettings => new();

    [Theory]
    [InlineData(null, "search://newtab")]
    [InlineData("", "search://newtab")]
    [InlineData("   ", "search://newtab")]
    public void ResolveInput_EmptyInput_ReturnsNewTab(string? input, string expected)
    {
        Assert.Equal(expected, SearchEngineService.ResolveInput(input, DefaultSettings));
    }

    [Theory]
    [InlineData("https://github.com/driceroland/Search", "https://github.com/driceroland/Search")]
    [InlineData("http://example.com", "http://example.com")]
    [InlineData("search://newtab", "search://newtab")]
    [InlineData("about:blank", "about:blank")]
    public void ResolveInput_PreservesExplicitSchemes(string input, string expected)
    {
        Assert.Equal(expected, SearchEngineService.ResolveInput(input, DefaultSettings));
    }

    [Theory]
    [InlineData("localhost", "http://localhost")]
    [InlineData("localhost:3000", "http://localhost:3000")]
    [InlineData("localhost:5173/dashboard", "http://localhost:5173/dashboard")]
    [InlineData("127.0.0.1:8080", "http://127.0.0.1:8080")]
    [InlineData("192.168.1.1", "http://192.168.1.1")]
    public void ResolveInput_LocalhostAndIp_UseHttp(string input, string expected)
    {
        Assert.Equal(expected, SearchEngineService.ResolveInput(input, DefaultSettings));
    }

    [Theory]
    [InlineData("github.com", "https://github.com")]
    [InlineData("en.wikipedia.org/wiki/WebKit", "https://en.wikipedia.org/wiki/WebKit")]
    [InlineData("example.co.uk:8443/app", "https://example.co.uk:8443/app")]
    public void ResolveInput_DomainWithoutScheme_PrependsHttps(string input, string expected)
    {
        Assert.Equal(expected, SearchEngineService.ResolveInput(input, DefaultSettings));
    }

    [Theory]
    [InlineData("Google", "hello world", "https://www.google.com/search?q=hello%20world")]
    [InlineData("DuckDuckGo", "swift browser", "https://duckduckgo.com/?q=swift%20browser")]
    [InlineData("Bing", "dotnet 8", "https://www.bing.com/search?q=dotnet%208")]
    [InlineData("Brave", "webview2", "https://search.brave.com/search?q=webview2")]
    [InlineData("Kagi", "minimalist ui", "https://kagi.com/search?q=minimalist%20ui")]
    public void ResolveInput_Query_UsesConfiguredEngine(string engine, string query, string expected)
    {
        var settings = new AppSettings { SearchEngine = engine };
        Assert.Equal(expected, SearchEngineService.ResolveInput(query, settings));
    }

    [Fact]
    public void ResolveInput_CustomEngine_ReplacesPlaceholder()
    {
        var settings = new AppSettings
        {
            SearchEngine = "Custom",
            CustomSearchUrlTemplate = "https://search.example.org/?term={query}&lang=en"
        };

        var result = SearchEngineService.ResolveInput("c# wpf", settings);
        Assert.Equal("https://search.example.org/?term=c%23%20wpf&lang=en", result);
    }

    [Fact]
    public void GetDisplayHost_StripsWww()
    {
        Assert.Equal("github.com", SearchEngineService.GetDisplayHost("https://www.github.com/driceroland/Search"));
        Assert.Equal("New Tab", SearchEngineService.GetDisplayHost("search://newtab"));
    }

    [Theory]
    [InlineData("@gh wpf webview2", "https://github.com/search?q=wpf%20webview2")]
    [InlineData("@yt lofi beats", "https://www.youtube.com/results?search_query=lofi%20beats")]
    [InlineData("!w WebKit", "https://en.wikipedia.org/wiki/Special:Search?search=WebKit")]
    [InlineData("@gh", "https://github.com/")]
    public void ResolveInput_SiteSearchBangs_ResolveCorrectly(string input, string expected)
    {
        Assert.Equal(expected, SearchEngineService.ResolveInput(input, DefaultSettings));
    }

    [Fact]
    public void ResolveInput_CustomBang_MatchesCaseInsensitively()
    {
        var settings = new AppSettings
        {
            SiteSearchBangs = [new SiteSearchBang { Keyword = "docs", Name = "Microsoft Learn", UrlTemplate = "https://learn.microsoft.com/en-us/search/?terms={query}" }]
        };
        Assert.Equal("https://learn.microsoft.com/en-us/search/?terms=dpapi", SearchEngineService.ResolveInput("@DOCS dpapi", settings));
    }

    [Theory]
    [InlineData("Brave", "Brave Search")]
    [InlineData("brave", "Brave Search")]
    [InlineData("DuckDuckGo", "DuckDuckGo")]
    [InlineData(null, "DuckDuckGo")]
    [InlineData("", "DuckDuckGo")]
    public void GetDisplayName_FormatsEngineName(string? input, string expected)
    {
        Assert.Equal(expected, SearchEngineService.GetDisplayName(input));
    }
}
