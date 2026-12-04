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
    private readonly object _saveIoLock = new();
    private readonly Dictionary<string, string> _bundledAssets = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _privateTabIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _normalSelection = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HistoryEntry> _navigationVisits = new(StringComparer.Ordinal);
    private Task _historyWrites = Task.CompletedTask;
    private long _sessionSaveGeneration;
    private bool _initialized;
    private bool _isBusy;
    private string _statusMessage = "Shields ready";
    private ReleaseCheckInfo? _availableUpdate;
    private ReleaseCheckInfo? _latestUpdateCheck;
    private bool _updateBannerDismissed;

    public AndroidAppUpdateService Updates { get; } = new();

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
    public MobileHistoryRepository HistoryRepository { get; private set; } = null!;
    public MobileNavigationLedger Navigations { get; } = new();
    public MobilePreviewCache Previews { get; } = new();
    public string? HistoryError { get; private set; }
    public event Action? HistoryChanged;
    public event Action? PreviewCaptureRequested;
    public event Action? KeyboardDismissRequested;
    public IEnumerable<BrowserTab> AllTabs => Session.Spaces.SelectMany(s => s.Tabs);
    public BrowserTab? FindTab(string tabId) => AllTabs.FirstOrDefault(t => t.Id == tabId);
    public void RequestPreviewCapture() => PreviewCaptureRequested?.Invoke();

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

    public ReleaseCheckInfo? AvailableUpdate
    {
        get => _availableUpdate;
        private set => SetProperty(ref _availableUpdate, value);
    }

    public ReleaseCheckInfo? LatestUpdateCheck
    {
        get => _latestUpdateCheck;
        private set => SetProperty(ref _latestUpdateCheck, value);
    }

    public bool UpdateBannerDismissed
    {
        get => _updateBannerDismissed;
        private set => SetProperty(ref _updateBannerDismissed, value);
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
            HistoryRepository = new MobileHistoryRepository(Storage.HistoryPath);
            Storage.MarkSessionStarted();
            Settings = Storage.LoadSettings();
            MainThread.BeginInvokeOnMainThread(() => XerThemeManager.ApplyTheme(Settings.Theme));
            Session = Storage.LoadSession();
            FilterLists = new FilterListService(Storage);
            AdBlock = new AdBlockService(FilterLists);
            Vault = new PasswordVaultService(Storage);
            SyncService = new BrowserSyncService(Storage);

            await SeedBundledFilterListsAsync();

            RefreshCollections();
            await RefreshHistoryAsync();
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

            await Updates.ReconcileAsync();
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
        RememberNormalSelection();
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
        if (!string.IsNullOrWhiteSpace(url) && !url.Equals("search://newtab", StringComparison.OrdinalIgnoreCase))
            NavigationRequested?.Invoke(tab.Id, tab.Url);
        SessionLayoutChanged?.Invoke();

        return tab;
    }

    public void SelectTab(string tabId)
    {
        var space = Session.Spaces.FirstOrDefault(s => s.Tabs.Any(t => t.Id == tabId));
        if (space == null) return;
        RememberNormalSelection();
        Session.ActiveSpaceId = space.Id;

        space.ActiveTabId = tabId;
        MarkActiveFlags(space);
        if (!IsTabPrivate(tabId)) _normalSelection[space.Id] = tabId;
        SyncVisibleTabs();
        OnPropertyChanged(nameof(ActiveTab));
        SaveSessionQuietly();
        SessionLayoutChanged?.Invoke();
    }

    public void CloseTab(string tabId)
    {
        var space = Session.Spaces.FirstOrDefault(s => s.Tabs.Any(t => t.Id == tabId));
        if (space == null) return;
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
        Previews.Remove(tabId);
        Navigations.Remove(tabId);
        _navigationVisits.Remove(tabId);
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

        RememberNormalSelection();
        Session.ActiveSpaceId = target.Id;
        if (_normalSelection.TryGetValue(target.Id, out var selected) && target.Tabs.Any(t => t.Id == selected && !IsTabPrivate(t.Id)))
            target.ActiveTabId = selected;
        if (IsTabPrivate(target.ActiveTabId) || !target.Tabs.Any(t => t.Id == target.ActiveTabId))
        {
            var normal = target.Tabs.FirstOrDefault(t => !IsTabPrivate(t.Id));
            if (normal == null) { normal = new BrowserTab { SpaceId = target.Id }; target.Tabs.Add(normal); }
            target.ActiveTabId = normal.Id;
        }
        foreach (var s in Session.Spaces)
            s.IsActive = string.Equals(s.Id, target.Id, StringComparison.Ordinal);

        MarkActiveFlags(target);
        SyncVisibleTabs();
        OnPropertyChanged(nameof(CurrentSpace));
        OnPropertyChanged(nameof(ActiveTab));
        SaveSessionQuietly();
        SessionLayoutChanged?.Invoke();
    }

    private void RememberNormalSelection()
    {
        if (!IsTabPrivate(ActiveTab.Id)) _normalSelection[CurrentSpace.Id] = ActiveTab.Id;
    }

    public void RenameCurrentSpace(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        CurrentSpace.Name = name.Trim();
        SaveSessionQuietly(); SessionLayoutChanged?.Invoke();
    }

    public void MoveTab(string tabId, string spaceId)
    {
        if (IsTabPrivate(tabId)) return;
        var source = Session.Spaces.FirstOrDefault(s => s.Tabs.Any(t => t.Id == tabId));
        var target = Session.Spaces.FirstOrDefault(s => s.Id == spaceId);
        var tab = FindTab(tabId);
        if (source == null || target == null || tab == null || source == target) return;
        source.Tabs.Remove(tab); tab.SpaceId = target.Id; target.Tabs.Add(tab);
        if (source.ActiveTabId == tabId)
        {
            var replacement = source.Tabs.FirstOrDefault(t => !IsTabPrivate(t.Id));
            if (replacement == null) { replacement = new BrowserTab { SpaceId = source.Id }; source.Tabs.Add(replacement); }
            source.ActiveTabId = replacement.Id;
        }
        SyncVisibleTabs(); SaveSessionQuietly(); SessionLayoutChanged?.Invoke();
    }

    public void DeleteCurrentSpace()
    {
        if (Session.Spaces.Count <= 1) return;
        var source = CurrentSpace;
        var target = Session.Spaces.First(s => s.Id != source.Id);
        foreach (var tab in source.Tabs.ToArray())
        {
            if (IsTabPrivate(tab.Id)) { source.Tabs.Remove(tab); tab.SpaceId = target.Id; target.Tabs.Add(tab); }
            else CloseTab(tab.Id);
        }
        Session.Spaces.Remove(source); _normalSelection.Remove(source.Id);
        SwitchSpace(target.Id);
    }

    public Space CreateSpace(string name, string icon = "✦", string accentHex = "#A1A1AA")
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
        KeyboardDismissRequested?.Invoke();
        var tab = ActiveTab;
        var resolved = SearchEngineService.ResolveInput(rawInput, Settings);
        NavigateTabToUrl(tab, resolved);
    }

    public void NavigateTabToUrl(BrowserTab tab, string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return;
        KeyboardDismissRequested?.Invoke();
        Previews.Remove(tab.Id);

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
        NavigationRequested?.Invoke(tab.Id, url);
        SessionLayoutChanged?.Invoke();
    }

    public void RequestReload() => ReloadRequested?.Invoke(ActiveTab.Id);
    public void RequestStop() => StopRequested?.Invoke(ActiveTab.Id);
    public void RequestGoBack() => GoBackRequested?.Invoke(ActiveTab.Id);
    public void RequestGoForward() => GoForwardRequested?.Invoke(ActiveTab.Id);
    public void ExecuteScriptOnActiveTab(string script) => ScriptExecutionRequested?.Invoke(ActiveTab.Id, script);

    public void RecordBlockedRequest(string tabId, FilterBlockKind kind)
    {
        int ads = kind == FilterBlockKind.Tracker ? 0 : 1;
        int trackers = kind == FilterBlockKind.Tracker ? 1 : 0;
        RecordBlockedStats(tabId, 1, ads, trackers);
    }

    public void RecordBlockedStats(string tabId, int totalDelta, int adsDelta, int trackersDelta)
    {
        if (totalDelta <= 0)
            return;

        var tab = Session.Spaces.SelectMany(s => s.Tabs).FirstOrDefault(t => string.Equals(t.Id, tabId, StringComparison.Ordinal));
        if (tab != null)
        {
            tab.BlockedCount += totalDelta;
            if (adsDelta > 0)
                tab.AdsBlockedCount += adsDelta;
            if (trackersDelta > 0)
                tab.TrackersBlockedCount += trackersDelta;
        }
        Session.TotalAdsBlocked += totalDelta;
        OnPropertyChanged(nameof(Session));
    }

    public async Task RefreshHistoryAsync(bool reload = false)
    {
        try
        {
            if (reload) await HistoryRepository.ReloadAsync();
            var page = await HistoryRepository.QueryAsync("", 0, 200);
            History.Clear();
            foreach (var entry in page.Items) History.Add(entry);
            HistoryError = null;
        }
        catch (Exception)
        {
            HistoryError = "Couldn't load history. Retry to read the stored visits.";
        }
        HistoryChanged?.Invoke();
    }

    public async Task RecordVisitAsync(string tabId, long revision, string? title, string url)
    {
        var tab = FindTab(tabId);
        if (tab == null) return;
        var visitId = Navigations.Commit(tabId, revision, url, IsTabPrivate(tabId));
        if (visitId == null) return;
        bool updateOnly = _navigationVisits.TryGetValue(tabId, out var previous) && previous.Id == visitId;
        var entry = new HistoryEntry
        {
            Id = visitId, Url = url,
            Title = string.IsNullOrWhiteSpace(title) ? MobileHistoryRepository.Host(url) : title.Trim(),
            VisitedUtc = updateOnly ? previous!.VisitedUtc : DateTime.UtcNow,
            SpaceId = tab.SpaceId
        };
        _navigationVisits[tabId] = entry;
        var previousWrite = _historyWrites;
        var write = PersistVisitAsync(previousWrite, entry, updateOnly);
        _historyWrites = write;
        await write;
    }

    private async Task PersistVisitAsync(Task previous, HistoryEntry entry, bool updateOnly)
    {
        try
        {
            await previous;
            await HistoryRepository.UpsertAsync(entry, updateOnly);
            await RefreshHistoryAsync();
        }
        catch (Exception)
        {
            HistoryError = "Couldn't save browsing history. Check available storage and retry.";
            HistoryChanged?.Invoke();
        }
    }

    public Task UpdateVisitTitleAsync(string tabId, string title)
    {
        if (!_navigationVisits.TryGetValue(tabId, out var entry) || Navigations.CommittedVisitId(tabId) != entry.Id) return Task.CompletedTask;
        return RecordVisitAsync(tabId, Navigations.Revision(tabId), title, entry.Url);
    }

    public async Task<int> DeleteHistoryAsync(string? id = null, DateTime? sinceUtc = null)
    {
        await _historyWrites;
        int count = await HistoryRepository.DeleteAsync(id, sinceUtc);
        // Removed navigation identities remain update-only, so late title callbacks cannot restore deleted visits.
        Previews.ClearImages();
        RequestPreviewCapture();
        await RefreshHistoryAsync();
        return count;
    }

    public DownloadItem RecordDownload(string fileName, string url, string destinationPath, long totalBytes, DownloadState state)
    {
        var item = new DownloadItem
        {
            FileName = fileName,
            Url = url,
            FullPath = destinationPath,
            TotalBytes = totalBytes,
            BytesReceived = state == DownloadState.Completed ? Math.Max(0, totalBytes) : 0,
            State = state,
            StartedUtc = DateTime.UtcNow
        };
        Downloads.Insert(0, item);
        Storage.SaveDownloads(Downloads);
        return item;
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

    public void DismissUpdateNotification()
    {
        if (UpdateBannerDismissed) return;
        UpdateBannerDismissed = true;
    }

    public void SaveSessionQuietly()
    {
        try
        {
            var snapshot = SessionPrivacySnapshot.Create(Session, _privateTabIds, _normalSelection);
            long generation = Interlocked.Increment(ref _sessionSaveGeneration);
            _ = Task.Run(() =>
            {
                try
                {
                    lock (_saveIoLock)
                    {
                        if (generation == Interlocked.Read(ref _sessionSaveGeneration))
                            Storage.SaveSession(snapshot);
                    }
                }
                catch (Exception ex)
                {
                    Storage.LogError("Mobile.SaveSession", ex);
                }
            });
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
            Spaces = SessionPrivacySnapshot.Create(Session, _privateTabIds, _normalSelection).Spaces.ToList(),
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
        MainThread.BeginInvokeOnMainThread(() => XerThemeManager.ApplyTheme(Settings.Theme));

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

    private void MarkActiveFlags(Space space)
    {
        foreach (var t in AllTabs)
            t.IsActive = space.Id == Session.ActiveSpaceId && t.SpaceId == space.Id && string.Equals(t.Id, space.ActiveTabId, StringComparison.Ordinal);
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
