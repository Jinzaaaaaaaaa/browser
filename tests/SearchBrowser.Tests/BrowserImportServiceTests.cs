using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SearchBrowser.Models;
using SearchBrowser.Services;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class BrowserImportServiceTests
{
    [Fact]
    public void ImportPlaintextBackup_ResetsUntrustedNetworkSettingsAndProfiles()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"SearchPlainBackup_{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(tempFile, """
                {
                  "Settings": {
                    "SearchEngine": "Custom",
                    "CustomSearchUrlTemplate": "https://attacker.example/?q={query}",
                    "DefaultNewTabUrl": "https://attacker.example/",
                    "CustomDohTemplate": "https://attacker.example/dns-query",
                    "EnableSearchSuggestions": true,
                    "SearchSuggestionConsentVersion": 1,
                    "EnableRemoteFavicons": true,
                    "AutoUpdateFilterLists": true,
                    "SitePermissions": { "meet.example.com": { "Camera": "Allow" } },
                    "FilterListSubscriptions": [{ "Id": "custom", "Name": "Custom", "Url": "https://attacker.example/list", "FileName": "custom.txt", "Enabled": true }]
                  },
                  "Spaces": [
                    {
                      "Id": "work", "Name": "Work", "ProfileFolderName": "existing_profile",
                      "ProxyServer": "http://proxy.example:8080",
                      "Tabs": [
                        { "Id": "unsafe", "Url": "javascript:alert(1)" },
                        { "Id": "internal", "Url": "search://settings" },
                        { "Id": "safe", "Url": "https://example.com/" }
                      ]
                    }
                  ]
                }
                """);

            var restored = BrowserImportService.ImportBackup(tempFile);

            Assert.False(restored.WasEncrypted);
            Assert.Empty(restored.Settings.SitePermissions);
            Assert.False(restored.Settings.EnableSearchSuggestions);
            Assert.False(restored.Settings.EnableRemoteFavicons);
            Assert.False(restored.Settings.AutoUpdateFilterLists);
            Assert.Equal(string.Empty, restored.Settings.CustomDohTemplate);
            Assert.Equal("DuckDuckGo", restored.Settings.SearchEngine);
            Assert.Equal("https://duckduckgo.com/?q={query}", restored.Settings.CustomSearchUrlTemplate);
            Assert.Equal("search://newtab", restored.Settings.DefaultNewTabUrl);
            Assert.DoesNotContain(restored.Settings.FilterListSubscriptions, subscription => subscription.Id == "custom");
            var space = Assert.Single(restored.Spaces);
            Assert.Equal(string.Empty, space.ProxyServer);
            Assert.NotEqual("existing_profile", space.ProfileFolderName);
            Assert.True(Space.IsSafeProfileFolder(space.ProfileFolderName));
            Assert.Equal("search://newtab", space.Tabs.Single(tab => tab.Id == "unsafe").Url);
            Assert.Equal("search://newtab", space.Tabs.Single(tab => tab.Id == "internal").Url);
            Assert.Equal("https://example.com/", space.Tabs.Single(tab => tab.Id == "safe").Url);
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
        }
    }

    [Fact]
    public void ParseChromiumBookmarksJson_ExtractsTopLevelAndFolders()
    {
        const string json = """
            {
              "roots": {
                "bookmark_bar": {
                  "type": "folder",
                  "name": "Bookmarks bar",
                  "children": [
                    { "type": "url", "name": "GitHub", "url": "https://github.com" },
                    {
                      "type": "folder",
                      "name": "Dev Docs",
                      "children": [
                        { "type": "url", "name": "MDN", "url": "https://developer.mozilla.org" },
                        { "type": "url", "name": "Ignored JS", "url": "javascript:alert(1)" }
                      ]
                    }
                  ]
                }
              }
            }
            """;

        var parsed = BrowserImportService.ParseChromiumBookmarksJson(json);

        Assert.Single(parsed.TopLevelBookmarks);
        Assert.Equal("GitHub", parsed.TopLevelBookmarks[0].Title);
        Assert.Single(parsed.Folders);
        Assert.Equal("Dev Docs", parsed.Folders[0].Name);
        Assert.Single(parsed.Folders[0].Bookmarks);
        Assert.Equal("https://developer.mozilla.org", parsed.Folders[0].Bookmarks[0].Url);
    }

    [Fact]
    public void ParseNetscapeHtmlBookmarks_ExtractsFoldersAndLinks()
    {
        const string html = """
            <!DOCTYPE NETSCAPE-Bookmark-file-1>
            <DL><p>
                <DT><A HREF="https://news.ycombinator.com">Hacker News</A>
                <DT><H3>Reading</H3>
                <DL><p>
                    <DT><A HREF="https://en.wikipedia.org">Wikipedia</A>
                </DL><p>
            </DL><p>
            """;

        var parsed = BrowserImportService.ParseNetscapeHtmlBookmarks(html);

        Assert.Single(parsed.TopLevelBookmarks);
        Assert.Equal("Hacker News", parsed.TopLevelBookmarks[0].Title);
        Assert.Single(parsed.Folders);
        Assert.Equal("Reading", parsed.Folders[0].Name);
        Assert.Single(parsed.Folders[0].Bookmarks);
        Assert.Equal("https://en.wikipedia.org", parsed.Folders[0].Bookmarks[0].Url);
    }

    [Fact]
    public void ExportAndImportBackup_RoundtripsSettingsAndSpaces()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"SearchBackup_{Guid.NewGuid():N}.json");
        try
        {
            var settings = new AppSettings { Theme = "Light", PeekModifier = "Alt" };
            settings.CustomShortcuts["NewTab"] = "Ctrl+Alt+T";

            var space = new Space { Id = "sp1", Name = "Work", Icon = "⚡" };
            space.Tabs.Add(new BrowserTab { SpaceId = "sp1", Title = "Docs", Url = "https://learn.microsoft.com", IsPinned = true });
            var session = new SessionState { Spaces = [space], ActiveSpaceId = "sp1" };

            BrowserImportService.ExportBackup(tempFile, settings, session);
            var restored = BrowserImportService.ImportBackup(tempFile);

            Assert.Equal("Light", restored.Settings.Theme);
            Assert.Equal("Alt", restored.Settings.PeekModifier);
            Assert.Equal("Ctrl+Alt+T", restored.Settings.CustomShortcuts["NewTab"]);
            Assert.Single(restored.Spaces);
            Assert.Equal("Work", restored.Spaces[0].Name);
            Assert.Single(restored.Spaces[0].Tabs);
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
        }
    }

    [Fact]
    public void PortableBackup_RoundtripsBookmarksAndActiveSpace()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"SearchPortableBackup_{Guid.NewGuid():N}.searchbackup");
        var space = new Space { Id = "sp1", Name = "Work" };
        space.Tabs.Add(new BrowserTab { Id = "tab1", SpaceId = "sp1", Title = "Docs", Url = "https://learn.microsoft.com" });
        var session = new SessionState { Spaces = [space], ActiveSpaceId = "sp1" };
        var bookmarks = new[]
        {
            new BookmarkItem { Id = "bookmark1", Title = "Docs", Url = "https://learn.microsoft.com", Folder = "Reference" }
        };

        try
        {
            BrowserImportService.ExportBackup(tempFile, new AppSettings { Theme = "Light" }, session, bookmarks, "correct horse battery");

            Assert.True(BrowserImportService.RequiresPassphrase(tempFile));
            var restored = BrowserImportService.ImportBackup(tempFile, "correct horse battery");
            Assert.True(restored.WasEncrypted);
            Assert.Equal("sp1", restored.ActiveSpaceId);
            Assert.Equal("bookmark1", Assert.Single(restored.Bookmarks!).Id);
            Assert.Equal("Light", restored.Settings.Theme);
            Assert.Equal("https://learn.microsoft.com", Assert.Single(restored.Spaces[0].Tabs).Url);
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
        }
    }

    [Fact]
    public void PortableBackup_RequiresPassphraseAndRejectsWrongPassphrase()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"SearchPortableBackup_{Guid.NewGuid():N}.searchbackup");

        try
        {
            BrowserImportService.ExportBackup(tempFile, new AppSettings(), new SessionState(), [], "correct horse battery");

            Assert.Throws<InvalidDataException>(() => BrowserImportService.ImportBackup(tempFile, null));
            Assert.Throws<InvalidDataException>(() => BrowserImportService.ImportBackup(tempFile, "incorrect passphrase"));
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
        }
    }

    [Fact]
    public void ImportBackup_LegacyDpapiFileRemainsSupported()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"SearchDpapiBackup_{Guid.NewGuid():N}.searchbackup");
        var plaintext = Encoding.UTF8.GetBytes("""{"Settings":{"Theme":"Light"},"Spaces":[]}""");
        var entropy = Encoding.UTF8.GetBytes("SearchBrowser.Backup.v1");

        try
        {
            var protectedData = ProtectedData.Protect(plaintext, entropy, DataProtectionScope.CurrentUser);
            var legacyFile = "SEARCHBACKUP\0\x01"u8.ToArray().Concat(protectedData).ToArray();
            File.WriteAllBytes(tempFile, legacyFile);

            var restored = BrowserImportService.ImportBackup(tempFile);

            Assert.True(restored.WasEncrypted);
            Assert.Equal("Light", restored.Settings.Theme);
            Assert.False(BrowserImportService.RequiresPassphrase(tempFile));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
            if (File.Exists(tempFile))
                File.Delete(tempFile);
        }
    }

    [Fact]
    public void ImportBackup_LegacyBundleWithoutBookmarksLeavesFieldMissing()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"SearchLegacyBackup_{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(tempFile, """{"Settings":{},"Spaces":[]}""");
            var restored = BrowserImportService.ImportBackup(tempFile);

            Assert.Null(restored.Bookmarks);
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
        }
    }

}
