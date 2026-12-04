using System.Collections;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using SearchBrowser.Helpers;
using SearchBrowser.Models;
using SearchBrowser.Services;
using SearchBrowser.Views;

namespace SearchBrowser;

public partial class App : Application
{
    private static readonly string PipeName =
        $"SearchBrowser_Pipe_{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserName)))[..12]}";

    private CancellationTokenSource? _pipeCts;
    private int _themeAnimationGeneration;
    private readonly object _asyncSaveIoLock = new();
    private CancellationTokenSource? _historyDebounceCts;
    private CancellationTokenSource? _downloadsDebounceCts;
    private List<HistoryEntry>? _pendingHistorySnapshot;
    private List<DownloadItem>? _pendingDownloadsSnapshot;
    private long _historySaveGeneration;
    private long _downloadsSaveGeneration;
    public StorageService Storage { get; private set; } = null!;
    public FilterListService FilterLists { get; private set; } = null!;
    public AdBlockService AdBlock { get; private set; } = null!;
    public WebViewEnvironmentManager EnvironmentManager { get; private set; } = null!;
    public FaviconService Favicons { get; private set; } = null!;
    public PasswordVaultService Vault { get; private set; } = null!;
    public SiteDiagnosticsService SiteDiagnostics { get; private set; } = null!;
    public AdaptiveShieldService AdaptiveShield { get; } = new();
    public FingerprintProtectionService FingerprintProtection { get; } = new();

    public AppSettings Settings { get; private set; } = null!;
    public SessionState Session { get; private set; } = null!;
    public List<HistoryEntry> History { get; private set; } = [];
    public ObservableCollection<DownloadItem> Downloads { get; } = [];
    public ObservableCollection<BookmarkItem> Bookmarks { get; } = [];
    public bool RecoveredFromCrash { get; private set; }
    public AppUpdateService.ReleaseCheckResult? AvailableUpdate { get; private set; }
    public bool UpdateBannerDismissed { get; private set; }

    public event Action<bool>? ThemeChanged;
    public event EventHandler? HistoryChanged;
    public event EventHandler<AppUpdateService.ReleaseCheckResult>? UpdateAvailable;
    public event EventHandler? UpdateBannerDismissalChanged;

    public bool IsDarkTheme => !string.Equals(Settings?.Theme, "Light", StringComparison.OrdinalIgnoreCase);
    public Task FilterListsReady { get; private set; } = Task.CompletedTask;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var launchUrl = DefaultBrowserService.ExtractLaunchUrlFromArgs(e.Args);
        if (!string.IsNullOrEmpty(launchUrl) && TryForwardUrlToRunningInstance(launchUrl))
        {
            Shutdown();
            return;
        }

        Storage = new StorageService();
        if (!Storage.DataDirectoryAclApplied &&
            !Views.SearchDialogWindow.Confirm(
                null,
                "Browser data protection warning",
                $"Windows could not restrict access to the browser data folder. Cookies, history, open tabs, and other local data may be accessible to other Windows accounts. Continue anyway? Check {Storage.CrashLogPath} for details.",
                confirmLabel: "Continue Anyway",
                cancelLabel: "Exit",
                eyebrow: "SECURITY WARNING",
                isWarning: true))
        {
            Shutdown();
            return;
        }

        RecoveredFromCrash = Storage.WasUncleanShutdown;
        Storage.MarkSessionStarted();
        FilterLists = new FilterListService(Storage);
        AdBlock = new AdBlockService(FilterLists);
        EnvironmentManager = new WebViewEnvironmentManager(Storage, () => Settings);
        Favicons = new FaviconService(Storage);
        Vault = new PasswordVaultService(Storage);

        DispatcherUnhandledException += App_DispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
        TaskScheduler.UnobservedTaskException += TaskScheduler_UnobservedTaskException;

        Settings = Storage.LoadSettings();
        SiteDiagnostics = new SiteDiagnosticsService(Storage.SiteDiagnosticsPath, () => Settings.SiteDiagnosticsEnabled);
        Session = Storage.LoadSession();

        if (!Settings.RestoreSessionOnStart)
        {
            foreach (var space in Session.Spaces)
            {
                space.Tabs.Clear();
                space.SplitTabIds.Clear();
                var tab = new BrowserTab
                {
                    SpaceId = space.Id,
                    Url = "search://newtab",
                    Title = "New Tab",
                    DisplayHost = "New Tab",
                    Monogram = "X"
                };
                space.Tabs.Add(tab);
                space.ActiveTabId = tab.Id;
                space.RefreshViews();
            }
            Storage.SaveSession(Session);
        }

