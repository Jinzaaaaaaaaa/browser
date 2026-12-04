using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SearchBrowser;
using SearchBrowser.Controls;
using SearchBrowser.Models;
using SearchBrowser.Services;

namespace SearchBrowser.BenchHarness;

internal static class Program
{
    private sealed class BenchApp : App
    {
        protected override void OnStartup(StartupEventArgs e) { }
        protected override void OnExit(ExitEventArgs e) { }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        string mode = "memory";
        string prefix = "phase1-memory-baseline";
        int stressOps = 520;
        double durationMinutes = 0;
        bool hold = args.Contains("--hold", StringComparer.OrdinalIgnoreCase);
        string outputDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "outputs", "benchmarks"));
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        foreach (var arg in args)
        {
            if (arg.StartsWith("--mode=", StringComparison.OrdinalIgnoreCase))
                mode = arg["--mode=".Length..];
            else if (arg.StartsWith("--prefix=", StringComparison.OrdinalIgnoreCase))
                prefix = arg["--prefix=".Length..];
            else if (arg.StartsWith("--ops=", StringComparison.OrdinalIgnoreCase) && int.TryParse(arg["--ops=".Length..], out int parsedOps))
                stressOps = Math.Max(1, parsedOps);
            else if (arg.StartsWith("--duration-minutes=", StringComparison.OrdinalIgnoreCase) && double.TryParse(arg["--duration-minutes=".Length..], out double parsedMins))
                durationMinutes = Math.Max(0, parsedMins);
            else if (arg.StartsWith("--duration-hours=", StringComparison.OrdinalIgnoreCase) && double.TryParse(arg["--duration-hours=".Length..], out double parsedHrs))
                durationMinutes = Math.Max(0, parsedHrs * 60.0);
            else if (!arg.StartsWith("--", StringComparison.Ordinal))
                outputDir = Path.GetFullPath(arg);
        }

        Directory.CreateDirectory(outputDir);

        int exitCode = 0;
        var done = new ManualResetEventSlim(false);
        Exception? failure = null;

        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            var app = new BenchApp { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/Xer;component/Themes/DarkTheme.xaml", UriKind.Relative)
            });
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/Xer;component/Themes/SharedStyles.xaml", UriKind.Relative)
            });

            _ = dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    if (mode.Equals("desktop-management", StringComparison.OrdinalIgnoreCase))
                        await DesktopManagementEvaluator.RunAsync(app, outputDir, hold);
                    else if (mode.Equals("adblock", StringComparison.OrdinalIgnoreCase))
                        await AdBlockEvaluator.RunAsync(app, repoRoot, outputDir);
                    else if (mode.Equals("compat", StringComparison.OrdinalIgnoreCase))
                        await CompatEvaluator.RunAsync(app, repoRoot, outputDir);
                    else if (mode.Equals("stress", StringComparison.OrdinalIgnoreCase))
                        await StressRunner.RunAsync(app, repoRoot, outputDir, stressOps, durationMinutes);
                    else
                        await RunPhase1MemoryProfileAsync(app, outputDir, prefix);
                }
                catch (Exception ex)
                {
                    failure = ex;
                    exitCode = 1;
                }
                finally
                {
                    dispatcher.InvokeShutdown();
                    done.Set();
                }
            }));

            Dispatcher.Run();
        }) { IsBackground = false };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        done.Wait();

        if (failure != null)
        {
            Console.Error.WriteLine(failure);
            return 1;
        }
        return exitCode;
    }

    private static async Task RunPhase1MemoryProfileAsync(App app, string outputDir, string prefix)
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"SearchBrowserBench_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        using var server = new LocalFixtureServer();
        var snapshots = new List<MemorySnapshot>();
        var weakTabs = new List<WeakReference<BrowserTab>>();
        var weakPanes = new List<WeakReference<BrowserPaneHost>>();

        try
        {
            var storage = new StorageService(Path.Combine(tempRoot, "data"));
            var settings = new AppSettings
            {
                AdBlockEnabled = true,
                TrackerBlockEnabled = true,
                AutoUpdateFilterLists = false,
                StripTrackingParams = true,
                HttpsOnlyMode = false,
                FingerprintProtectionMode = FingerprintProtectionMode.Disabled
            };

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

            var space = new Space { Id = "bench-space", Name = "Bench", ProfileFolderName = "bench_profile" };
            var stageGrid = new Grid();
            var window = new Window
            {
                Title = "SearchBrowser Phase 1 Bench",
                Content = stageGrid,
                Width = 1024,
                Height = 720,
                Left = -10000,
                Top = -10000,
                Opacity = 0.01,
                ShowActivated = false,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.ToolWindow
            };

            var panes = new List<BrowserPaneHost>();

            async Task<BrowserPaneHost> OpenTabAsync(string path)
            {
                var tab = new BrowserTab { SpaceId = space.Id };
                space.Tabs.Add(tab);
                var pane = new BrowserPaneHost(app, space, tab, isPrivate: false)
                {
                    Visibility = Visibility.Visible
                };
                weakTabs.Add(new WeakReference<BrowserTab>(tab));
                weakPanes.Add(new WeakReference<BrowserPaneHost>(pane));

                var navDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnNav(object? s, EventArgs e) => navDone.TrySetResult(true);
                pane.NavigationSucceeded += OnNav;

                foreach (var existing in panes)
                    existing.Visibility = Visibility.Collapsed;

                panes.Add(pane);
                stageGrid.Children.Add(pane);

                await pane.NavigateAsync($"{server.BaseUrl}{path}");
                await Task.WhenAny(navDone.Task, Task.Delay(10000));
                pane.NavigationSucceeded -= OnNav;
                return pane;
            }

            void ClosePane(BrowserPaneHost pane)
            {
                panes.Remove(pane);
                space.Tabs.Remove(pane.Tab);
                stageGrid.Children.Remove(pane);
                pane.Dispose();
            }

            try
            {
                window.Show();
                window.UpdateLayout();

                snapshots.Add(await CaptureSnapshotAsync("00_host_baseline_before_webview", app, panes, weakTabs, weakPanes));

                // Scale ladder: 1, 5, 10, 20, 50 tabs
                int[] targets = [1, 5, 10, 20, 50];
                foreach (int targetCount in targets)
                {
                    while (panes.Count < targetCount)
                    {
                        await OpenTabAsync($"page-{panes.Count + 1}");
                    }
                    await Task.Delay(1200);
                    snapshots.Add(await CaptureSnapshotAsync($"01_awake_{targetCount}_tabs", app, panes, weakTabs, weakPanes));
                }

                // Sleep all 49 background tabs at 50 tabs
                int slept = 0;
                for (int i = 0; i < panes.Count - 1; i++)
                {
                    panes[i].Visibility = Visibility.Collapsed;
                    if (await panes[i].TrySleepAsync())
                        slept++;
                }
                await Task.Delay(2500);
                snapshots.Add(await CaptureSnapshotAsync($"02_sleeping_49_of_50_tabs_slept_{slept}", app, panes, weakTabs, weakPanes));

                // Wake 5 tabs to verify restoration
                for (int i = 0; i < 5 && i < panes.Count; i++)
                {
                    panes[i].WakeIfSleeping();
                }
                await Task.Delay(1000);
                snapshots.Add(await CaptureSnapshotAsync("03_woke_5_tabs_of_50", app, panes, weakTabs, weakPanes));

                // Deep-sleep discard 49 background tabs (releases renderer processes while preserving tab state)
                int discarded = 0;
                for (int i = 0; i < panes.Count - 1; i++)
                {
                    panes[i].Visibility = Visibility.Collapsed;
                    if (await panes[i].TryDiscardAsync())
                        discarded++;
                }
                await Task.Delay(2500);
                snapshots.Add(await CaptureSnapshotAsync($"03b_deep_sleep_discarded_{discarded}_of_50", app, panes, weakTabs, weakPanes));

                // Wake 2 discarded tabs to verify restoration
                for (int i = 0; i < 2 && i < panes.Count; i++)
                {
                    panes[i].WakeIfSleeping();
                }
                await Task.Delay(1500);
                snapshots.Add(await CaptureSnapshotAsync("03c_woke_2_discarded_tabs", app, panes, weakTabs, weakPanes));

                // Close down to 1 tab and observe natural memory recovery (no forced GC)
                while (panes.Count > 1)
                {
                    ClosePane(panes[0]);
                }
                panes[0].Visibility = Visibility.Visible;
                panes[0].WakeIfSleeping();
                snapshots.Add(await CaptureSnapshotAsync("04_after_close_49_tabs_immediate", app, panes, weakTabs, weakPanes));

                await Task.Delay(5000);
                snapshots.Add(await CaptureSnapshotAsync("05_after_close_49_tabs_settled_5s", app, panes, weakTabs, weakPanes));

                // Lifecycle churn: 40 cycles of open/navigate/sleep/wake/close
                for (int cycle = 0; cycle < 40; cycle++)
                {
                    var p = await OpenTabAsync($"churn-{cycle}");
                    p.Visibility = Visibility.Collapsed;
                    await p.TrySleepAsync();
                    p.WakeIfSleeping();
                    ClosePane(p);
                }
                panes[0].Visibility = Visibility.Visible;
                snapshots.Add(await CaptureSnapshotAsync("06_after_40_churn_cycles_immediate", app, panes, weakTabs, weakPanes));

                await Task.Delay(5000);
                snapshots.Add(await CaptureSnapshotAsync("07_after_40_churn_cycles_settled_5s", app, panes, weakTabs, weakPanes));
            }
            finally
            {
                while (panes.Count > 0)
                    ClosePane(panes[0]);
                window.Close();
            }

            WriteOutputs(outputDir, prefix, snapshots);
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempRoot))
                    Directory.Delete(tempRoot, recursive: true);
            }
            catch
            {
            }
        }
    }

    internal static async Task<MemorySnapshot> CaptureSnapshotAsync(
        string label,
        App app,
        IReadOnlyList<BrowserPaneHost> panes,
        List<WeakReference<BrowserTab>> weakTabs,
        List<WeakReference<BrowserPaneHost>> weakPanes)
    {
        var seenPids = new HashSet<int>();
        var samples = new List<ProcessSample>();

        using (var self = Process.GetCurrentProcess())
        {
            seenPids.Add(self.Id);
            if (Win32MemoryMetrics.SampleProcess(self.Id, "HostApp") is { } hostSample)
                samples.Add(hostSample);
        }

        foreach (var (_, env) in app.EnvironmentManager.GetInitializedEnvironments())
        {
            try
            {
                var extInfos = await env.GetProcessExtendedInfosAsync();
                foreach (var ext in extInfos)
                {
                    int pid = (int)ext.ProcessInfo.ProcessId;
                    if (!seenPids.Add(pid))
                        continue;

                    if (Win32MemoryMetrics.SampleProcess(pid, $"WebView2.{ext.ProcessInfo.Kind}") is { } procSample)
                        samples.Add(procSample);
                }
            }
            catch
            {
            }
        }

        int liveTabs = weakTabs.Count(w => w.TryGetTarget(out _));
        int livePanes = weakPanes.Count(w => w.TryGetTarget(out _));
        long gpuPriv = samples.Where(s => s.Kind.Equals("WebView2.Gpu", StringComparison.OrdinalIgnoreCase)).Sum(s => s.PrivateBytes);
        long gpuWs = samples.Where(s => s.Kind.Equals("WebView2.Gpu", StringComparison.OrdinalIgnoreCase)).Sum(s => s.WorkingSetBytes);

        var snap = new MemorySnapshot(
            label,
            DateTimeOffset.UtcNow,
            panes.Count,
            panes.Count(p => p.IsWebViewInitialized),
            panes.Count(p => p.IsSuspended || p.Tab.IsSleeping),
            GC.GetTotalMemory(forceFullCollection: false),
            samples.Count,
            samples.Sum(s => s.PrivateBytes),
            samples.Sum(s => s.PrivateWorkingSetBytes),
            samples.Sum(s => s.WorkingSetBytes),
            gpuPriv,
            gpuWs,
            samples.Sum(s => s.HandleCount),
            samples.Sum(s => s.ThreadCount),
            samples.Sum(s => s.CpuMs),
            liveTabs,
            livePanes,
            samples);

        Console.WriteLine(
            $"{label,-42} | Tabs={snap.OpenTabCount,2} Sleep={snap.SleepingTabCount,2} | Procs={snap.ProcessCount,2} | Priv={snap.TotalPrivateBytes / 1048576.0,7:F1} MB | PrivWS={snap.TotalPrivateWorkingSetBytes / 1048576.0,7:F1} MB | WS={snap.TotalWorkingSetBytes / 1048576.0,7:F1} MB | Managed={snap.HostManagedHeapBytes / 1048576.0,5:F1} MB | Handles={snap.TotalHandles,5} | WeakTabs={snap.LiveWeakTabs} WeakPanes={snap.LiveWeakPanes}");

        return snap;
    }

    private static void WriteOutputs(string outputDir, string prefix, IReadOnlyList<MemorySnapshot> snapshots)
    {
        var jsonPath = Path.Combine(outputDir, $"{prefix}.json");
        File.WriteAllText(jsonPath, JsonSerializer.Serialize(snapshots, new JsonSerializerOptions { WriteIndented = true }));

        var csvPath = Path.Combine(outputDir, $"{prefix}.csv");
        var csv = new StringBuilder();
        csv.AppendLine("Label,TimestampUtc,OpenTabCount,InitializedWebViewCount,SleepingTabCount,ProcessCount,TotalPrivateMB,TotalPrivateWorkingSetMB,TotalWorkingSetMB,HostManagedHeapMB,GpuPrivateMB,GpuWorkingSetMB,TotalHandles,TotalThreads,TotalCpuMs,LiveWeakTabs,LiveWeakPanes");
        foreach (var s in snapshots)
        {
            csv.AppendLine(string.Join(",",
                s.Label,
                s.TimestampUtc.ToString("O"),
                s.OpenTabCount,
                s.InitializedWebViewCount,
                s.SleepingTabCount,
                s.ProcessCount,
                $"{s.TotalPrivateBytes / 1048576.0:0.00}",
                $"{s.TotalPrivateWorkingSetBytes / 1048576.0:0.00}",
                $"{s.TotalWorkingSetBytes / 1048576.0:0.00}",
                $"{s.HostManagedHeapBytes / 1048576.0:0.00}",
                $"{s.GpuPrivateBytes / 1048576.0:0.00}",
                $"{s.GpuWorkingSetBytes / 1048576.0:0.00}",
                s.TotalHandles,
                s.TotalThreads,
                $"{s.TotalCpuMs:0.0}",
                s.LiveWeakTabs,
                s.LiveWeakPanes));
        }
        File.WriteAllText(csvPath, csv.ToString());

        var mdPath = Path.Combine(outputDir, $"{prefix}.md");
        var md = new StringBuilder();
        md.AppendLine($"# Phase 1 â€” Memory Profiling ({prefix})");
        md.AppendLine();
        md.AppendLine($"- Captured UTC: `{DateTimeOffset.UtcNow:O}`");
        md.AppendLine($"- WebView2 Runtime: `{AppUpdateService.GetWebView2RuntimeVersion()}`");
        md.AppendLine($"- OS: `{Environment.OSVersion}` (64-bit: `{Environment.Is64BitOperatingSystem}`)");
        md.AppendLine($"- Forced GC / WorkingSet trimming: `Disabled (no GC.Collect or EmptyWorkingSet)`");
        md.AppendLine();
        md.AppendLine("| Stage | Tabs (Sleep) | Procs | Private Bytes (MB) | Private WS (MB) | Total WS (MB) | Managed Heap (MB) | GPU Priv (MB) | Handles | Threads | Weak Tabs / Panes |");
        md.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|");
        foreach (var s in snapshots)
        {
            md.AppendLine($"| `{s.Label}` | {s.OpenTabCount} ({s.SleepingTabCount}) | {s.ProcessCount} | {s.TotalPrivateBytes / 1048576.0:F1} | {s.TotalPrivateWorkingSetBytes / 1048576.0:F1} | {s.TotalWorkingSetBytes / 1048576.0:F1} | {s.HostManagedHeapBytes / 1048576.0:F1} | {s.GpuPrivateBytes / 1048576.0:F1} | {s.TotalHandles} | {s.TotalThreads} | {s.LiveWeakTabs} / {s.LiveWeakPanes} |");
        }
        File.WriteAllText(mdPath, md.ToString());
    }

    internal static void SetAppPropertyPublic(App app, string propertyName, object value) =>
        SetAppProperty(app, propertyName, value);

    private static void SetAppProperty(App app, string propertyName, object value)
    {
        typeof(App).GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .SetValue(app, value);
    }
}
