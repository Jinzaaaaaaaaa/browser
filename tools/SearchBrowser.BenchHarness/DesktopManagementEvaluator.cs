using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Web.WebView2.Wpf;
using SearchBrowser.Controls;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SearchBrowser.Models;
using SearchBrowser.Services;
using SearchBrowser.Views;

namespace SearchBrowser.BenchHarness;

internal static class DesktopManagementEvaluator
{
    public static async Task RunAsync(App app, string outputDir, bool hold)
    {
        // All state and files belong to this harness, never the installed browser profile.
        string root = Path.Combine(Path.GetTempPath(), "XerDesktopManagement_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var results = new List<object>();
        var watch = Stopwatch.StartNew();
        var storage = new StorageService(Path.Combine(root, "Data"));
        var settings = new AppSettings { EnableAnimations = false, AutoUpdateFilterLists = false, EnableRemoteFavicons = false, HttpsOnlyMode = false };
        SearchBrowser.Helpers.MotionSettings.Sync(false);
        var filters = new FilterListService(storage);
        var session = StorageService.CreateDefaultSession();
        Program.SetAppPropertyPublic(app, nameof(App.Storage), storage);
        Program.SetAppPropertyPublic(app, nameof(App.Settings), settings);
        Program.SetAppPropertyPublic(app, nameof(App.Session), session);
        Program.SetAppPropertyPublic(app, nameof(App.FilterLists), filters);
        Program.SetAppPropertyPublic(app, nameof(App.AdBlock), new AdBlockService(filters));
        Program.SetAppPropertyPublic(app, nameof(App.EnvironmentManager), new WebViewEnvironmentManager(storage, () => settings));
        Program.SetAppPropertyPublic(app, nameof(App.Favicons), new FaviconService(storage));
        Program.SetAppPropertyPublic(app, nameof(App.Vault), new PasswordVaultService(storage));
        Program.SetAppPropertyPublic(app, nameof(App.SiteDiagnostics), new SiteDiagnosticsService(storage.SiteDiagnosticsPath, () => false));
        app.History.AddRange(new[]
        {
            new HistoryEntry { Id = "test-visit-a", Title = "TEST fixture: repeated visit one", Url = "https://example.test/repeated", VisitedUtc = DateTime.UtcNow.AddMinutes(-5) },
            new HistoryEntry { Id = "test-visit-b", Title = "TEST fixture: repeated visit two", Url = "https://example.test/repeated", VisitedUtc = DateTime.UtcNow.AddMinutes(-10) },
            new HistoryEntry { Id = "test-visit-old", Title = "TEST fixture: previous day", Url = "https://example.test/old", VisitedUtc = DateTime.UtcNow.AddDays(-2) }
        });
        storage.TrySaveHistory(app.History);
        string fixture = Path.Combine(root, "TEST fixture Unicode \u6e2c\u8a66 document.md");
        await File.WriteAllTextAsync(fixture, "Xer desktop drag TEST fixture. Non-sensitive local bytes.\n");
        long size = new FileInfo(fixture).Length;
        app.Downloads.Add(new DownloadItem { Id = "test-completed", FileName = Path.GetFileName(fixture), FullPath = fixture, Url = "https://example.test/fixture", State = DownloadState.Completed, BytesReceived = size, TotalBytes = size });
        app.Downloads.Add(new DownloadItem { Id = "test-interrupted", FileName = "TEST interrupted.zip", State = DownloadState.Interrupted, FailureReason = "Test fixture: interrupted transfer" });
        app.Downloads.Add(new DownloadItem { Id = "test-missing", FileName = "TEST missing.txt", FullPath = Path.Combine(root, "missing.txt"), State = DownloadState.Completed });
        string png = Path.Combine(root, "TEST image.png");
        await File.WriteAllBytesAsync(png, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aX1sAAAAASUVORK5CYII="));
        string archive = Path.Combine(root, "TEST archive.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        { var entry = zip.CreateEntry("TEST document.md"); using var writer = new StreamWriter(entry.Open()); writer.Write("Xer native ZIP drag fixture"); }
        foreach (string path in new[] { png, archive })
        {
            long length = new FileInfo(path).Length;
            app.Downloads.Add(new DownloadItem { FileName = Path.GetFileName(path), FullPath = path, Url = "https://example.test/fixture", State = DownloadState.Completed, BytesReceived = length, TotalBytes = length });
        }
        var dragEvents = new List<object>();
        int dragSession = 0;
        foreach (var dragEvent in new[] { DownloadRow.DragPreparingEvent, DownloadRow.DragStartedEvent, DownloadRow.DragFinishedEvent })
            EventManager.RegisterClassHandler(typeof(DownloadRow), dragEvent, new RoutedEventHandler((_, e) =>
            {
                if (e.RoutedEvent == DownloadRow.DragPreparingEvent) dragSession++;
                dragEvents.Add(new { Session = dragSession, Event = e.RoutedEvent.Name, NativeActive = DesktopDownloadActions.IsFileDragActive });
                Console.WriteLine($"TEST drag {dragSession}: {e.RoutedEvent.Name}, native={DesktopDownloadActions.IsFileDragActive}");
                File.WriteAllText(Path.Combine(outputDir, "desktop-native-drag-events.json"), JsonSerializer.Serialize(dragEvents, new JsonSerializerOptions { WriteIndented = true }));
            }));
        var windows = new List<Window>();
        try
        {
            // Simulate an overtaken task without cancellation: an older generation must not
            // consume the new generation's pending snapshot after its debounce expires.
            app.QueueSaveHistory();
            app.QueueSaveDownloads();
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var historyGeneration = typeof(App).GetField("_historySaveGeneration", flags)!;
            var downloadGeneration = typeof(App).GetField("_downloadsSaveGeneration", flags)!;
            var pendingHistory = typeof(App).GetField("_pendingHistorySnapshot", flags)!;
            var pendingDownloads = typeof(App).GetField("_pendingDownloadsSnapshot", flags)!;
            var sentinelHistory = app.History.ToList();
            var sentinelDownloads = app.Downloads.ToList();
            historyGeneration.SetValue(app, (long)historyGeneration.GetValue(app)! + 1);
            downloadGeneration.SetValue(app, (long)downloadGeneration.GetValue(app)! + 1);
            pendingHistory.SetValue(app, sentinelHistory);
            pendingDownloads.SetValue(app, sentinelDownloads);
            await Task.Delay(2200);
            Check(ReferenceEquals(pendingHistory.GetValue(app), sentinelHistory), "overtaken history task preserves newer pending snapshot");
            Check(ReferenceEquals(pendingDownloads.GetValue(app), sentinelDownloads), "overtaken download task preserves newer pending snapshot");
            app.FlushPendingStorageWrites();
            Check(storage.LoadHistory().Select(h => h.Id).SequenceEqual(app.History.Select(h => h.Id)), "newer history snapshot flushes without visit loss");
            Check(storage.LoadDownloads().Select(d => d.Id).Order().SequenceEqual(app.Downloads.Select(d => d.Id).Order()), "newer download snapshot flushes without record loss");

            var main = new MainWindow(app) { Title = "Xer TEST harness - isolated data", Width = 1100, Height = 760 };
            windows.Add(main); main.Show(); await SettleAsync();
            main.AddHandler(DragDrop.QueryContinueDragEvent, new QueryContinueDragEventHandler((_, e) =>
            {
                if (dragEvents.Count >= 500) return;
                dragEvents.Add(new { Session = dragSession, Event = "QueryContinue", Keys = e.KeyStates.ToString(), Action = e.Action.ToString(), Escape = e.EscapePressed });
                File.WriteAllText(Path.Combine(outputDir, "desktop-native-drag-events.json"), JsonSerializer.Serialize(dragEvents, new JsonSerializerOptions { WriteIndented = true }));
            }), true);
            main.AddHandler(DragDrop.GiveFeedbackEvent, new GiveFeedbackEventHandler((_, e) =>
            {
                if (dragEvents.Count >= 500) return;
                dragEvents.Add(new { Session = dragSession, Event = "GiveFeedback", Effect = e.Effects.ToString() });
                File.WriteAllText(Path.Combine(outputDir, "desktop-native-drag-events.json"), JsonSerializer.Serialize(dragEvents, new JsonSerializerOptions { WriteIndented = true }));
            }), true);
            var second = new MainWindow(app) { Title = "Xer TEST second window", Width = 1000, Height = 700 };
            windows.Add(second); second.Show(); await SettleAsync();
            second.Hide();
            Capture(main, Path.Combine(outputDir, "desktop-toolbar-default.png"));
            var preferences = new DesktopToolbarPreferences { Order = ["downloads", "reader"], Hidden = ["extensions", "downloads"] };
            Check((bool)Invoke(main, "SaveToolbarPreferences", preferences)!, "toolbar preference save");
            foreach (var browser in new[] { main, second })
            {
                Check(((Button)browser.FindName("DownloadsBtn")).Visibility == Visibility.Collapsed, "downloads hidden in both windows");
                Check(((Button)browser.FindName("ShieldBtn")).Visibility == Visibility.Visible, "shield protected in both windows");
                var cluster = (StackPanel)browser.FindName("TopRightCluster");
                Check(ReferenceEquals(cluster.Children[0], browser.FindName("DownloadsBtn")), "saved order in both windows");
            }
            Check(storage.LoadSettings().DesktopToolbar?.Hidden.Contains("downloads") == true, "toolbar persisted to isolated settings");
            Check((bool)Invoke(main, "SaveToolbarPreferences", new DesktopToolbarPreferences())!, "toolbar reset");
            object? activeTab = typeof(MainWindow).GetField("_activeTab", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main);
            int ownerClosing = 0, ownerStateChanges = 0;
            System.ComponentModel.CancelEventHandler onOwnerClosing = (_, _) => ownerClosing++;
            EventHandler onOwnerState = (_, _) => ownerStateChanges++;
            foreach (var state in new[] { WindowState.Normal, WindowState.Maximized })
            {
                main.WindowState = state; await SettleAsync();
                ownerClosing = 0; ownerStateChanges = 0;
                main.Closing += onOwnerClosing; main.StateChanged += onOwnerState;
                try
                {
                    foreach (string kind in new[] { "History", "Downloads", "Customize toolbar" })
                    {
                        for (int cycle = 0; cycle < 30; cycle++)
                        {
                            Window surface = kind switch { "History" => new HistoryWindow(app, main), "Downloads" => new DownloadsWindow(app) { Owner = main }, _ => new ToolbarCustomizationWindow(settings.DesktopToolbar, p => (bool)Invoke(main, "SaveToolbarPreferences", p)!) { Owner = main } };
                            surface.Show();
                            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                            if (cycle % 2 == 0) ((Button)surface.FindName("SurfaceCloseButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            else surface.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(surface), Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                            bool dismissed = !surface.IsVisible;
                            if (!dismissed) { surface.Close(); throw new InvalidOperationException($"{kind} {(cycle % 2 == 0 ? "X" : "Escape")} did not dismiss its surface"); }
                            if (main.WindowState != state || !ReferenceEquals(activeTab, typeof(MainWindow).GetField("_activeTab", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main))) throw new InvalidOperationException("Child close altered owner state or active tab");
                        }
                        Check(ownerClosing == 0 && ownerStateChanges == 0, $"{kind}: 30 X/Escape cycles preserve {state} owner/tab (no Closing/StateChanged)");
                    }
                }
                finally { main.Closing -= onOwnerClosing; main.StateChanged -= onOwnerState; }
            }
            main.WindowState = WindowState.Normal; await SettleAsync();
            var history = new HistoryWindow(app, main); windows.Add(history); history.Show(); await SettleAsync();
            Capture(history, Path.Combine(outputDir, "desktop-history-test-fixtures.png")); history.Close();
            Check(app.RemoveHistoryVisit("test-visit-a"), "remove stable history ID");
            Check(app.History.Any(h => h.Id == "test-visit-b"), "same URL other visit retained");
            app.ClearHistoryRange(TimeSpan.FromHours(1));
            Check(app.History.Count == 1 && app.History[0].Id == "test-visit-old", "range clearing retains older visit");
            Check(storage.LoadHistory().Count == 1, "history deletion persisted");
            var downloads = new DownloadsWindow(app) { Owner = main }; windows.Add(downloads); downloads.Show(); await SettleAsync();
            Capture(downloads, Path.Combine(outputDir, "desktop-downloads-test-fixtures.png")); downloads.Close();
            Invoke(main, "OpenToolbarCustomization"); await SettleAsync();
            var customizer = app.Windows.OfType<ToolbarCustomizationWindow>().Single();
            Capture(customizer, Path.Combine(outputDir, "desktop-customize-toolbar.png")); customizer.Close();
            main.Activate(); Invoke(main, "OpenDownloadsPopup"); await SettleAsync();
            var popup = (Popup)main.FindName("DownloadsPopup");
            Check(popup.IsOpen, "actual downloads popup opened");
            void CheckPopupAnchor(string scenario)
            {
                var anchor = (FrameworkElement)popup.PlacementTarget;
                var child = (FrameworkElement)popup.Child;
                var right = anchor.PointToScreen(new Point(anchor.ActualWidth, anchor.ActualHeight));
                var panelRight = child.PointToScreen(new Point(child.ActualWidth, 0));
                double scale = PresentationSource.FromVisual(anchor)?.CompositionTarget?.TransformToDevice.M22 ?? 1;
                Check(Math.Abs(right.X - panelRight.X) <= 8 * scale, $"popup right edge follows rendered anchor: {scenario}");
                Check(Math.Abs(panelRight.Y - right.Y - 6 * scale) <= 1.5, $"popup uses one six-DIP gap: {scenario}");
                var panelBounds = new Rect(child.PointToScreen(new Point()), child.PointToScreen(new Point(child.ActualWidth, child.ActualHeight)));
                Check(Win32WindowHelper.GetMonitorWorkAreaPixels(main).Contains(panelBounds), $"popup remains inside monitor work area: {scenario}");
                results.Add(new { Check = "popup screen coordinates", Scenario = scenario, AnchorRight = right.X, PanelRight = panelRight.X, GapPixels = panelRight.Y - right.Y, Scale = scale });
            }
            CheckPopupAnchor("initial");
            main.Left += 20; await SettleAsync(); Check(popup.IsOpen, "popup remains open after owner movement"); CheckPopupAnchor("move");
            main.Width -= 40; await SettleAsync(); CheckPopupAnchor("resize");
            Check((bool)Invoke(main, "SaveToolbarPreferences", new DesktopToolbarPreferences { Order = ["downloads"] })!, "toolbar reordered while popup open");
            await SettleAsync(); CheckPopupAnchor("reorder");
            Check((bool)Invoke(main, "SaveToolbarPreferences", new DesktopToolbarPreferences { Hidden = ["downloads"] })!, "downloads hidden while popup open");
            await SettleAsync(); Check(ReferenceEquals(popup.PlacementTarget, main.FindName("MoreMenuBtn")), "hidden downloads anchors to visible main menu"); CheckPopupAnchor("hidden");
            Check((bool)Invoke(main, "SaveToolbarPreferences", new DesktopToolbarPreferences())!, "restore toolbar defaults after anchoring checks");
            await SettleAsync();
            Capture((FrameworkElement)popup.Child, Path.Combine(outputDir, "desktop-downloads-popup-test-fixtures.png"));
            popup.IsOpen = false;
            results.Add(new { Check = "WPF management surfaces rendered", Passed = true, ElapsedMilliseconds = watch.ElapsedMilliseconds });
            if (hold)
            {
                main.Topmost = true; // Test-only: lets Explorer stay behind this target during cross-window input automation.
                string large = Path.Combine(root, "TEST large 1MiB.bin");
                await File.WriteAllBytesAsync(large, Enumerable.Range(0, 1024 * 1024).Select(i => (byte)(i % 251)).ToArray());
                foreach (string path in new[] { large })
                {
                    long length = new FileInfo(path).Length;
                    app.Downloads.Add(new DownloadItem { FileName = Path.GetFileName(path), FullPath = path, Url = "https://example.test/fixture", State = DownloadState.Completed, BytesReceived = length, TotalBytes = length });
                }
                var expected = new Dictionary<string, (long Size, string Hash)>(StringComparer.Ordinal);
                foreach (string path in new[] { fixture, png, archive, large })
                    expected.Add(Path.GetFileName(path), (new FileInfo(path).Length, Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(path))).ToLowerInvariant()));
                using var server = new DropFixtureServer();
                main.OpenExternalUrl(server.Url);
                WebView2? web = null;
                var deadline = DateTime.UtcNow.AddSeconds(30);
                while (DateTime.UtcNow < deadline)
                {
                    var pane = Invoke(main, "ActivePane") as BrowserPaneHost;
                    web = pane == null ? null : typeof(BrowserPaneHost).GetField("_webView", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(pane) as WebView2;
                    if (web?.CoreWebView2 != null && web.CoreWebView2.Source == server.Url &&
                        await web.CoreWebView2.ExecuteScriptAsync("Boolean(document.getElementById('dropzone'))") == "true") break;
                    await Task.Delay(100);
                }
                if (web?.CoreWebView2 == null || await web.CoreWebView2.ExecuteScriptAsync("Boolean(document.getElementById('dropzone'))") != "true")
                    throw new InvalidOperationException("Controlled drop target did not load.");
                var drops = new List<object>();
                web.CoreWebView2.WebMessageReceived += (_, e) =>
                {
                    if (e.Source != server.Url || e.WebMessageAsJson.Length > 32768) return;
                    try
                    {
                        using var message = JsonDocument.Parse(e.WebMessageAsJson);
                        if (message.RootElement.GetProperty("type").GetString() != "xer-test-drop") return;
                        foreach (var file in message.RootElement.GetProperty("files").EnumerateArray())
                        {
                            string name = file.GetProperty("name").GetString() ?? "";
                            long length = file.GetProperty("size").GetInt64();
                            string hash = file.GetProperty("sha256").GetString() ?? "";
                            bool passed = expected.TryGetValue(name, out var value) && value.Size == length && value.Hash == hash;
                            drops.Add(new { Source = message.RootElement.GetProperty("source").GetString(), Name = name, Size = length, Sha256 = hash, Passed = passed });
                            Console.WriteLine($"{(passed ? "PASS" : "FAIL")} native file drop: {name} ({length} bytes)");
                        }
                        File.WriteAllText(Path.Combine(outputDir, "desktop-native-drop-results.json"), JsonSerializer.Serialize(drops, new JsonSerializerOptions { WriteIndented = true }));
                    }
                    catch (JsonException) { }
                };
                Console.WriteLine("TEST target ready in actual MainWindow WebView2. Drag TEST downloads into outlined page area. Close main TEST window to finish.");
                Console.WriteLine("TEST fixtures: " + root);
                var closed = new TaskCompletionSource(); main.Closed += (_, _) => closed.TrySetResult(); await closed.Task;
            }
        }
        finally
        {
            foreach (var window in windows.AsEnumerable().Reverse().ToArray()) if (window.IsLoaded) window.Close();
            await File.WriteAllTextAsync(Path.Combine(outputDir, "desktop-management-smoke.json"), JsonSerializer.Serialize(new { FixtureDataOnly = true, IsolatedDataDirectory = root, WebView2Runtime = AppUpdateService.GetWebView2RuntimeVersion(), Results = results }, new JsonSerializerOptions { WriteIndented = true }));
            // Retain isolated evidence and local fixture for optional manual drag verification.
        }
        void Check(bool condition, string name)
        {
            results.Add(new { Check = name, Passed = condition }); Console.WriteLine($"{(condition ? "PASS" : "FAIL")} {name}");
            if (!condition) throw new InvalidOperationException(name);
        }
    }
    private sealed class DropFixtureServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        public string Url { get; }
        public DropFixtureServer()
        {
            using var probe = new TcpListener(IPAddress.Loopback, 0); probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
            Url = $"http://127.0.0.1:{port}/"; _listener.Prefixes.Add(Url); _listener.Start();
            _ = ServeAsync();
        }
        private async Task ServeAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext request;
                try { request = await _listener.GetContextAsync(); } catch (HttpListenerException) { break; } catch (ObjectDisposedException) { break; }
                try
                {
                    var bytes = Encoding.UTF8.GetBytes(DropHtml); request.Response.ContentType = "text/html; charset=utf-8";
                    request.Response.ContentLength64 = bytes.Length; await request.Response.OutputStream.WriteAsync(bytes);
                }
                finally { request.Response.Close(); }
            }
        }
        public void Dispose() { _listener.Stop(); _listener.Close(); }
    }
    private const string DropHtml = """
        <!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
        <title>Xer TEST native file drop</title>
        <style>body{background:#101010;color:#eee;font:18px system-ui;margin:24px}#dropzone{min-height:350px;border:3px dashed #aaa;padding:32px;border-radius:12px}pre{white-space:pre-wrap;overflow-wrap:anywhere}</style>
        <h1>TEST native file drop target</h1><p>Drop TEST downloads here. Nothing is uploaded or sent.</p>
        <section id="dropzone" tabindex="0" aria-label="Test file drop target">Drop Markdown, PNG, ZIP, or 1 MiB TEST file here.<pre id="result" aria-live="polite"></pre></section>
        <p><label>Standard file input (drop a TEST file): <input id="fileinput" type="file" multiple></label></p>
        <script>
        const zone=document.getElementById('dropzone');
        const output=document.getElementById('result');
        zone.addEventListener('dragover',event=>{event.preventDefault();event.dataTransfer.dropEffect='copy';});
        async function inspect(files,source){
          try {
            const values=[];
            for(const file of files){
              const bytes=await file.arrayBuffer();
              const digest=new Uint8Array(await crypto.subtle.digest('SHA-256',bytes));
              const sha256=Array.from(digest,value=>value.toString(16).padStart(2,'0')).join('');
              values.push({name:file.name,size:file.size,sha256});
            }
            output.replaceChildren(JSON.stringify(values,null,2));
            window.chrome.webview.postMessage({type:'xer-test-drop',source,files:values});
          } catch(error) { output.replaceChildren('TEST drop failed: '+error.name); }
        }
        zone.addEventListener('drop',event=>{event.preventDefault();inspect(Array.from(event.dataTransfer.files),'dropzone');});
        document.getElementById('fileinput').addEventListener('change',event=>inspect(Array.from(event.target.files),'fileinput'));
        </script></html>
        """;
    private static object? Invoke(object target, string name, params object[] args) => target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, args);
    private static async Task SettleAsync()
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Task.Delay(400);
        await Dispatcher.Yield(DispatcherPriority.Render);
    }
    private static void Capture(FrameworkElement element, string path)
    {
        element.UpdateLayout();
        var bitmap = new RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling(element.ActualWidth)), Math.Max(1, (int)Math.Ceiling(element.ActualHeight)), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path); encoder.Save(stream);
    }
}
