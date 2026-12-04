using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using SearchBrowser.Models;
using SearchBrowser.Services;

namespace Xer.Mobile.Services;

/// <summary>
/// Central application state coordinator for Xer on Android.
/// Bridges shared SearchBrowser.Core storage, ad-blocking, privacy shields, vault, sync, and tabs/spaces.
/// </summary>
public sealed class MobileBrowserState : ObservableObject
{
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private readonly Dictionary<string, string> _bundledAssets = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _privateTabIds = new(StringComparer.Ordinal);
    private bool _initialized;
    private bool _isBusy;
    private string _statusMessage = "Shields ready";

    public StorageService Storage { get; private set; } = null!;
    public AppSettings Settings { get; private set; } = new();
    public SessionState Session { get; private set; } = new();
    public FilterListService FilterLists { get; private set; } = null!;
    public AdBlockService AdBlock { get; private set; } = null!;
    public PasswordVaultService Vault { get; private set; } = null!;
    public BrowserSyncService SyncService { get; private set; } = null!;
    public AdaptiveShieldService AdaptiveShield { get; } = new();
    public FingerprintProtectionService FingerprintProtection { get; } = new();

    public ObservableCollection<BookmarkItem> Bookmarks { get; } = [];
    public ObservableCollection<HistoryEntry> History { get; } = [];
    public ObservableCollection<DownloadItem> Downloads { get; } = [];
    public ObservableCollection<BrowserTab> VisibleTabs { get; } = [];

    public Space CurrentSpace
    {
        get
        {
            var space = Session.Spaces.FirstOrDefault(s => string.Equals(s.Id, Session.ActiveSpaceId, StringComparison.Ordinal));
            if (space == null)
            {
                space = Session.Spaces.FirstOrDefault();
                if (space == null)
                {
                    Session = StorageService.CreateDefaultSession();
                    space = Session.Spaces[0];
                }
                Session.ActiveSpaceId = space.Id;
            }
            return space;
        }
    }

    public BrowserTab ActiveTab
    {
        get
        {
            var space = CurrentSpace;
            var tab = space.Tabs.FirstOrDefault(t => string.Equals(t.Id, space.ActiveTabId, StringComparison.Ordinal));
            if (tab == null)
            {
                tab = space.Tabs.FirstOrDefault();
                if (tab == null)
                {
                    tab = new BrowserTab { SpaceId = space.Id };
                    space.Tabs.Add(tab);
                }
                space.ActiveTabId = tab.Id;
            }
            return tab;
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public int ActiveTabCount => VisibleTabs.Count;

    public event Action? SessionLayoutChanged;
    public event Action<string, string>? NavigationRequested;
    public event Action<string>? ReloadRequested;
    public event Action<string>? StopRequested;
    public event Action<string>? GoBackRequested;
    public event Action<string>? GoForwardRequested;
    public event Action<string, string>? ScriptExecutionRequested;
    public event Action<string>? TabDestroyed;

    public async Task InitializeAsync()
    {
        if (_initialized)
            return;

        await _initLock.WaitAsync();
        try
        {
            if (_initialized)
                return;

#if ANDROID
            Xer.Mobile.Platforms.Android.AndroidNativeAdBlockBootstrap.EnsureInitialized();
            PlatformSecurityDefaults.DefaultSecretProtector ??= new Xer.Mobile.Platforms.Android.AndroidKeystoreSecretProtector();
#endif
            PlatformSecurityDefaults.DefaultDataDirectoryResolver ??= () => Path.Combine(FileSystem.AppDataDirectory, "Data");
            PlatformSecurityDefaults.ReadBundledAsset = TryReadBundledAsset;

            await PreloadBundledAssetsAsync();

            Storage = new StorageService();
            Storage.MarkSessionStarted();
            Settings = Storage.LoadSettings();
            Session = Storage.LoadSession();
            FilterLists = new FilterListService(Storage);
            AdBlock = new AdBlockService(FilterLists);
            Vault = new PasswordVaultService(Storage);
            SyncService = new BrowserSyncService(Storage);

            await SeedBundledFilterListsAsync();

            RefreshCollections();
            SyncVisibleTabs();
            _initialized = true;

            // Compile Rust + managed filter lists in the background so UI renders immediately.
            _ = Task.Run(async () =>
            {
                try
                {
                    await FilterLists.LoadCachedListsAsync(Settings);
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        var totalRules = FilterLists.Compiled.TotalRuleCount;
                        StatusMessage = FilterLists.IsNativeEngineAvailable
                            ? $"Rust AdBlock ready · {totalRules:N0} rules"
                            : $"AdBlock ready · {totalRules:N0} rules";
                        OnPropertyChanged(nameof(ActiveTab));
                    });
                }
                catch (Exception ex)
                {
                    Storage.LogError("Mobile.InitFilterLists", ex);
                }
            });
        }
        finally
        {
            _initLock.Release();
        }
    }