        History = Storage.LoadHistory();
        foreach (var b in Storage.LoadBookmarks())
        {
            var cached = Favicons.TryGetCached(b.DisplayHost);
            if (cached != null)
                b.FaviconImage = cached;
            Bookmarks.Add(b);
        }
        foreach (var d in Storage.LoadDownloads())
            Downloads.Add(d);
        Downloads.CollectionChanged += (_, _) => QueueSaveDownloads();

        ApplyTheme(Settings.Theme, persist: false);
        MotionSettings.Sync(Settings.EnableAnimations);

        FilterListsReady = InitializeFilterListsAsync();
        _ = UpdateStaleFilterListsAfterStartupAsync();
        StartPipeServer();

        var mainWindow = new MainWindow(this, isPrivate: false, initialSpace: null, initialUrl: launchUrl);
        MainWindow = mainWindow;
        mainWindow.Show();

        _ = CheckForReleaseUpdatesOnStartupAsync();
    }

    public void DismissUpdateNotification()
    {
        if (UpdateBannerDismissed)
            return;

        UpdateBannerDismissed = true;
        UpdateBannerDismissalChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task CheckForReleaseUpdatesOnStartupAsync()
    {
        try
        {
            var repo = AppUpdateService.GetConfiguredReleaseRepository();
            if (AppUpdateService.IsPlaceholderReleaseRepository(repo))
                return;

            var rel = await AppUpdateService.CheckLatestReleaseAsync();
            if (!rel.Success || !rel.UpdateAvailable)
                return;

            AvailableUpdate = rel;
            _ = Dispatcher.BeginInvoke(() => UpdateAvailable?.Invoke(this, rel));
        }
        catch
        {
            // Ignore offline/network errors on silent startup check
        }
    }

    private async Task InitializeFilterListsAsync()
    {
        try
        {
            await FilterLists.LoadCachedListsAsync(Settings);
        }
        catch (Exception ex)
        {
            Storage.LogError("InitializeFilterListsAsync", ex);
        }
    }

    private async Task UpdateStaleFilterListsAfterStartupAsync()
    {
        await FilterListsReady;
        try
        {
            if (FilterLists.NeedsAutoUpdate(Settings))
                await FilterLists.UpdateStaleSubscriptionsAsync(Settings);
        }
        catch (Exception ex)
        {
            Storage.LogError("UpdateStaleFilterListsAfterStartupAsync", ex);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        FlushPendingStorageWrites();
        Storage?.MarkCleanShutdown();
        _pipeCts?.Cancel();
        _pipeCts?.Dispose();
        FingerprintProtection.Dispose();
        base.OnExit(e);
    }

    private static bool TryForwardUrlToRunningInstance(string url)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(200);
            using var writer = new StreamWriter(client, Encoding.UTF8) { AutoFlush = true };
            writer.WriteLine(url);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void StartPipeServer()
    {
        _pipeCts = new CancellationTokenSource();
        var token = _pipeCts.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        PipeName,
                        PipeDirection.In,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync(token);
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    var line = await reader.ReadLineAsync(token);
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        _ = Dispatcher.BeginInvoke(() =>
                        {
                            var target = Windows.OfType<MainWindow>().FirstOrDefault(w => !w.IsPrivateWindow)
                                         ?? OpenNewWindow(isPrivate: false);
                            target.OpenExternalUrl(line.Trim());
                        });
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    await Task.Delay(250, token);
                }
            }
        }, token);
    }

    public MainWindow OpenNewWindow(bool isPrivate = false, Space? initialSpace = null, string? initialUrl = null)
    {
        var win = new MainWindow(this, isPrivate, initialSpace, initialUrl);
        if (!isPrivate && MainWindow == null)
            MainWindow = win;
        win.Show();
        win.Activate();
        return win;
    }

    public bool ReplaceSettings(AppSettings next)
    {
        Settings = StorageService.NormalizeSettings(next);
        MotionSettings.Sync(Settings.EnableAnimations);
        return Storage.SaveSettings(Settings);
    }

    public void ReloadRecoveryData(RecoveryDataKind kind)
    {
        switch (kind)
        {
            case RecoveryDataKind.Settings:
                Settings = Storage.LoadSettings();
                MotionSettings.Sync(Settings.EnableAnimations);
                break;
            case RecoveryDataKind.Session:
                Session = Storage.LoadSession();
                break;
            case RecoveryDataKind.Bookmarks:
                Bookmarks.Clear();
                foreach (var bookmark in Storage.LoadBookmarks())
                {
                    var cached = Favicons.TryGetCached(bookmark.DisplayHost);
                    if (cached != null)
                        bookmark.FaviconImage = cached;
                    Bookmarks.Add(bookmark);
                }
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }

    public void ApplyTheme(string themeName, bool persist = true)
    {
        var normalized = string.Equals(themeName, "Light", StringComparison.OrdinalIgnoreCase)
            ? "Light"
            : "Dark";

        Settings.Theme = normalized;
        var dictUri = new Uri($"Themes/{normalized}Theme.xaml", UriKind.Relative);
        var newThemeDict = new ResourceDictionary { Source = dictUri };

        var merged = Resources.MergedDictionaries;
        bool animate = MotionSettings.IsMotionEnabled() &&
                       merged.Count > 0 &&
                       Windows.OfType<Window>().Any(w => w.IsVisible);

        if (animate)
        {
            var currentDict = merged[0];
            var liveDict = new ResourceDictionary();
            var dur = TimeSpan.FromMilliseconds(320);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

            foreach (DictionaryEntry entry in newThemeDict)
            {
                if (entry.Value is SolidColorBrush targetBrush &&
                    currentDict.Contains(entry.Key) &&
                    currentDict[entry.Key] is SolidColorBrush currentBrush)
                {
                    var mutable = new SolidColorBrush(currentBrush.Color);
                    if (mutable.Color != targetBrush.Color && !mutable.IsFrozen)
                    {
                        // Start the animation BEFORE putting the brush into a ResourceDictionary
                        // so WPF cannot freeze it during resource invalidation.
                        mutable.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(currentBrush.Color, targetBrush.Color, dur)
                        {
                            EasingFunction = ease
                        });
                    }
                    liveDict[entry.Key] = mutable;
                }
                else
                {
                    liveDict[entry.Key] = entry.Value;
                }
            }

            int gen = ++_themeAnimationGeneration;
            merged[0] = liveDict;

            var finalizeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(360) };
            finalizeTimer.Tick += (_, _) =>
            {
                finalizeTimer.Stop();
                if (gen == _themeAnimationGeneration && merged.Count > 0)
                    merged[0] = newThemeDict;
            };
            finalizeTimer.Start();
        }
        else
        {
            _themeAnimationGeneration++;
            if (merged.Count > 0)
                merged[0] = newThemeDict;
            else
                merged.Add(newThemeDict);
        }

        bool isDark = normalized == "Dark";
        foreach (Window win in Windows)
        {
            Win32WindowHelper.ApplyWindowChromeEffects(win, isDark);
        }

        if (persist)
            Storage.SaveSettings(Settings);

        ThemeChanged?.Invoke(isDark);
    }

    public string? RecordHistory(string url, string title, string spaceId)
    {
        if (Storage.HistoryLoadFailed || string.IsNullOrWhiteSpace(url) || url.StartsWith("search://", StringComparison.OrdinalIgnoreCase))
            return null;

        History.Insert(0, new HistoryEntry
        {
            Url = url,
            Title = string.IsNullOrWhiteSpace(title) ? SearchEngineService.GetDisplayHost(url) : title,
            VisitedUtc = DateTime.UtcNow,
            SpaceId = spaceId
        });

        if (History.Count > 5000)
            History.RemoveRange(5000, History.Count - 5000);

        QueueSaveHistory();
        return History[0].Id;
    }

    public void UpdateHistoryTitle(string? id, string url, string title)
    {
        if (id == null || string.IsNullOrWhiteSpace(title)) return;
        var entry = History.FirstOrDefault(h => h.Id == id && h.Url == url);
        if (entry == null || entry.Title == title) return;
        entry.Title = title;
        QueueSaveHistory();
    }

    public bool RemoveHistoryVisit(string id)
    {
        if (Storage.HistoryLoadFailed) throw new IOException("History storage must be recovered before deletion.");
        int index = History.FindIndex(h => string.Equals(h.Id, id, StringComparison.Ordinal));
        if (index < 0) return false;
        History.RemoveAt(index);
        PersistHistoryDeletion();
        return true;
    }

    public bool RetryHistoryLoad()
    {
        if (!Storage.HistoryLoadFailed) return true;
        var loaded = Storage.LoadHistory();
        if (Storage.HistoryLoadFailed) return false;
        History = loaded;
        HistoryChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public int RemoveHistoryUrl(string url)
        => RemoveHistoryVisits(h => string.Equals(h.Url, url, StringComparison.OrdinalIgnoreCase));

    public int RemoveHistoryVisits(Predicate<HistoryEntry> match)
    {
        if (Storage.HistoryLoadFailed) throw new IOException("History storage must be recovered before deletion.");
        int count = History.RemoveAll(match);
        if (count > 0) PersistHistoryDeletion();
        return count;
    }

    public void ClearHistoryRange(TimeSpan? range)
    {
        if (Storage.HistoryLoadFailed) throw new IOException("History storage must be recovered before deletion.");
        if (range == null)
        {
            History.Clear();
        }
        else
        {
            var cutoff = DateTime.UtcNow - range.Value;
            History.RemoveAll(h => DesktopHistoryPolicy.KnownUtc(h.VisitedUtc) is { } utc && utc >= cutoff);
        }
        PersistHistoryDeletion();
    }

    private void PersistHistoryDeletion()
    {
        _historyDebounceCts?.Cancel();
        Interlocked.Increment(ref _historySaveGeneration);
        Volatile.Write(ref _pendingHistorySnapshot, null);
        bool saved;
        lock (_asyncSaveIoLock)
            saved = Storage.TrySaveHistory(History);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
        if (!saved) throw new IOException("History deletion could not be saved.");
    }

    public bool SaveBookmarks()
    {
        return Storage.SaveBookmarks(Bookmarks);
    }

    public void SaveDownloads()
    {
        _downloadsDebounceCts?.Cancel();
        Interlocked.Increment(ref _downloadsSaveGeneration);
        Volatile.Write(ref _pendingDownloadsSnapshot, null);
        lock (_asyncSaveIoLock)
            Storage.SaveDownloads(Downloads);
    }

    public void QueueSaveDownloads()
    {
        if (Storage == null)
            return;

        var snapshot = Downloads
            .OrderByDescending(d => d.StartedUtc)
            .Take(200)
            .Select(d => new DownloadItem
            {
                Id = d.Id,
                FailureReason = d.FailureReason,
                FileName = d.FileName,
                FullPath = d.FullPath,
                Url = d.Url,
                BytesReceived = d.BytesReceived,
                TotalBytes = d.TotalBytes,
                State = d.State,
                StartedUtc = d.StartedUtc
            })
            .ToList();

        var generation = Interlocked.Increment(ref _downloadsSaveGeneration);
        Volatile.Write(ref _pendingDownloadsSnapshot, snapshot);
        _downloadsDebounceCts?.Cancel();
        _downloadsDebounceCts?.Dispose();
        var cts = new CancellationTokenSource();
        _downloadsDebounceCts = cts;
        var token = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(500, token);
                lock (_asyncSaveIoLock)
                {
                    if (generation == Volatile.Read(ref _downloadsSaveGeneration))
                    {
                        Storage.SaveDownloads(snapshot);
                        Interlocked.CompareExchange(ref _pendingDownloadsSnapshot, null, snapshot);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Coalesced into a newer queued save or flushed directly.
            }
            catch (Exception ex)
            {
                Storage.LogError("QueueSaveDownloads", ex);
            }
        });
    }

    public void QueueSaveHistory()
    {
        HistoryChanged?.Invoke(this, EventArgs.Empty);
        if (Storage == null || Storage.HistoryLoadFailed)
            return;

        var snapshot = History
            .Take(5000)
            .Select(h => new HistoryEntry
            {
                Id = h.Id,
                Url = h.Url,
                Title = h.Title,
                VisitedUtc = h.VisitedUtc,
                SpaceId = h.SpaceId
            })
            .ToList();

        var generation = Interlocked.Increment(ref _historySaveGeneration);
        Volatile.Write(ref _pendingHistorySnapshot, snapshot);
        _historyDebounceCts?.Cancel();
        _historyDebounceCts?.Dispose();
        var cts = new CancellationTokenSource();
        _historyDebounceCts = cts;
        var token = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(1500, token);
                lock (_asyncSaveIoLock)
                {
                    if (generation == Volatile.Read(ref _historySaveGeneration))
                    {
                        Storage.SaveHistory(snapshot);
                        Interlocked.CompareExchange(ref _pendingHistorySnapshot, null, snapshot);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Coalesced into a newer queued save or flushed directly.
            }
            catch (Exception ex)
            {
                Storage.LogError("QueueSaveHistory", ex);
            }
        });
    }

    public void FlushPendingStorageWrites()
    {
        if (Storage == null)
            return;

        _historyDebounceCts?.Cancel();
        _historyDebounceCts?.Dispose();
        _historyDebounceCts = null;
        _downloadsDebounceCts?.Cancel();
        _downloadsDebounceCts?.Dispose();
        _downloadsDebounceCts = null;

        var pendingHistory = Interlocked.Exchange(ref _pendingHistorySnapshot, null);
        var pendingDownloads = Interlocked.Exchange(ref _pendingDownloadsSnapshot, null);

        lock (_asyncSaveIoLock)
        {
            if (pendingHistory != null)
                Storage.SaveHistory(pendingHistory);
            if (pendingDownloads != null)
                Storage.SaveDownloads(pendingDownloads);
        }
    }

    private void App_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Storage.LogError("DispatcherUnhandledException", e.Exception);
    }

    private void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
            Storage.LogError("AppDomain.UnhandledException", ex);
    }

    private void TaskScheduler_UnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Storage.LogError("TaskScheduler.UnobservedTaskException", e.Exception);
        e.SetObserved();
    }
}
