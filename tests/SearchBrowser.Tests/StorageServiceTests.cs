using System.Diagnostics;
using System.IO;
using SearchBrowser.Models;
using SearchBrowser.Services;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class StorageServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly StorageService _storage;

    public StorageServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"SearchBrowserTests_{Guid.NewGuid():N}");
        _storage = new StorageService(_tempDir);
    }

    [Fact]
    public void Settings_SaveAndLoadRoundtrip()
    {
        var settings = new AppSettings
        {
            LayoutMode = BrowserLayoutMode.TopBar,
            SidebarCollapsed = true,
            SidebarWidth = 280,
            Theme = "Light",
            SearchEngine = "DuckDuckGo",
            AdBlockEnabled = false,
            AdBlockAllowlist = ["example.com"],
            CustomBlockedDomains = ["tracker.test"]
        };

        _storage.SaveSettings(settings);
        var loaded = _storage.LoadSettings();

        Assert.Equal(BrowserLayoutMode.TopBar, loaded.LayoutMode);
        Assert.True(loaded.SidebarCollapsed);
        Assert.Equal(280, loaded.SidebarWidth);
        Assert.Equal("Light", loaded.Theme);
        Assert.Equal("DuckDuckGo", loaded.SearchEngine);
        Assert.False(loaded.AdBlockEnabled);
        Assert.Contains("example.com", loaded.AdBlockAllowlist);
        Assert.Contains("tracker.test", loaded.CustomBlockedDomains);
    }

    [Fact]
    public void Session_SaveAndLoadRoundtrip_PreservesSpacesFoldersAndPinnedTabs()
    {
        var space = new Space
        {
            Id = "space1",
            Name = "Research",
            Icon = "◈",
            AccentHex = "#34D399",
            ProfileFolderName = "space_research_1"
        };
        var folder = new TabFolder { Id = "f1", Name = "Docs", IsExpanded = false };
        space.Folders.Add(folder);

        var pinned = new BrowserTab
        {
            Id = "t1",
            SpaceId = space.Id,
            Title = "GitHub",
            Url = "https://github.com",
            DisplayHost = "github.com",
            IsPinned = true,
            FolderId = folder.Id
        };
        var regular = new BrowserTab
        {
            Id = "t2",
            SpaceId = space.Id,
            Title = "New Tab",
            Url = "search://newtab"
        };
        space.Tabs.Add(pinned);
        space.Tabs.Add(regular);
        space.ActiveTabId = pinned.Id;
        space.SplitTabIds = [pinned.Id, regular.Id];

        var session = new SessionState
        {
            Spaces = [space],
            ActiveSpaceId = space.Id,
            TotalAdsBlocked = 42
        };

        _storage.SaveSession(session);
        var loaded = _storage.LoadSession();

        Assert.Single(loaded.Spaces);
        var loadedSpace = loaded.Spaces[0];
        Assert.Equal("Research", loadedSpace.Name);
        Assert.Single(loadedSpace.Folders);
        Assert.False(loadedSpace.Folders[0].IsExpanded);
        Assert.Single(loadedSpace.Folders[0].Tabs);
        Assert.Single(loadedSpace.RegularTabs);
        Assert.Equal(2, loadedSpace.SplitTabIds.Count);
        Assert.Equal(42, loaded.TotalAdsBlocked);
    }

    [Fact]
    public void SaveJsonAtomic_CapturesChangedSettingsSessionAndBookmarks()
    {
        _storage.SaveSettings(new AppSettings { Theme = "Light" });
        _storage.SaveSettings(new AppSettings { Theme = "Dark" });

        _storage.SaveSession(new SessionState { ActiveSpaceId = "first" });
        _storage.SaveSession(new SessionState { ActiveSpaceId = "second" });

        _storage.SaveBookmarks([new BookmarkItem { Id = "first", Title = "First", Url = "https://example.com" }]);
        _storage.SaveBookmarks([new BookmarkItem { Id = "second", Title = "Second", Url = "https://example.com" }]);

        var snapshots = new LocalRecoveryService(_tempDir).ListSnapshots();
        Assert.Contains(snapshots, snapshot => snapshot.Kind == RecoveryDataKind.Settings);
        Assert.Contains(snapshots, snapshot => snapshot.Kind == RecoveryDataKind.Session);
        Assert.Contains(snapshots, snapshot => snapshot.Kind == RecoveryDataKind.Bookmarks);
    }

    [Fact]
    public void SaveSettings_ReportsFailureWhenExistingFileCannotBeReplaced()
    {
        _storage.SaveSettings(new AppSettings { Theme = "Light" });

        bool saved;
        using (new FileStream(_storage.SettingsPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            saved = _storage.SaveSettings(new AppSettings { Theme = "Dark" });
        }

        Assert.False(saved);
        Assert.Equal("Light", _storage.LoadSettings().Theme);
        Assert.Empty(Directory.EnumerateFiles(_tempDir, "settings.json.*.tmp"));
    }

    [Fact]
    public void Recovery_TryRestoreAllRestoresEveryCapturedDataKind()
    {
        _storage.SaveSettings(new AppSettings { Theme = "Light" });
        var beforeSpace = new Space { Id = "before", Name = "Before" };
        _storage.SaveSession(new SessionState { Spaces = [beforeSpace], ActiveSpaceId = beforeSpace.Id });
        _storage.SaveBookmarks([new BookmarkItem { Id = "before", Title = "Before", Url = "https://example.com" }]);
        var snapshots = Enum.GetValues<RecoveryDataKind>()
            .Select(kind => _storage.Recovery.Capture(kind, force: true)!)
            .ToArray();

        _storage.SaveSettings(new AppSettings { Theme = "Dark" });
        var afterSpace = new Space { Id = "after", Name = "After" };
        _storage.SaveSession(new SessionState { Spaces = [afterSpace], ActiveSpaceId = afterSpace.Id });
        _storage.SaveBookmarks([new BookmarkItem { Id = "after", Title = "After", Url = "https://example.com" }]);

        var restored = _storage.Recovery.TryRestoreAll(snapshots);

        Assert.True(restored);
        Assert.Equal("Light", _storage.LoadSettings().Theme);
        Assert.Equal("before", _storage.LoadSession().ActiveSpaceId);
        Assert.Equal("before", Assert.Single(_storage.LoadBookmarks()).Id);
    }

    [Fact]
    public void Bookmarks_LoadEmptySavedListWithoutRecreatingDefaults()
    {
        _storage.SaveBookmarks([]);

        Assert.Empty(_storage.LoadBookmarks());
    }

    [Fact]
    public void History_CapsAt5000Entries()
    {
        var entries = Enumerable.Range(0, 5200).Select(i => new HistoryEntry
        {
            Url = $"https://example.com/{i}",
            Title = $"Page {i}",
            VisitedUtc = DateTime.UtcNow.AddSeconds(i)
        });

        _storage.SaveHistory(entries);
        var loaded = _storage.LoadHistory();

        Assert.Equal(5000, loaded.Count);
        Assert.Equal("https://example.com/5199", loaded[0].Url);
    }

    [Fact]
    public void Constructor_RejectsLinkedDataRootBeforeCreatingBrowserFolders()
    {
        var targetDirectory = Path.Combine(_tempDir, "RootLinkTarget");
        var linkedDataDirectory = Path.Combine(_tempDir, "LinkedData");
        Directory.CreateDirectory(targetDirectory);
        CreateDirectoryJunction(linkedDataDirectory, targetDirectory);

        try
        {
            Assert.Throws<InvalidDataException>(() => new StorageService(linkedDataDirectory));
            Assert.Empty(Directory.EnumerateFileSystemEntries(targetDirectory));
        }
        finally
        {
            Directory.Delete(linkedDataDirectory);
        }
    }

    [Fact]
    public void Constructor_RejectsLinkedChildBeforeCreatingOtherBrowserFolders()
    {
        var dataDirectory = Path.Combine(_tempDir, "ChildLinkData");
        var targetDirectory = Path.Combine(_tempDir, "ChildLinkTarget");
        var linkedChildDirectory = Path.Combine(dataDirectory, "FaviconCache");
        Directory.CreateDirectory(dataDirectory);
        Directory.CreateDirectory(targetDirectory);
        CreateDirectoryJunction(linkedChildDirectory, targetDirectory);

        try
        {
            Assert.Throws<InvalidDataException>(() => new StorageService(dataDirectory));
            Assert.Equal(linkedChildDirectory, Assert.Single(Directory.EnumerateFileSystemEntries(dataDirectory)));
            Assert.Empty(Directory.EnumerateFileSystemEntries(targetDirectory));
        }
        finally
        {
            Directory.Delete(linkedChildDirectory);
        }
    }

    private static void CreateDirectoryJunction(string junctionPath, string targetDirectory)
    {
        var startInfo = new ProcessStartInfo("cmd.exe")
        {
            Arguments = $"/d /c mklink /J \"{junctionPath}\" \"{targetDirectory}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not start directory junction setup.");
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"Could not create directory junction. {output} {error}");
        Assert.True((File.GetAttributes(junctionPath) & FileAttributes.ReparsePoint) != 0);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignore cleanup lock
        }
    }
}