    public bool IsTabPrivate(string? tabId) =>
        !string.IsNullOrEmpty(tabId) && _privateTabIds.Contains(tabId);

    public BrowserTab OpenNewTab(string? url = null, bool isPrivate = false, bool activate = true)
    {
        var space = CurrentSpace;
        var tab = new BrowserTab
        {
            SpaceId = space.Id,
            Url = string.IsNullOrWhiteSpace(url) ? "search://newtab" : url.Trim(),
            Title = isPrivate ? "Private Tab" : "New Tab"
        };
        if (isPrivate)
            _privateTabIds.Add(tab.Id);

        space.Tabs.Add(tab);
        if (activate)
        {
            space.ActiveTabId = tab.Id;
            MarkActiveFlags(space);
        }

        SyncVisibleTabs();
        SaveSessionQuietly();
        SessionLayoutChanged?.Invoke();

        if (!string.IsNullOrWhiteSpace(url) && !url.Equals("search://newtab", StringComparison.OrdinalIgnoreCase))
            NavigationRequested?.Invoke(tab.Id, tab.Url);

        return tab;
    }

    public void SelectTab(string tabId)
    {
        var space = CurrentSpace;
        if (!space.Tabs.Any(t => string.Equals(t.Id, tabId, StringComparison.Ordinal)))
            return;

        space.ActiveTabId = tabId;
        MarkActiveFlags(space);
        OnPropertyChanged(nameof(ActiveTab));
        SaveSessionQuietly();
        SessionLayoutChanged?.Invoke();
    }

    public void CloseTab(string tabId)
    {
        var space = CurrentSpace;
        var index = -1;
        for (int i = 0; i < space.Tabs.Count; i++)
        {
            if (string.Equals(space.Tabs[i].Id, tabId, StringComparison.Ordinal))
            {
                index = i;
                break;
            }
        }
        if (index < 0)
            return;

        space.Tabs.RemoveAt(index);
        _privateTabIds.Remove(tabId);
        AdaptiveShield.RemoveTab(tabId);
        TabDestroyed?.Invoke(tabId);

        if (space.Tabs.Count == 0)
        {
            var replacement = new BrowserTab { SpaceId = space.Id, Url = "search://newtab" };
            space.Tabs.Add(replacement);
            space.ActiveTabId = replacement.Id;
        }
        else if (string.Equals(space.ActiveTabId, tabId, StringComparison.Ordinal))
        {
            var nextIdx = Math.Clamp(index - 1, 0, space.Tabs.Count - 1);
            space.ActiveTabId = space.Tabs[nextIdx].Id;
        }

        MarkActiveFlags(space);
        SyncVisibleTabs();
        SaveSessionQuietly();
        SessionLayoutChanged?.Invoke();
    }

    public void SwitchSpace(string spaceId)
    {
        var target = Session.Spaces.FirstOrDefault(s => string.Equals(s.Id, spaceId, StringComparison.Ordinal));
        if (target == null)
            return;

        Session.ActiveSpaceId = target.Id;
        foreach (var s in Session.Spaces)
            s.IsActive = string.Equals(s.Id, target.Id, StringComparison.Ordinal);

        MarkActiveFlags(target);
        SyncVisibleTabs();
        OnPropertyChanged(nameof(CurrentSpace));
        OnPropertyChanged(nameof(ActiveTab));
        SaveSessionQuietly();
        SessionLayoutChanged?.Invoke();
    }

