using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Wpf;
using SearchBrowser;
using SearchBrowser.Controls;
using SearchBrowser.Models;
using SearchBrowser.Services;

namespace SearchBrowser.BenchHarness;

internal sealed record StressCheckpoint(
    int Index,
    string Phase,
    int TotalOperations,
    DateTimeOffset TimestampUtc,
    long HostManagedHeapBytes,
    int ProcessCount,
    long TotalPrivateBytes,
    long TotalPrivateWorkingSetBytes,
    long TotalWorkingSetBytes,
    int TotalHandles,
    int TotalThreads,
    double TotalCpuMs);

internal sealed record StressFaultResult(
    string Name,
    bool Passed,
    string Detail);

internal sealed record Phase4StressReport(
    DateTimeOffset StartedUtc,
    DateTimeOffset CompletedUtc,
    double ElapsedSeconds,
    int TargetOperations,
    int TotalOperationsExecuted,
    int TabCreates,
    int Navigations,
    int TabSwitches,
    int ShieldModeChanges,
    int Suspends,
    int Discards,
    int Restores,
    int TabCloses,
    int UnhandledExceptions,
    IReadOnlyList<StressFaultResult> FaultRecoveryChecks,
    IReadOnlyList<StressCheckpoint> Checkpoints);

internal static class StressRunner
{
    public static async Task RunAsync(
        App app,
        string repoRoot,
        string outputDir,
        int targetOps = 520,
        double durationMinutes = 0)
    {
        var startedUtc = DateTimeOffset.UtcNow;
        var tempRoot = Path.Combine(Path.GetTempPath(), $"SearchBrowserStress_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        int unhandledCount = 0;
        var faultErrors = new List<string>();
        void OnDispatcherException(object? sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
        {
            Interlocked.Increment(ref unhandledCount);
            faultErrors.Add($"Dispatcher: {e.Exception.GetType().Name}: {e.Exception.Message}");
            e.Handled = true;
        }
        app.DispatcherUnhandledException += OnDispatcherException;

        try
        {
            var storage = new StorageService(Path.Combine(tempRoot, "data"));
            Directory.CreateDirectory(storage.FilterListsDirectory);
            var dataFilterDir = Path.Combine(repoRoot, "Data", "FilterLists");
            if (Directory.Exists(dataFilterDir))
            {
                foreach (var file in Directory.GetFiles(dataFilterDir))
                    File.Copy(file, Path.Combine(storage.FilterListsDirectory, Path.GetFileName(file)), overwrite: true);
            }

            var settings = StorageService.NormalizeSettings(new AppSettings
            {
                AdBlockEnabled = true,
                TrackerBlockEnabled = true,
                AutoUpdateFilterLists = false,
                DefaultShieldMode = SiteShieldMode.Standard
            });

            var filters = new FilterListService(storage);
            await filters.LoadCachedListsAsync(settings);
            var adblock = new AdBlockService(filters);

            Program.SetAppPropertyPublic(app, nameof(App.Storage), storage);
            Program.SetAppPropertyPublic(app, nameof(App.Settings), settings);
            Program.SetAppPropertyPublic(app, nameof(App.Session), new SessionState());
            Program.SetAppPropertyPublic(app, nameof(App.FilterLists), filters);
            Program.SetAppPropertyPublic(app, nameof(App.AdBlock), adblock);
            Program.SetAppPropertyPublic(app, nameof(App.EnvironmentManager), new WebViewEnvironmentManager(storage, () => settings));
            Program.SetAppPropertyPublic(app, nameof(App.Favicons), new FaviconService(storage));
            Program.SetAppPropertyPublic(app, nameof(App.Vault), new PasswordVaultService(storage));
            Program.SetAppPropertyPublic(app, nameof(App.SiteDiagnostics), new SiteDiagnosticsService(storage.SiteDiagnosticsPath, () => false));

            int simulateOutage = 0;
            using var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            var baseUrl = $"http://localhost:{port}/";

            using var listener = new HttpListener();
            listener.Prefixes.Add(baseUrl);
            listener.Start();

            var cts = new CancellationTokenSource();
            var serverTask = Task.Run(async () =>
            {
                while (!cts.IsCancellationRequested && listener.IsListening)
                {
                    HttpListenerContext ctx;
                    try { ctx = await listener.GetContextAsync(); }
                    catch { break; }

                    if (Volatile.Read(ref simulateOutage) != 0)
                    {
                        try { ctx.Response.Abort(); } catch { }
                        continue;
                    }

                    string p = ctx.Request.Url?.AbsolutePath ?? "/";
                    string html = $"<!doctype html><html><head><title>Stress {p}</title></head><body><h1 id='h'>{p}</h1><div id='items'></div><script>for(let i=0;i<30;i++){{const d=document.createElement('div');d.textContent='row-'+i;document.getElementById('items').appendChild(d);}}</script></body></html>";
                    byte[] bytes = Encoding.UTF8.GetBytes(html);
                    ctx.Response.StatusCode = 200;
                    ctx.Response.ContentType = "text/html; charset=utf-8";
                    ctx.Response.ContentLength64 = bytes.Length;
                    await ctx.Response.OutputStream.WriteAsync(bytes);
                    ctx.Response.Close();
                }
            });

            var checkpoints = new List<StressCheckpoint>();
            var weakTabs = new List<WeakReference<BrowserTab>>();
            var weakPanes = new List<WeakReference<BrowserPaneHost>>();
            var faultChecks = new List<StressFaultResult>();

            int creates = 0, navs = 0, switches = 0, shieldChanges = 0, suspends = 0, discards = 0, restores = 0, closes = 0;
            int TotalOps() => creates + navs + switches + shieldChanges + suspends + discards + restores + closes;

            var space = new Space { Id = "stress-space", ProfileFolderName = "stress_space" };
            var stage = new Grid();
            var win = new Window
            {
                Content = stage,
                Width = 900,
                Height = 640,
                Left = -10000,
                Top = -10000,
                ShowActivated = false,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.ToolWindow
            };
            var panes = new List<BrowserPaneHost>();

            async Task<BrowserPaneHost> OpenAndNavigateAsync(string url, bool show = true)
            {
                var tab = new BrowserTab { SpaceId = space.Id, Url = url, IsActive = show };
                var pane = new BrowserPaneHost(app, space, tab)
                {
                    Visibility = show ? Visibility.Visible : Visibility.Collapsed
                };
                weakTabs.Add(new WeakReference<BrowserTab>(tab));
                weakPanes.Add(new WeakReference<BrowserPaneHost>(pane));
                panes.Add(pane);
                stage.Children.Add(pane);
                creates++;

                var navDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnSuccess(object? s, EventArgs e) => navDone.TrySetResult(true);
                pane.NavigationSucceeded += OnSuccess;
                try
                {
                    await pane.NavigateAsync(url);
                    await Task.WhenAny(navDone.Task, Task.Delay(5000));
                    navs++;
                }
                finally
                {
                    pane.NavigationSucceeded -= OnSuccess;
                }
                return pane;
            }

            void ClosePane(BrowserPaneHost pane)
            {
                panes.Remove(pane);
                stage.Children.Remove(pane);
                pane.Dispose();
                closes++;
            }

            async Task RecordCheckpointAsync(string phase)
            {
                var snap = await Program.CaptureSnapshotAsync(phase, app, panes, weakTabs, weakPanes);
                checkpoints.Add(new StressCheckpoint(
                    checkpoints.Count,
                    phase,
                    TotalOps(),
                    snap.TimestampUtc,
                    snap.HostManagedHeapBytes,
                    snap.ProcessCount,
                    snap.TotalPrivateBytes,
                    snap.TotalPrivateWorkingSetBytes,
                    snap.TotalWorkingSetBytes,
                    snap.TotalHandles,
                    snap.TotalThreads,
                    snap.TotalCpuMs));
            }

            try
            {
                win.Show();
                await RecordCheckpointAsync("00_initial_clean");

                // Warm pool of 10 active tabs
                for (int i = 0; i < 10; i++)
                {
                    foreach (var p in panes)
                    {
                        p.Visibility = Visibility.Collapsed;
                        p.Tab.IsActive = false;
                    }
                    await OpenAndNavigateAsync($"{baseUrl}seed/{i}", show: true);
                    switches++;
                }
                await RecordCheckpointAsync("01_seed_10_tabs");

                var deadline = durationMinutes > 0
                    ? DateTimeOffset.UtcNow.AddMinutes(durationMinutes)
                    : DateTimeOffset.MinValue;
                SiteShieldMode[] shieldRotation = [SiteShieldMode.Standard, SiteShieldMode.Aggressive, SiteShieldMode.Compatible, SiteShieldMode.Off];

                int iter = 0;
                while (TotalOps() < targetOps || (durationMinutes > 0 && DateTimeOffset.UtcNow < deadline))
                {
                    iter++;
                    // Switch focus across existing tabs
                    if (panes.Count > 1)
                    {
                        var current = panes[0];
                        var next = panes[iter % panes.Count];
                        current.Visibility = Visibility.Collapsed;
                        current.Tab.IsActive = false;
                        next.WakeIfSleeping();
                        next.Visibility = Visibility.Visible;
                        next.Tab.IsActive = true;
                        if (next.Tab.IsSleeping)
                            restores++;
                        switches++;
                    }

                    // Navigate existing visible tab rapidly
                    var visiblePane = panes.FirstOrDefault(p => p.Visibility == Visibility.Visible) ?? panes[0];
                    await visiblePane.NavigateAsync($"{baseUrl}nav/{iter}");
                    navs++;

                    // Rotate Shield mode for host
                    var nextMode = shieldRotation[iter % shieldRotation.Length];
                    SiteShieldModeStore.SetMode(settings, "localhost", nextMode);
                    visiblePane.RefreshCosmeticAdBlock();
                    shieldChanges++;

                    // Background suspend + discard on non-visible tab
                    var bgPane = panes.FirstOrDefault(p => p.Visibility != Visibility.Visible);
                    if (bgPane != null)
                    {
                        if (!bgPane.IsSuspended && await bgPane.TrySleepAsync())
                            suspends++;
                        if (iter % 3 == 0 && await bgPane.TryDiscardAsync())
                            discards++;
                        if (iter % 4 == 0)
                        {
                            bgPane.WakeIfSleeping();
                            restores++;
                            await bgPane.NavigateAsync($"{baseUrl}restored/{iter}");
                            navs++;
                        }
                    }

                    // Churn create + close keeping active pool bounded around 8-12 tabs
                    if (panes.Count < 12)
                    {
                        await OpenAndNavigateAsync($"{baseUrl}pool/{iter}", show: false);
                    }
                    else
                    {
                        var victim = panes.LastOrDefault(p => p.Visibility != Visibility.Visible) ?? panes[^1];
                        ClosePane(victim);
                        await OpenAndNavigateAsync($"{baseUrl}churn/{iter}", show: false);
                    }

                    if (iter % 25 == 0 || (durationMinutes > 0 && iter % 50 == 0))
                        await RecordCheckpointAsync($"02_stress_op_{TotalOps()}");
                }

                await RecordCheckpointAsync("03_after_lifecycle_churn");

                // Fault check 1: Network outage and recovery
                bool netFaultPassed = false;
                try
                {
                    var probePane = panes[0];
                    probePane.Visibility = Visibility.Visible;
                    probePane.WakeIfSleeping();
                    Volatile.Write(ref simulateOutage, 1);
                    var wvNetField = typeof(BrowserPaneHost).GetField("_webView", BindingFlags.Instance | BindingFlags.NonPublic);
                    var wvNet = wvNetField?.GetValue(probePane) as WebView2;
                    var failTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    void OnNetComp(object? s, Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs e)
                    {
                        if (!e.IsSuccess) failTcs.TrySetResult(true);
                    }
                    if (wvNet?.CoreWebView2 != null)
                        wvNet.CoreWebView2.NavigationCompleted += OnNetComp;
                    await probePane.NavigateAsync($"{baseUrl}outage-test");
                    bool sawFailure = await Task.WhenAny(failTcs.Task, Task.Delay(5000)) == failTcs.Task;
                    if (wvNet?.CoreWebView2 != null)
                        wvNet.CoreWebView2.NavigationCompleted -= OnNetComp;

                    Volatile.Write(ref simulateOutage, 0);
                    var recTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    void OnNetRec(object? s, EventArgs e) => recTcs.TrySetResult(true);
                    probePane.NavigationSucceeded += OnNetRec;
                    await probePane.NavigateAsync($"{baseUrl}recovered-test");
                    bool sawRecovery = await Task.WhenAny(recTcs.Task, Task.Delay(6000)) == recTcs.Task;
                    probePane.NavigationSucceeded -= OnNetRec;
                    navs += 2;
                    netFaultPassed = sawFailure && sawRecovery;
                    faultChecks.Add(new("Network Interruption & Recovery", netFaultPassed, $"sawFailure={sawFailure}, sawRecovery={sawRecovery}"));
                }
                catch (Exception ex)
                {
                    faultChecks.Add(new("Network Interruption & Recovery", false, ex.Message));
                }

                // Fault check 2: Renderer crash (edge://crash) & recovery
                bool crashRecovered = false;
                try
                {
                    var crashPane = await OpenAndNavigateAsync($"{baseUrl}pre-crash", show: true);
                    var wvField = typeof(BrowserPaneHost).GetField("_webView", BindingFlags.Instance | BindingFlags.NonPublic);
                    var wv = wvField?.GetValue(crashPane) as WebView2;
                    bool sawCrash = false;
                    if (wv?.CoreWebView2 != null)
                    {
                        var crashTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        wv.CoreWebView2.ProcessFailed += (_, _) => crashTcs.TrySetResult(true);
                        wv.CoreWebView2.Navigate("edge://crash");
                        sawCrash = await Task.WhenAny(crashTcs.Task, Task.Delay(6000)) == crashTcs.Task;
                    }
                    await Task.Delay(400);
                    var recDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    crashPane.NavigationSucceeded += (_, _) => recDone.TrySetResult(true);
                    await crashPane.NavigateAsync($"{baseUrl}post-crash");
                    bool navOk = await Task.WhenAny(recDone.Task, Task.Delay(8000)) == recDone.Task;
                    crashRecovered = sawCrash && navOk;
                    faultChecks.Add(new("Renderer Crash Recovery (edge://crash)", crashRecovered, $"sawProcessFailed={sawCrash}, recoveredNavigation={navOk}"));
                    ClosePane(crashPane);
                }
                catch (Exception ex)
                {
                    faultChecks.Add(new("Renderer Crash Recovery (edge://crash)", false, ex.Message));
                }

                // Fault check 3: Session persistence + Restart simulation
                bool restartOk = false;
                try
                {
                    var savedTabs = panes.Take(4).Select(p => new BrowserTab
                    {
                        SpaceId = space.Id,
                        Url = p.Tab.Url,
                        Title = p.Tab.Title
                    }).ToList();
                    var persistedSpace = new Space { Id = space.Id, ProfileFolderName = space.ProfileFolderName };
                    foreach (var t in savedTabs)
                        persistedSpace.Tabs.Add(t);
                    storage.SaveSession(new SessionState { ActiveSpaceId = space.Id, Spaces = [persistedSpace] });

                    while (panes.Count > 0)
                        ClosePane(panes[0]);
                    app.EnvironmentManager.InvalidateSpaceEnvironment(space);
                    await Task.Delay(500);
                    await RecordCheckpointAsync("04_restart_shutdown_cleanup");

                    var restored = storage.LoadSession();
                    var restoredSpace = restored.Spaces.FirstOrDefault();
                    if (restoredSpace != null)
                    {
                        foreach (var t in restoredSpace.Tabs)
                            await OpenAndNavigateAsync(t.Url, show: panes.Count == 0);
                    }
                    restartOk = panes.Count == savedTabs.Count && panes.Count > 0;
                    faultChecks.Add(new("Session Save/Restore & Clean Restart", restartOk, $"savedTabs={savedTabs.Count}, restoredActivePanes={panes.Count}"));
                }
                catch (Exception ex)
                {
                    faultChecks.Add(new("Session Save/Restore & Clean Restart", false, ex.Message));
                }

                await RecordCheckpointAsync("05_post_restart_restored");

                // Final full teardown & settle check
                while (panes.Count > 0)
                    ClosePane(panes[0]);
                app.EnvironmentManager.InvalidateSpaceEnvironment(space);
                await Task.Delay(3000);
                await RecordCheckpointAsync("06_final_shutdown_settled");
            }
            finally
            {
                while (panes.Count > 0)
                    ClosePane(panes[0]);
                win.Content = null;
                win.Close();
                cts.Cancel();
                try { listener.Stop(); } catch { }
                try { listener.Close(); } catch { }
                try { await Task.WhenAny(serverTask, Task.Delay(500)); } catch { }
            }

            if (faultErrors.Count > 0)
                faultChecks.Add(new("Unhandled Dispatcher Exceptions", false, string.Join(" | ", faultErrors)));
            else
                faultChecks.Add(new("Zero Unhandled Dispatcher Exceptions", unhandledCount == 0, $"unhandledCount={unhandledCount}"));

            var completedUtc = DateTimeOffset.UtcNow;
            var report = new Phase4StressReport(
                startedUtc,
                completedUtc,
                Math.Round((completedUtc - startedUtc).TotalSeconds, 2),
                targetOps,
                TotalOps(),
                creates,
                navs,
                switches,
                shieldChanges,
                suspends,
                discards,
                restores,
                closes,
                unhandledCount,
                faultChecks,
                checkpoints);

            WriteReport(outputDir, report);
        }
        finally
        {
            app.DispatcherUnhandledException -= OnDispatcherException;
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static void WriteReport(string outputDir, Phase4StressReport report)
    {
        File.WriteAllText(
            Path.Combine(outputDir, "phase4-stress.json"),
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));

        var csv = new StringBuilder();
        csv.AppendLine("Index,Phase,TotalOperations,TimestampUtc,ManagedHeapMB,ProcessCount,PrivateMB,PrivateWorkingSetMB,WorkingSetMB,Handles,Threads,CpuMs");
        foreach (var c in report.Checkpoints)
        {
            csv.AppendLine($"{c.Index},{c.Phase},{c.TotalOperations},{c.TimestampUtc:O},{c.HostManagedHeapBytes / 1048576.0:F2},{c.ProcessCount},{c.TotalPrivateBytes / 1048576.0:F2},{c.TotalPrivateWorkingSetBytes / 1048576.0:F2},{c.TotalWorkingSetBytes / 1048576.0:F2},{c.TotalHandles},{c.TotalThreads},{c.TotalCpuMs:F0}");
        }
        File.WriteAllText(Path.Combine(outputDir, "phase4-stress.csv"), csv.ToString());

        var md = new StringBuilder();
        md.AppendLine("# Phase 4 — Long-Term Stability & Stress Harness Report");
        md.AppendLine();
        md.AppendLine($"- Started UTC: `{report.StartedUtc:O}`");
        md.AppendLine($"- Completed UTC: `{report.CompletedUtc:O}` (Elapsed: `{report.ElapsedSeconds:F1}s`)");
        md.AppendLine($"- Total Operations Executed: `{report.TotalOperationsExecuted}` (Target >= `{report.TargetOperations}`)");
        md.AppendLine($"- Breakdown: Creates=`{report.TabCreates}`, Navigations=`{report.Navigations}`, Switches=`{report.TabSwitches}`, ShieldChanges=`{report.ShieldModeChanges}`, Suspends=`{report.Suspends}`, Discards=`{report.Discards}`, Restores=`{report.Restores}`, Closes=`{report.TabCloses}`");
        md.AppendLine($"- Unhandled Dispatcher Exceptions: `{report.UnhandledExceptions}`");
        md.AppendLine();
        md.AppendLine("## Fault & Recovery Verification");
        md.AppendLine("| Check | Passed | Detail |");
        md.AppendLine("|---|---:|---|");
        foreach (var f in report.FaultRecoveryChecks)
            md.AppendLine($"| {f.Name} | {f.Passed} | {f.Detail} |");

        md.AppendLine();
        md.AppendLine("## Resource Trend Across Checkpoints");
        md.AppendLine("| Checkpoint | Ops | Procs | Private MB | Private WS MB | Managed MB | Handles | Threads | CPU (ms) |");
        md.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|");
        foreach (var c in report.Checkpoints)
        {
            md.AppendLine($"| `{c.Phase}` | {c.TotalOperations} | {c.ProcessCount} | {c.TotalPrivateBytes / 1048576.0:F1} | {c.TotalPrivateWorkingSetBytes / 1048576.0:F1} | {c.HostManagedHeapBytes / 1048576.0:F1} | {c.TotalHandles:N0} | {c.TotalThreads} | {c.TotalCpuMs:N0} |");
        }

        md.AppendLine();
        md.AppendLine("> Extended 2-hour and 8-hour unattended soak runs are supported cleanly via `dotnet run --project tools/SearchBrowser.BenchHarness -c Release -- --mode=stress --duration-hours=2` or `--duration-hours=8`.");

        File.WriteAllText(Path.Combine(outputDir, "phase4-stress.md"), md.ToString());
    }
}
