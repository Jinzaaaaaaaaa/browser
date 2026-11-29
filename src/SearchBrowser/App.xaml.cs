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
    public StorageService Storage { get; private set; } = null!;
    public FilterListService FilterLists { get; private set; } = null!;
    public AdBlockService AdBlock { get; private set; } = null!;
    public WebViewEnvironmentManager EnvironmentManager { get; private set; } = null!;
    public FaviconService Favicons { get; private set; } = null!;
    public PasswordVaultService Vault { get; private set; } = null!;
    public SiteDiagnosticsService SiteDiagnostics { get; private set; } = null!;

    public AppSettings Settings { get; private set; } = null!;
    public SessionState Session { get; private set; } = null!;
    public List<HistoryEntry> History { get; private set; } = [];
    public ObservableCollection<DownloadItem> Downloads { get; } = [];
    public ObservableCollection<BookmarkItem> Bookmarks { get; } = [];
    public bool RecoveredFromCrash { get; private set; }

    public event Action<bool>? ThemeChanged;

    public bool IsDarkTheme => !string.Equals(Settings?.Theme, "Light", StringComparison.OrdinalIgnoreCase);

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
                    Monogram = "S"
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
        Downloads.CollectionChanged += (_, _) => Storage.SaveDownloads(Downloads);

        ApplyTheme(Settings.Theme, persist: false);
        MotionSettings.Sync(Settings.EnableAnimations);

        _ = InitializeFilterListsAsync();
        StartPipeServer();

        var mainWindow = new MainWindow(this, isPrivate: false, initialSpace: null, initialUrl: launchUrl);
        MainWindow = mainWindow;
        mainWindow.Show();
    }

    private async Task InitializeFilterListsAsync()
    {
        try
        {
            await FilterLists.LoadCachedListsAsync(Settings);
            if (FilterLists.NeedsAutoUpdate(Settings))
            {
                await FilterLists.UpdateStaleSubscriptionsAsync(Settings);
            }
        }
        catch (Exception ex)
        {
            Storage.LogError("InitializeFilterListsAsync", ex);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Storage?.MarkCleanShutdown();
        _pipeCts?.Cancel();
        _pipeCts?.Dispose();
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

    public void RecordHistory(string url, string title, string spaceId)
    {
        if (string.IsNullOrWhiteSpace(url) || url.StartsWith("search://", StringComparison.OrdinalIgnoreCase))
            return;

        if (History.Count > 0 &&
            string.Equals(History[0].Url, url, StringComparison.OrdinalIgnoreCase) &&
            (DateTime.UtcNow - History[0].VisitedUtc).TotalSeconds < 10)
        {
            History[0].Title = string.IsNullOrWhiteSpace(title) ? History[0].Title : title;
            return;
        }

        History.Insert(0, new HistoryEntry
        {
            Url = url,
            Title = string.IsNullOrWhiteSpace(title) ? SearchEngineService.GetDisplayHost(url) : title,
            VisitedUtc = DateTime.UtcNow,
            SpaceId = spaceId
        });

        if (History.Count > 5000)
            History.RemoveRange(5000, History.Count - 5000);

        Storage.SaveHistory(History);
    }

    public void ClearHistoryRange(TimeSpan? range)
    {
        if (range == null)
        {
            History.Clear();
        }
        else
        {
            var cutoff = DateTime.UtcNow - range.Value;
            History.RemoveAll(h => h.VisitedUtc >= cutoff);
        }
        Storage.SaveHistory(History);
    }

    public bool SaveBookmarks()
    {
        return Storage.SaveBookmarks(Bookmarks);
    }

    public void SaveDownloads()
    {
        Storage.SaveDownloads(Downloads);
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