    public Space CreateSpace(string name, string icon = "✦", string accentHex = "#58A6FF")
    {
        var cleanName = string.IsNullOrWhiteSpace(name) ? $"Space {Session.Spaces.Count + 1}" : name.Trim();
        var id = Guid.NewGuid().ToString("N")[..12];
        var space = new Space
        {
            Id = id,
            Name = cleanName,
            Icon = string.IsNullOrWhiteSpace(icon) ? "✦" : icon,
            AccentHex = accentHex,
            ProfileFolderName = Space.SanitizeProfileFolder(cleanName, id)
        };
        var tab = new BrowserTab { SpaceId = space.Id };
        space.Tabs.Add(tab);
        space.ActiveTabId = tab.Id;

        Session.Spaces.Add(space);
        SwitchSpace(space.Id);
        return space;
    }

    public void NavigateInput(string rawInput)
    {
        var tab = ActiveTab;
        var resolved = SearchEngineService.ResolveInput(rawInput, Settings);
        NavigateTabToUrl(tab, resolved);
    }

    public void NavigateTabToUrl(BrowserTab tab, string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return;

        if (url.Equals("search://newtab", StringComparison.OrdinalIgnoreCase))
        {
            tab.Url = "search://newtab";
            tab.Title = IsTabPrivate(tab.Id) ? "Private Tab" : "New Tab";
            tab.IsLoading = false;
            tab.IsReadingMode = false;
            OnPropertyChanged(nameof(ActiveTab));
            SaveSessionQuietly();
            SessionLayoutChanged?.Invoke();
            return;
        }

        if (UrlPrivacyService.IsSafeHttpUrl(url))
        {
            var clean = UrlPrivacyService.CleanUrl(url, Settings, out _, out _);
            if (!string.IsNullOrWhiteSpace(clean))
                url = clean;
        }

        tab.Url = url;
        tab.IsReadingMode = false;
        tab.BlockedCount = 0;
        tab.AdsBlockedCount = 0;
        tab.TrackersBlockedCount = 0;
        AdaptiveShield.BeginNavigation(tab.Id, url, SearchEngineService.GetDisplayHost(url));

        SaveSessionQuietly();
        SessionLayoutChanged?.Invoke();
        NavigationRequested?.Invoke(tab.Id, url);
    }

    public void RequestReload() => ReloadRequested?.Invoke(ActiveTab.Id);
    public void RequestStop() => StopRequested?.Invoke(ActiveTab.Id);
    public void RequestGoBack() => GoBackRequested?.Invoke(ActiveTab.Id);
    public void RequestGoForward() => GoForwardRequested?.Invoke(ActiveTab.Id);
    public void ExecuteScriptOnActiveTab(string script) => ScriptExecutionRequested?.Invoke(ActiveTab.Id, script);

    public void RecordBlockedRequest(string tabId, FilterBlockKind kind)
    {
        var tab = Session.Spaces.SelectMany(s => s.Tabs).FirstOrDefault(t => string.Equals(t.Id, tabId, StringComparison.Ordinal));
        if (tab != null)
        {
            tab.BlockedCount++;
            if (kind == FilterBlockKind.Tracker)
                tab.TrackersBlockedCount++;
            else
                tab.AdsBlockedCount++;
        }
        Session.TotalAdsBlocked++;
        OnPropertyChanged(nameof(Session));
    }

    public void RecordVisit(string tabId, string? title, string? url)
    {
        if (IsTabPrivate(tabId) || string.IsNullOrWhiteSpace(url) || !UrlPrivacyService.IsSafeHttpUrl(url))
            return;

        var cleanTitle = string.IsNullOrWhiteSpace(title) ? SearchEngineService.GetDisplayHost(url) : title.Trim();
        var recent = History.FirstOrDefault();
        if (recent != null && string.Equals(recent.Url, url, StringComparison.OrdinalIgnoreCase) &&
            (DateTime.UtcNow - recent.VisitedUtc) < TimeSpan.FromSeconds(5))
        {
            recent.Title = cleanTitle;
            Storage.SaveHistory(History);
            return;
        }

        History.Insert(0, new HistoryEntry
        {
            Title = cleanTitle,
            Url = url,
            VisitedUtc = DateTime.UtcNow,
            SpaceId = CurrentSpace.Id
        });
        while (History.Count > 500)
            History.RemoveAt(History.Count - 1);

        Storage.SaveHistory(History);
    }

