using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media.Imaging;
using SearchBrowser.Controls;
using SearchBrowser.Helpers;
using SearchBrowser.Models;
using SearchBrowser.Services;
using Xunit;

namespace SearchBrowser.Tests;

[Collection("WPF tests")]
public sealed class MemoryLeakTests
{
    [Fact]
    public void ProcessMetricsHelper_SamplesCurrentProcessPrivateMemory()
    {
        var sample = ProcessMetricsHelper.SampleProcess(Environment.ProcessId);
        Assert.NotNull(sample);
        Assert.True(sample.PrivateBytes > 0);
        Assert.True(sample.PrivateWorkingSetBytes > 0);
        Assert.True(sample.WorkingSetBytes >= sample.PrivateWorkingSetBytes);
        Assert.True(sample.HandleCount > 0);
        Assert.True(sample.ThreadCount > 0);
    }

    [Fact]
    public void FaviconService_MemoryCacheIsBoundedAt512Entries()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"FaviconBound_{Guid.NewGuid():N}");
        try
        {
            var storage = new StorageService(tempDir);
            var favicons = new FaviconService(storage);
            // Minimal valid 1x1 PNG bytes
            byte[] png = Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");

            for (int i = 0; i < 600; i++)
            {
                using var ms = new MemoryStream(png);
                Assert.NotNull(favicons.SaveFromStream($"host{i}.example", ms));
            }

            var cacheField = typeof(FaviconService).GetField("_memoryCache", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var cache = (System.Collections.IDictionary)cacheField.GetValue(favicons)!;
            Assert.True(cache.Count <= 512, $"Expected bounded cache <= 512, got {cache.Count}");
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task DisposedBrowserPaneHost_IsCollectedWithoutStrongRetention()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"PaneLeak_{Guid.NewGuid():N}");
        try
        {
            var space = new Space { Id = "leak-space", ProfileFolderName = "leak_space" };
            var refs = await RunIsolatedPaneLifecycleAsync(space);

            // Explicit test-only GC + STA dispatcher pump to assert zero strong retention after Dispose().
            for (int i = 0; i < 4; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                await WpfTestHost.RunAsync(async _ =>
                {
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.SystemIdle);
                });
                GC.Collect();
            }

            bool paneAlive = refs.Pane.TryGetTarget(out _);
            bool tabAlive = refs.Tab.TryGetTarget(out _);
            bool winAlive = refs.Window.TryGetTarget(out _);
            bool wvAlive = refs.WebView.TryGetTarget(out _);
            bool ntvAlive = refs.NewTab.TryGetTarget(out _);
            bool noNavPaneAlive = refs.NoNavPane.TryGetTarget(out _);
            Assert.False(paneAlive, $"Disposed BrowserPaneHost retained (pane={paneAlive}, tab={tabAlive}, win={winAlive}, webView={wvAlive}, newTab={ntvAlive}, noNavPane={noNavPaneAlive}).");
            Assert.False(tabAlive, "Closed BrowserTab was retained by a strong reference.");
        }
        finally
        {
            TryDeleteTempDirectory(tempDir);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<(WeakReference<BrowserPaneHost> Pane, WeakReference<BrowserTab> Tab, WeakReference<Window> Window, WeakReference<object?> WebView, WeakReference<NewTabView> NewTab, WeakReference<BrowserPaneHost> NoNavPane)> RunIsolatedPaneLifecycleAsync(Space space)
    {
        WeakReference<BrowserPaneHost>? weakPane = null;
        WeakReference<BrowserTab>? weakTab = null;
        WeakReference<Window>? weakWin = null;
        WeakReference<object?>? weakWv = null;
        WeakReference<NewTabView>? weakNtv = null;
        WeakReference<BrowserPaneHost>? weakNoNav = null;

        await WpfTestHost.RunAsync(async app =>
        {
            var tempDir = Path.Combine(Path.GetTempPath(), $"PaneInner_{Guid.NewGuid():N}");
            var storage = new StorageService(tempDir);
            var settings = new AppSettings { AutoUpdateFilterLists = false };
            var filters = new FilterListService(storage);
            await filters.LoadCachedListsAsync(settings);

            SetAppProperty(app, nameof(App.Storage), storage);
            SetAppProperty(app, nameof(App.Settings), settings);
            SetAppProperty(app, nameof(App.Session), new SessionState());
            SetAppProperty(app, nameof(App.FilterLists), filters);
            SetAppProperty(app, nameof(App.AdBlock), new AdBlockService(filters));
            SetAppProperty(app, nameof(App.EnvironmentManager), new WebViewEnvironmentManager(storage, () => settings));
            SetAppProperty(app, nameof(App.Favicons), new FaviconService(storage));
            SetAppProperty(app, nameof(App.SiteDiagnostics), new SiteDiagnosticsService(storage.SiteDiagnosticsPath, () => false));

            weakNoNav = CreateAndDisposeNoNavPane(app, space);

            await CreateAndDisposePaneAsync(app, space,
                wPane => weakPane = wPane,
                wTab => weakTab = wTab,
                wWin => weakWin = wWin,
                wWv => weakWv = wWv,
                wNtv => weakNtv = wNtv);
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        });

        return (weakPane!, weakTab!, weakWin!, weakWv!, weakNtv!, weakNoNav!);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<BrowserPaneHost> CreateAndDisposeNoNavPane(App app, Space space)
    {
        var pane = new BrowserPaneHost(app, space, new BrowserTab { SpaceId = space.Id });
        var w = new WeakReference<BrowserPaneHost>(pane);
        var win = new Window
        {
            Content = pane,
            Width = 320,
            Height = 240,
            Left = -10000,
            Top = -10000,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.ToolWindow
        };
        try
        {
            win.Show();
            win.UpdateLayout();
        }
        finally
        {
            pane.Dispose();
            win.Content = null;
            win.Close();
        }
        return w;
    }

    [Fact]
    public async Task TryDiscardAsync_SkipsStateSensitiveTabs_AndRestoresIdleTabsOnWake()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"PaneDiscard_{Guid.NewGuid():N}");
        try
        {
            await WpfTestHost.RunAsync(async app =>
            {
                var storage = new StorageService(tempDir);
                var settings = new AppSettings { AutoUpdateFilterLists = false };
                var filters = new FilterListService(storage);
                await filters.LoadCachedListsAsync(settings);

                SetAppProperty(app, nameof(App.Storage), storage);
                SetAppProperty(app, nameof(App.Settings), settings);
                SetAppProperty(app, nameof(App.Session), new SessionState());
                SetAppProperty(app, nameof(App.FilterLists), filters);
                SetAppProperty(app, nameof(App.AdBlock), new AdBlockService(filters));
                SetAppProperty(app, nameof(App.EnvironmentManager), new WebViewEnvironmentManager(storage, () => settings));
                SetAppProperty(app, nameof(App.Favicons), new FaviconService(storage));
                SetAppProperty(app, nameof(App.SiteDiagnostics), new SiteDiagnosticsService(storage.SiteDiagnosticsPath, () => false));

                var space = new Space { Id = "discard-space", ProfileFolderName = "discard_space" };
                var idleTab = new BrowserTab { SpaceId = space.Id, Url = "about:blank", Title = "Idle Tab" };
                var checkoutTab = new BrowserTab { SpaceId = space.Id, Url = "https://checkout.stripe.com/c/pay/test", Title = "Checkout" };

                var idlePane = new BrowserPaneHost(app, space, idleTab) { Visibility = Visibility.Visible };
                var checkoutPane = new BrowserPaneHost(app, space, checkoutTab) { Visibility = Visibility.Collapsed };

                var window = new Window
                {
                    Content = new System.Windows.Controls.Grid { Children = { idlePane, checkoutPane } },
                    Width = 320,
                    Height = 240,
                    Left = -10000,
                    Top = -10000,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                    WindowStyle = WindowStyle.ToolWindow
                };

                try
                {
                    window.Show();
                    await idlePane.NavigateAsync("about:blank");
                    await checkoutPane.NavigateAsync("about:blank");
                    await Task.Delay(250);

                    idlePane.Visibility = Visibility.Collapsed;
                    Assert.True(await idlePane.TryDiscardAsync());
                    Assert.False(idlePane.IsWebViewInitialized);
                    Assert.True(idleTab.IsSleeping);

                    // State-sensitive checkout tab must never be discarded automatically.
                    checkoutTab.Url = "https://checkout.stripe.com/c/pay/test";
                    Assert.False(await checkoutPane.TryDiscardAsync());
                    Assert.True(checkoutPane.IsWebViewInitialized);

                    // Waking a discarded tab restores it.
                    idlePane.Visibility = Visibility.Visible;
                    idlePane.WakeIfSleeping();
                    Assert.False(idleTab.IsSleeping);
                    await Task.Delay(300);
                    Assert.True(idlePane.IsWebViewInitialized);
                }
                finally
                {
                    window.Content = null;
                    window.Close();
                    idlePane.Dispose();
                    checkoutPane.Dispose();
                }
            });
        }
        finally
        {
            TryDeleteTempDirectory(tempDir);
        }
    }

    private static void TryDeleteTempDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // WebView2 browser subprocesses may hold lockfile briefly during exit.
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task CreateAndDisposePaneAsync(
        App app,
        Space space,
        Action<WeakReference<BrowserPaneHost>> setWeakPane,
        Action<WeakReference<BrowserTab>> setWeakTab,
        Action<WeakReference<Window>> setWeakWin,
        Action<WeakReference<object?>> setWeakWv,
        Action<WeakReference<NewTabView>> setWeakNtv)
    {
        var tab = new BrowserTab { SpaceId = space.Id };
        var pane = new BrowserPaneHost(app, space, tab);
        setWeakPane(new WeakReference<BrowserPaneHost>(pane));
        setWeakTab(new WeakReference<BrowserTab>(tab));
        var ntvField = typeof(BrowserPaneHost).GetField("_newTabView", BindingFlags.Instance | BindingFlags.NonPublic)!;
        setWeakNtv(new WeakReference<NewTabView>((NewTabView)ntvField.GetValue(pane)!));

        var window = new Window
        {
            Content = pane,
            Width = 320,
            Height = 240,
            Left = -10000,
            Top = -10000,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.ToolWindow
        };
        setWeakWin(new WeakReference<Window>(window));
        try
        {
            window.Show();
            await pane.NavigateAsync("about:blank");
            await Task.Delay(350);
            var wvField = typeof(BrowserPaneHost).GetField("_webView", BindingFlags.Instance | BindingFlags.NonPublic)!;
            setWeakWv(new WeakReference<object?>(wvField.GetValue(pane)));
        }
        finally
        {
            pane.Dispose();
            window.Content = null;
            window.Close();
        }
    }

    private static void SetAppProperty(App app, string propertyName, object value)
    {
        typeof(App).GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .SetValue(app, value);
    }
}
