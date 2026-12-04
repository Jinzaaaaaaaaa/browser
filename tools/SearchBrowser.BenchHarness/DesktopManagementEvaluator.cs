using System.Diagnostics;
using System.IO;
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
        string fixture = Path.Combine(root, "TEST fixture Unicode \u6e2c\u8a66 document.txt");
        await File.WriteAllTextAsync(fixture, "Xer desktop drag TEST fixture. Non-sensitive local bytes.\n");
        long size = new FileInfo(fixture).Length;
        app.Downloads.Add(new DownloadItem { Id = "test-completed", FileName = Path.GetFileName(fixture), FullPath = fixture, Url = "https://example.test/fixture", State = DownloadState.Completed, BytesReceived = size, TotalBytes = size });
        app.Downloads.Add(new DownloadItem { Id = "test-interrupted", FileName = "TEST interrupted.zip", State = DownloadState.Interrupted, FailureReason = "Test fixture: interrupted transfer" });
        app.Downloads.Add(new DownloadItem { Id = "test-missing", FileName = "TEST missing.txt", FullPath = Path.Combine(root, "missing.txt"), State = DownloadState.Completed });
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
            Capture((FrameworkElement)popup.Child, Path.Combine(outputDir, "desktop-downloads-popup-test-fixtures.png"));
            popup.IsOpen = false;
            results.Add(new { Check = "WPF management surfaces rendered", Passed = true, ElapsedMilliseconds = watch.ElapsedMilliseconds });
            if (hold)
            {
                string png = Path.Combine(root, "TEST image.png");
                await File.WriteAllBytesAsync(png, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aX1sAAAAASUVORK5CYII="));
                string large = Path.Combine(root, "TEST large 1MiB.bin");
                await File.WriteAllBytesAsync(large, Enumerable.Range(0, 1024 * 1024).Select(i => (byte)(i % 251)).ToArray());
                foreach (string path in new[] { png, large })
                {
                    long length = new FileInfo(path).Length;
                    app.Downloads.Add(new DownloadItem { FileName = Path.GetFileName(path), FullPath = path, Url = "https://example.test/fixture", State = DownloadState.Completed, BytesReceived = length, TotalBytes = length });
                }
                var expected = new Dictionary<string, (long Size, string Hash)>(StringComparer.Ordinal);
                foreach (string path in new[] { fixture, png, large })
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
                            drops.Add(new { Name = name, Size = length, Sha256 = hash, Passed = passed });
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
        <section id="dropzone" tabindex="0" aria-label="Test file drop target">Drop text, PNG, or 1 MiB TEST file here.<pre id="result" aria-live="polite"></pre></section>
        <script>
        const zone=document.getElementById('dropzone');
        const output=document.getElementById('result');
        zone.addEventListener('dragover',event=>{event.preventDefault();event.dataTransfer.dropEffect='copy';});
        zone.addEventListener('drop',async event=>{
          event.preventDefault();
          const files=Array.from(event.dataTransfer.files);
          try {
            const values=[];
            for(const file of files){
              const bytes=await file.arrayBuffer();
              const digest=new Uint8Array(await crypto.subtle.digest('SHA-256',bytes));
              const sha256=Array.from(digest,value=>value.toString(16).padStart(2,'0')).join('');
              values.push({name:file.name,size:file.size,sha256});
            }
            output.replaceChildren(JSON.stringify(values,null,2));
            window.chrome.webview.postMessage({type:'xer-test-drop',files:values});
          } catch(error) { output.replaceChildren('TEST drop failed: '+error.name); }
        });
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