    public void ClearAllHistory()
    {
        History.Clear();
        Storage.SaveHistory(History);
    }

    public void RecordDownload(string fileName, string url, string destinationPath, long totalBytes, DownloadState state)
    {
        var item = new DownloadItem
        {
            FileName = fileName,
            Url = url,
            FullPath = destinationPath,
            TotalBytes = totalBytes,
            BytesReceived = totalBytes,
            State = state,
            StartedUtc = DateTime.UtcNow
        };
        Downloads.Insert(0, item);
        Storage.SaveDownloads(Downloads);
    }

    public bool IsBookmarked(string? url) =>
        !string.IsNullOrWhiteSpace(url) &&
        Bookmarks.Any(b => string.Equals(b.Url, url, StringComparison.OrdinalIgnoreCase));

    public bool ToggleCurrentBookmark()
    {
        var tab = ActiveTab;
        if (!UrlPrivacyService.IsSafeTopLevelNavigationUrl(tab.Url) ||
            tab.Url.Equals("search://newtab", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var existing = Bookmarks.FirstOrDefault(b => string.Equals(b.Url, tab.Url, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            Bookmarks.Remove(existing);
            Storage.SaveBookmarks(Bookmarks);
            return false;
        }

        Bookmarks.Insert(0, new BookmarkItem
        {
            Title = string.IsNullOrWhiteSpace(tab.Title) ? tab.DisplayHost : tab.Title,
            Url = tab.Url,
            Folder = "Bookmarks Bar"
        });
        Storage.SaveBookmarks(Bookmarks);
        return true;
    }

    public void RemoveBookmark(BookmarkItem item)
    {
        Bookmarks.Remove(item);
        Storage.SaveBookmarks(Bookmarks);
    }

    public void SetSiteShieldMode(string? host, SiteShieldMode mode)
    {
        SiteShieldModeStore.SetMode(Settings, host, mode);
        ActiveTab.ActiveShieldMode = mode;
        SaveSettings();
    }

    public void SaveSettings() => Storage.SaveSettings(Settings);

    public void SaveSessionQuietly()
    {
        try
        {
            // Keep persisted tabs clean (omit transient private tabs from disk recovery).
            var snapshot = new SessionState
            {
                ActiveSpaceId = Session.ActiveSpaceId,
                TotalAdsBlocked = Session.TotalAdsBlocked,
                WindowWidth = Session.WindowWidth,
                WindowHeight = Session.WindowHeight
            };
            foreach (var space in Session.Spaces)
            {
                var copy = new Space
                {
                    Id = space.Id,
                    Name = space.Name,
                    Icon = space.Icon,
                    AccentHex = space.AccentHex,
                    ProfileFolderName = space.ProfileFolderName,
                    ActiveTabId = space.ActiveTabId,
                    IsActive = space.IsActive,
                    ProxyServer = space.ProxyServer
                };
                foreach (var f in space.Folders)
                    copy.Folders.Add(f);
                foreach (var t in space.Tabs)
                {
                    if (!_privateTabIds.Contains(t.Id))
                        copy.Tabs.Add(t);
                }
                snapshot.Spaces.Add(copy);
            }
            Storage.SaveSession(snapshot);
        }
        catch (Exception ex)
        {
            Storage.LogError("Mobile.SaveSession", ex);
        }
    }

    public async Task<(int Updated, List<string> Errors)> UpdateFilterListsAsync(IProgress<string>? progress = null)
    {
        IsBusy = true;
        try
        {
            var result = await FilterLists.UpdateSubscriptionsAsync(Settings, progress);
            StatusMessage = result.Errors.Count == 0
                ? $"Updated {result.UpdatedCount} list(s) · {FilterLists.Compiled.TotalRuleCount:N0} rules"
                : $"Updated {result.UpdatedCount} list(s), {result.Errors.Count} warning(s)";
            return result;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ReloadFilterListsAsync()
    {
        IsBusy = true;
        try
        {
            await FilterLists.LoadCachedListsAsync(Settings);
            SaveSettings();
            StatusMessage = $"AdBlock reloaded · {FilterLists.Compiled.TotalRuleCount:N0} rules";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public byte[] ExportPortableBackupBytes(string passphrase)
    {
        var bundle = new SearchBackupBundle
        {
            SchemaVersion = 2,
            ExportedUtc = DateTime.UtcNow,
            AppVersion = AppVersionInfo.CurrentVersion,
            Settings = Settings,
            Spaces = Session.Spaces.ToList(),
            ActiveSpaceId = Session.ActiveSpaceId,
            Bookmarks = Bookmarks.ToList()
        };
        return PortableBackupCodec.Encode(bundle, passphrase);
    }

    public void ImportPortableBackupBytes(byte[] bytes, string passphrase)
    {
        var bundle = PortableBackupCodec.Decode(bytes, passphrase);
        PortableBackupCodec.ValidateBackupSpaces(bundle);
        PortableBackupCodec.ValidateBackupBookmarks(bundle);

        Settings = StorageService.NormalizeSettings(bundle.Settings);
        Storage.SaveSettings(Settings);

        Session.Spaces.Clear();
        foreach (var space in bundle.Spaces)
            Session.Spaces.Add(space);
        Session.ActiveSpaceId = bundle.ActiveSpaceId;

        Bookmarks.Clear();
        foreach (var bm in bundle.Bookmarks ?? [])
            Bookmarks.Add(bm);
        Storage.SaveBookmarks(Bookmarks);

        SyncVisibleTabs();
        SaveSessionQuietly();
        SessionLayoutChanged?.Invoke();
    }

    private void RefreshCollections()
    {
        Bookmarks.Clear();
        foreach (var b in Storage.LoadBookmarks())
            Bookmarks.Add(b);

        History.Clear();
        foreach (var h in Storage.LoadHistory().Take(500))
            History.Add(h);

        Downloads.Clear();
        foreach (var d in Storage.LoadDownloads())
            Downloads.Add(d);
    }

    private void SyncVisibleTabs()
    {
        var space = CurrentSpace;
        MarkActiveFlags(space);
        VisibleTabs.Clear();
        foreach (var tab in space.Tabs)
            VisibleTabs.Add(tab);
        OnPropertyChanged(nameof(ActiveTabCount));
        OnPropertyChanged(nameof(ActiveTab));
        OnPropertyChanged(nameof(CurrentSpace));
    }

    private static void MarkActiveFlags(Space space)
    {
        foreach (var t in space.Tabs)
            t.IsActive = string.Equals(t.Id, space.ActiveTabId, StringComparison.Ordinal);
    }

    private async Task PreloadBundledAssetsAsync()
    {
        foreach (var key in new[] { "AdBlock/resources.json", "AdBlock/procedural-filters.js" })
        {
            try
            {
                using var stream = await FileSystem.OpenAppPackageFileAsync(key);
                using var reader = new StreamReader(stream);
                _bundledAssets[key] = await reader.ReadToEndAsync();
            }
            catch
            {
                // Ignore missing optional assets
            }
        }
    }

    private async Task SeedBundledFilterListsAsync()
    {
        var dir = Storage.FilterListsDirectory;
        Directory.CreateDirectory(dir);
        var assetNames = new[]
        {
            "easylist.txt",
            "easyprivacy.txt",
            "peterlowe.txt",
            "ublock-filters.txt",
            "ublock-privacy.txt",
            "ublock-quick-fixes.txt",
            "ublock-unbreak.txt",
            "ublock-badware.txt",
            "ublock-resource-abuse.txt",
            "brave-unbreak.txt",
            "brave-specific.txt",
            "brave-social.txt",
            "brave-sugarcoat.txt",
            "brave-firstparty.txt",
            "brave-firstparty-regional.txt",
            "urlhaus.txt",
            "brave-resources.json"
        };

        foreach (var fileName in assetNames)
        {
            var dest = Path.Combine(dir, fileName);
            if (File.Exists(dest))
                continue;

            try
            {
                using var src = await FileSystem.OpenAppPackageFileAsync($"AdBlock/FilterLists/{fileName}");
                using var dst = File.Create(dest);
                await src.CopyToAsync(dst);
            }
            catch
            {
                // Optional asset not bundled; online update can fetch it later.
            }
        }
    }

    private string? TryReadBundledAsset(string logicalName) =>
        _bundledAssets.TryGetValue(logicalName, out var text) ? text : null;
}
