using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Wpf;
using SearchBrowser;
using SearchBrowser.Controls;
using SearchBrowser.Models;
using SearchBrowser.Services;
using Xunit;

namespace SearchBrowser.Tests;

[Collection("WPF tests")]
public sealed class BrowserLifecycleSmokeTests
{
    [Fact]
    public async Task FormPostNavigation_PreservesMethodAndBodyWhenCleaningAndApplyingCosmeticRules()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"SearchBrowserPost_{Guid.NewGuid():N}");
        using var portProbe = new TcpListener(IPAddress.Loopback, 0);
        portProbe.Start();
        var port = ((IPEndPoint)portProbe.LocalEndpoint).Port;
        portProbe.Stop();

        var baseUrl = $"http://localhost:{port}/";
        using var listener = new HttpListener();
        listener.Prefixes.Add(baseUrl);
        listener.Start();
        var logoutRequest = new TaskCompletionSource<(string Method, string Path, string Body)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext context;
                try { context = await listener.GetContextAsync(); }
                catch (HttpListenerException) { return; }
                catch (ObjectDisposedException) { return; }

                var path = context.Request.Url?.AbsolutePath ?? string.Empty;
                if (path == "/start")
                {
                    const string page = "<!doctype html><form method='post' action='/logout?utm_source=facebook'><input name='token' value='session-marker'></form><script>document.forms[0].submit()</script>";
                    await WriteResponseAsync(context, page);
                    continue;
                }

                if (path == "/logout")
                {
                    using var reader = new StreamReader(context.Request.InputStream, context.Request.ContentEncoding);
                    var body = await reader.ReadToEndAsync();
                    logoutRequest.TrySetResult((context.Request.HttpMethod, path, body));
                }

                await WriteResponseAsync(context, "<!doctype html><title>Logout complete</title><div id='target' class='logout-test'>done</div>");
                if (path == "/logout")
                    return;
            }
        });

        try
        {
            Directory.CreateDirectory(directory);
            await WpfTestHost.RunAsync(async app =>
            {
                var storage = new StorageService(Path.Combine(directory, "data"));
                Directory.CreateDirectory(storage.FilterListsDirectory);
                File.WriteAllText(Path.Combine(storage.FilterListsDirectory, "logout-test.txt"), "localhost##.logout-test");
                var settings = new AppSettings
                {
                    AdBlockEnabled = true,
                    AutoUpdateFilterLists = false,
                    StripTrackingParams = true,
                    HttpsOnlyMode = true,
                    FilterListSubscriptions =
                    [
                        new FilterListSubscription
                        {
                            Id = "logout-test",
                            Name = "Logout test",
                            FileName = "logout-test.txt",
                            Enabled = true
                        }
                    ]
                };
                var filters = new FilterListService(storage);
                await filters.LoadCachedListsAsync(settings);
                var pageRules = filters.GetCosmeticResources($"{baseUrl}logout");
                Assert.NotNull(pageRules);
                Assert.Contains(".logout-test", pageRules.HideSelectors);

                SetAppProperty(app, nameof(App.Storage), storage);
                SetAppProperty(app, nameof(App.Settings), settings);
                SetAppProperty(app, nameof(App.Session), new SessionState());
                SetAppProperty(app, nameof(App.FilterLists), filters);
                SetAppProperty(app, nameof(App.AdBlock), new AdBlockService(filters));
                SetAppProperty(app, nameof(App.EnvironmentManager), new WebViewEnvironmentManager(storage, () => settings));
                SetAppProperty(app, nameof(App.Favicons), new FaviconService(storage));
                SetAppProperty(app, nameof(App.SiteDiagnostics), new SiteDiagnosticsService(storage.SiteDiagnosticsPath, () => false));

                var pane = new BrowserPaneHost(app, new Space { Id = "post-test", ProfileFolderName = "post_test" }, new BrowserTab());
                var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                pane.NavigationSucceeded += (_, _) =>
                {
                    if (Uri.TryCreate(pane.Tab.Url, UriKind.Absolute, out var current) && current.AbsolutePath == "/logout")
                        completed.TrySetResult(true);
                };
                var window = new Window
                {
                    Content = pane, Width = 480, Height = 320, Left = -10000, Top = -10000,
                    Opacity = 0.01, ShowInTaskbar = false, WindowStyle = WindowStyle.ToolWindow
                };
                try
                {
                    window.Show();
                    await pane.NavigateAsync($"{baseUrl}start");
                    await logoutRequest.Task.WaitAsync(TimeSpan.FromSeconds(15));
                    await completed.Task.WaitAsync(TimeSpan.FromSeconds(15));

                    var webView = FindWebView(pane) ?? throw new InvalidOperationException("Pane did not create a WebView2 control.");
                    string? display = null;
                    for (var attempt = 0; attempt < 30; attempt++)
                    {
                        var result = await webView.CoreWebView2.ExecuteScriptAsync(
                            "getComputedStyle(document.getElementById('target')).display");
                        display = JsonSerializer.Deserialize<string>(result);
                        if (display == "none")
                            break;
                        await Task.Delay(100);
                    }
                    Assert.Equal("none", display);
                }
                finally
                {
                    pane.Dispose();
                    window.Close();
                }
            });

            var request = await logoutRequest.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("POST", request.Method);
            Assert.Equal("/logout", request.Path);
            Assert.Equal("token=session-marker", request.Body);
            await server.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            listener.Stop();
            listener.Close();
            try { await server.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (OperationCanceledException) { }
            catch (HttpListenerException) { }
            catch (ObjectDisposedException) { }
            try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static async Task WriteResponseAsync(HttpListenerContext context, string html)
    {
        var bytes = Encoding.UTF8.GetBytes(html);
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes);
        context.Response.Close();
    }

    [Fact]
    public async Task BackgroundPane_SleepsAndWakesWithoutLosingPage()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"SearchBrowserPane_{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var page = Path.Combine(directory, "page.html");
        await File.WriteAllTextAsync(page, "<!doctype html><title>Pane test</title><p>Local page</p>");
        try
        {
            await WpfTestHost.RunAsync(async app =>
            {
                var storage = new StorageService(Path.Combine(directory, "data"));
                var settings = new AppSettings { AdBlockEnabled = false, AutoUpdateFilterLists = false };
                var filters = new FilterListService(storage);
                SetAppProperty(app, nameof(App.Storage), storage);
                SetAppProperty(app, nameof(App.Settings), settings);
                SetAppProperty(app, nameof(App.Session), new SessionState());
                SetAppProperty(app, nameof(App.FilterLists), filters);
                SetAppProperty(app, nameof(App.AdBlock), new AdBlockService(filters));
                SetAppProperty(app, nameof(App.EnvironmentManager), new WebViewEnvironmentManager(storage, () => settings));
                SetAppProperty(app, nameof(App.Favicons), new FaviconService(storage));
                SetAppProperty(app, nameof(App.SiteDiagnostics), new SiteDiagnosticsService(storage.SiteDiagnosticsPath, () => false));
                var space = new Space { Id = "sleep-test", ProfileFolderName = "sleep_test" };
                var tab = new BrowserTab();
                var pane = new BrowserPaneHost(app, space, tab);
                var window = new Window
                {
                    Content = pane, Width = 480, Height = 320, Left = -10000, Top = -10000,
                    Opacity = 0.01, ShowInTaskbar = false, WindowStyle = WindowStyle.ToolWindow
                };
                try
                {
                    window.Show();
                    var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    pane.NavigationSucceeded += (_, _) => loaded.TrySetResult(true);
                    var url = new Uri(page).AbsoluteUri;
                    await pane.NavigateAsync(url);
                    await loaded.Task.WaitAsync(TimeSpan.FromSeconds(15));
                    var webView = FindWebView(pane) ?? throw new InvalidOperationException("Pane did not create a WebView2 control.");
                    pane.Visibility = Visibility.Collapsed;

                    Assert.True(await pane.TrySleepAsync());
                    Assert.True(pane.IsSuspended);
                    Assert.True(tab.IsSleeping);
                    pane.WakeIfSleeping();
                    Assert.False(pane.IsSuspended);
                    Assert.False(tab.IsSleeping);
                    Assert.Equal(url, webView.CoreWebView2.Source);
                    Assert.Equal("Pane test", webView.CoreWebView2.DocumentTitle);
                    Assert.Equal(url, tab.Url);
                    Assert.Equal("Pane test", tab.Title);
                }
                finally
                {
                    pane.Dispose();
                    window.Close();
                }
            });
        }
        finally
        {
            try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void SetAppProperty(App app, string name, object value) =>
        typeof(App).GetProperty(name)!.SetValue(app, value);

    private static WebView2? FindWebView(DependencyObject node)
    {
        if (node is WebView2 view) return view;
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var found = FindWebView(System.Windows.Media.VisualTreeHelper.GetChild(node, i));
            if (found != null) return found;
        }
        return null;
    }
    [Fact]
    public void SessionRestore_RetainsActiveSpaceAndItsSelectedTab()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"SearchBrowserSession_{Guid.NewGuid():N}");
        try
        {
            var storage = new StorageService(directory);
            var personal = new Space { Id = "personal", ProfileFolderName = "personal_profile" };
            personal.Tabs.Add(new BrowserTab { Id = "personal-tab", Url = "https://personal.example/" });
            personal.ActiveTabId = "personal-tab";
            var work = new Space { Id = "work", ProfileFolderName = "work_profile" };
            work.Tabs.Add(new BrowserTab { Id = "work-first", Url = "https://work.example/first" });
            work.Tabs.Add(new BrowserTab { Id = "work-selected", Url = "https://work.example/selected" });
            work.ActiveTabId = "work-selected";
            storage.SaveSession(new SessionState { Spaces = [personal, work], ActiveSpaceId = "work" });

            var restored = new StorageService(directory).LoadSession();

            Assert.Equal("work", restored.ActiveSpaceId);
            var restoredWork = Assert.Single(restored.Spaces, space => space.Id == "work");
            Assert.Equal("work-selected", restoredWork.ActiveTabId);
            Assert.Equal("https://work.example/selected", Assert.Single(restoredWork.Tabs, tab => tab.Id == restoredWork.ActiveTabId).Url);
            Assert.Equal("personal_profile", Assert.Single(restored.Spaces, space => space.Id == "personal").ProfileFolderName);
            Assert.Equal("work_profile", restoredWork.ProfileFolderName);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task SpaceProfiles_DoNotShareCookies()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"SearchBrowserProfiles_{Guid.NewGuid():N}");
        try
        {
            await WpfTestHost.RunAsync(async _ =>
            {
                var storage = new StorageService(directory);
                var manager = new WebViewEnvironmentManager(storage);
                var personal = new Space { Id = "personal", ProfileFolderName = "personal_profile" };
                var work = new Space { Id = "work", ProfileFolderName = "work_profile" };
                var personalView = new WebView2();
                var workView = new WebView2();
                var window = new Window
                {
                    Content = new Grid { Children = { personalView, workView } },
                    Width = 480, Height = 320, Left = -10000, Top = -10000,
                    Opacity = 0.01, ShowInTaskbar = false, WindowStyle = WindowStyle.ToolWindow
                };

                try
                {
                    window.Show();
                    await personalView.EnsureCoreWebView2Async(await manager.GetEnvironmentAsync(personal));
                    await workView.EnsureCoreWebView2Async(await manager.GetEnvironmentAsync(work));
                    var firstCookies = personalView.CoreWebView2.CookieManager;
                    var secondCookies = workView.CoreWebView2.CookieManager;
                    firstCookies.AddOrUpdateCookie(firstCookies.CreateCookie("space-test", "personal", "example.test", "/"));

                    Assert.Single(await firstCookies.GetCookiesAsync("https://example.test/"), cookie => cookie.Name == "space-test");
                    Assert.DoesNotContain(await secondCookies.GetCookiesAsync("https://example.test/"), cookie => cookie.Name == "space-test");
                }
                finally
                {
                    window.Close();
                    personalView.Dispose();
                    workView.Dispose();
                }
            });
        }
        finally
        {
            try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

}
