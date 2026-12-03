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
                    const string page = "<!doctype html><canvas id='fingerprint' width='16' height='16'></canvas><form method='post' action='/logout?utm_source=facebook'><input name='token' value='session-marker'><input type='hidden' name='fp' id='fp'></form><script>const canvas=document.getElementById('fingerprint');const context=canvas.getContext('2d');context.fillStyle='rgb(17,34,51)';context.fillRect(0,0,16,16);const pixels=context.getImageData(0,0,16,16).data;let changed=false;for(let i=0;i<pixels.length;i+=4){if(pixels[i]!==17||pixels[i+1]!==34||pixels[i+2]!==51){changed=true;break}}const first=canvas.toDataURL();const second=canvas.toDataURL();const image=new Image();image.onload=()=>{const sameSize=image.naturalWidth===16&&image.naturalHeight===16;document.getElementById('fp').value=changed&&first===second&&sameSize?'protected':'unprotected';document.forms[0].submit()};image.onerror=()=>{document.getElementById('fp').value='unprotected';document.forms[0].submit()};image.src=first</script>";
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
                    FingerprintProtectionMode = FingerprintProtectionMode.Balanced,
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
                var webResourceObserved = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                var navigationResult = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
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
                    var navigationTask = pane.NavigateAsync($"{baseUrl}start");
                    var webView = FindWebView(pane) ?? throw new InvalidOperationException("Pane did not create a WebView2 control.");
                    bool observerAttached = false;
                    void AttachObserver()
                    {
                        if (observerAttached || webView.CoreWebView2 == null)
                            return;

                        observerAttached = true;
                        webView.CoreWebView2.WebResourceRequested += (_, args) =>
                        {
                            if (Uri.TryCreate(args.Request.Uri, UriKind.Absolute, out var requestUri) &&
                                requestUri.AbsolutePath is "/start" or "/logout")
                                webResourceObserved.TrySetResult($"{args.ResourceContext}/{requestUri.AbsolutePath}");
                        };
                        webView.CoreWebView2.NavigationCompleted += (_, args) =>
                            navigationResult.TrySetResult($"{args.IsSuccess}/{args.WebErrorStatus}/{webView.CoreWebView2.Source}");
                    }
                    webView.CoreWebView2InitializationCompleted += (_, args) =>
                    {
                        if (args.IsSuccess)
                            AttachObserver();
                    };
                    AttachObserver();
                    await navigationTask;
                    try { await logoutRequest.Task.WaitAsync(TimeSpan.FromSeconds(15)); }
                    catch (TimeoutException)
                    {
                        var requestState = webResourceObserved.Task.IsCompleted ? webResourceObserved.Task.Result : "no WebResourceRequested event";
                        var navState = navigationResult.Task.IsCompleted ? navigationResult.Task.Result : "no NavigationCompleted event";
                        throw new InvalidOperationException($"POST target was not reached. Observed request: {requestState}; navigation: {navState}; core source: {webView.CoreWebView2?.Source}");
                    }
                    await completed.Task.WaitAsync(TimeSpan.FromSeconds(15));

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
            Assert.Equal("token=session-marker&fp=protected", request.Body);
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

    [Fact]
    public async Task CrossSiteLink_RegistersFingerprintScriptBeforeFirstPageScript()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"SearchBrowserFingerprintLink_{Guid.NewGuid():N}");
        using var mainPortProbe = new TcpListener(IPAddress.Loopback, 0);
        mainPortProbe.Start();
        var mainPort = ((IPEndPoint)mainPortProbe.LocalEndpoint).Port;
        mainPortProbe.Stop();
        using var childPortProbe = new TcpListener(IPAddress.Loopback, 0);
        childPortProbe.Start();
        var childPort = ((IPEndPoint)childPortProbe.LocalEndpoint).Port;
        childPortProbe.Stop();

        var mainUrl = $"http://localhost:{mainPort}/";
        var childUrl = $"http://localhost:{childPort}/child";
        using var mainListener = new HttpListener();
        mainListener.Prefixes.Add(mainUrl);
        mainListener.Start();
        using var childListener = new HttpListener();
        childListener.Prefixes.Add($"http://localhost:{childPort}/");
        childListener.Start();

        var mainHtml = $"<!doctype html><title>launcher</title><a id='go' href='{childUrl}'>go</a>";
        var childHtml = """
            <!doctype html><canvas id="fingerprint" width="16" height="16"></canvas>
            <script>
              const canvas = document.getElementById('fingerprint');
              const context = canvas.getContext('2d');
              context.fillStyle = 'rgb(17,34,51)';
              context.fillRect(0, 0, 16, 16);
              const pixels = context.getImageData(0, 0, 16, 16).data;
              let changed = false;
              for (let i = 0; i < pixels.length; i += 4) {
                if (pixels[i] !== 17 || pixels[i + 1] !== 34 || pixels[i + 2] !== 51) { changed = true; break; }
              }
              document.title = changed ? 'protected' : 'unprotected';
            </script>
            """;
        var mainServer = ServePageAsync(mainListener, mainHtml);
        var childServer = ServePageAsync(childListener, childHtml);

        try
        {
            Directory.CreateDirectory(directory);
            await WpfTestHost.RunAsync(async app =>
            {
                var storage = new StorageService(Path.Combine(directory, "data"));
                var settings = new AppSettings
                {
                    AdBlockEnabled = false,
                    AutoUpdateFilterLists = false,
                    FingerprintProtectionMode = FingerprintProtectionMode.Balanced
                };
                var filters = new FilterListService(storage);
                SetAppProperty(app, nameof(App.Storage), storage);
                SetAppProperty(app, nameof(App.Settings), settings);
                SetAppProperty(app, nameof(App.Session), new SessionState());
                SetAppProperty(app, nameof(App.FilterLists), filters);
                SetAppProperty(app, nameof(App.AdBlock), new AdBlockService(filters));
                SetAppProperty(app, nameof(App.EnvironmentManager), new WebViewEnvironmentManager(storage, () => settings));
                SetAppProperty(app, nameof(App.Favicons), new FaviconService(storage));
                SetAppProperty(app, nameof(App.SiteDiagnostics), new SiteDiagnosticsService(storage.SiteDiagnosticsPath, () => false));

                var pane = new BrowserPaneHost(app, new Space { Id = "fingerprint-link", ProfileFolderName = "fingerprint_link" }, new BrowserTab());
                var initialLoaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var childLoaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                pane.NavigationSucceeded += (_, _) =>
                {
                    if (Uri.TryCreate(pane.Tab.Url, UriKind.Absolute, out var current) && current.AbsolutePath == "/child")
                        childLoaded.TrySetResult(true);
                    else if (Uri.TryCreate(pane.Tab.Url, UriKind.Absolute, out current) && current.AbsolutePath == "/")
                        initialLoaded.TrySetResult(true);
                };
                var window = new Window
                {
                    Content = pane, Width = 480, Height = 320, Left = -10000, Top = -10000,
                    Opacity = 0.01, ShowInTaskbar = false, WindowStyle = WindowStyle.ToolWindow
                };

                try
                {
                    window.Show();
                    await pane.NavigateAsync(mainUrl);
                    await initialLoaded.Task.WaitAsync(TimeSpan.FromSeconds(15));
                    var webView = FindWebView(pane) ?? throw new InvalidOperationException("Pane did not create a WebView2 control.");
                    await webView.CoreWebView2.ExecuteScriptAsync("document.getElementById('go').click()");
                    await childLoaded.Task.WaitAsync(TimeSpan.FromSeconds(15));

                    string? title = null;
                    for (var attempt = 0; attempt < 20; attempt++)
                    {
                        title = webView.CoreWebView2.DocumentTitle;
                        if (title == "protected")
                            break;
                        await Task.Delay(50);
                    }
                    Assert.Equal("protected", title);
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
            mainListener.Stop();
            childListener.Stop();
            try { await mainServer.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (HttpListenerException) { }
            catch (ObjectDisposedException) { }
            try { await childServer.WaitAsync(TimeSpan.FromSeconds(5)); }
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

    private static Task ServePageAsync(HttpListener listener, string html) => Task.Run(async () =>
    {
        while (listener.IsListening)
        {
            HttpListenerContext context;
            try { context = await listener.GetContextAsync(); }
            catch (HttpListenerException) { return; }
            catch (ObjectDisposedException) { return; }
            await WriteResponseAsync(context, html);
        }
    });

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

    [Fact]
    public async Task BrowserPane_BlocksFilterListedIframeBeforeItReachesServer()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"SearchBrowserIframe_{Guid.NewGuid():N}");
        using var mainPortProbe = new TcpListener(IPAddress.Loopback, 0);
        mainPortProbe.Start();
        var mainPort = ((IPEndPoint)mainPortProbe.LocalEndpoint).Port;
        mainPortProbe.Stop();
        using var iframePortProbe = new TcpListener(IPAddress.Loopback, 0);
        iframePortProbe.Start();
        var iframePort = ((IPEndPoint)iframePortProbe.LocalEndpoint).Port;
        iframePortProbe.Stop();

        var mainUrl = $"http://localhost:{mainPort}/";
        var iframeUrl = $"http://localhost:{iframePort}/tracker";
        using var mainListener = new HttpListener();
        mainListener.Prefixes.Add(mainUrl);
        mainListener.Start();
        using var iframeListener = new HttpListener();
        iframeListener.Prefixes.Add($"http://localhost:{iframePort}/");
        iframeListener.Start();
        var iframeReachedServer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var mainServer = Task.Run(async () =>
        {
            while (mainListener.IsListening)
            {
                HttpListenerContext context;
                try { context = await mainListener.GetContextAsync(); }
                catch (HttpListenerException) { return; }
                catch (ObjectDisposedException) { return; }

                await WriteResponseAsync(
                    context,
                    $"<!doctype html><title>Iframe filter fixture</title><iframe src='{iframeUrl}'></iframe>");
            }
        });
        var iframeServer = Task.Run(async () =>
        {
            while (iframeListener.IsListening)
            {
                HttpListenerContext context;
                try { context = await iframeListener.GetContextAsync(); }
                catch (HttpListenerException) { return; }
                catch (ObjectDisposedException) { return; }

                iframeReachedServer.TrySetResult(true);
                await WriteResponseAsync(context, "<!doctype html><title>Tracker frame</title>");
            }
        });

        try
        {
            Directory.CreateDirectory(directory);
            await WpfTestHost.RunAsync(async app =>
            {
                var storage = new StorageService(Path.Combine(directory, "data"));
                File.WriteAllText(Path.Combine(storage.FilterListsDirectory, "iframe-test.txt"), "||localhost^");
                var settings = new AppSettings
                {
                    AdBlockEnabled = true,
                    TrackerBlockEnabled = true,
                    SiteDiagnosticsEnabled = true,
                    AutoUpdateFilterLists = false,
                    FilterListSubscriptions =
                    [
                        new FilterListSubscription
                        {
                            Id = "iframe-test",
                            Name = "Iframe test",
                            FileName = "iframe-test.txt",
                            Enabled = true
                        }
                    ]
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
                var diagnostics = new SiteDiagnosticsService(storage.SiteDiagnosticsPath, () => settings.SiteDiagnosticsEnabled);
                SetAppProperty(app, nameof(App.SiteDiagnostics), diagnostics);

                var pane = new BrowserPaneHost(
                    app,
                    new Space { Id = "iframe-filter-test", ProfileFolderName = "iframe_filter_test" },
                    new BrowserTab());
                var iframeRequestObserved = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                var navigationCompleted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                pane.NavigationSucceeded += (_, _) => navigationCompleted.TrySetResult(true);
                var window = new Window
                {
                    Content = pane,
                    Width = 480,
                    Height = 320,
                    Left = -10000,
                    Top = -10000,
                    Opacity = 0.01,
                    ShowInTaskbar = false,
                    WindowStyle = WindowStyle.ToolWindow
                };
                try
                {
                    window.Show();
                    var navigationTask = pane.NavigateAsync(mainUrl);
                    var webView = FindWebView(pane) ?? throw new InvalidOperationException("Pane did not create a WebView2 control.");
                    bool observerAttached = false;
                    void AttachRequestObserver()
                    {
                        if (observerAttached || webView.CoreWebView2 == null)
                            return;

                        observerAttached = true;
                        webView.CoreWebView2.WebResourceRequested += (_, requestArgs) =>
                        {
                            if (!Uri.TryCreate(requestArgs.Request.Uri, UriKind.Absolute, out var requestUri) ||
                                requestUri.AbsolutePath != "/tracker")
                            {
                                return;
                            }

                            var destination = requestArgs.Request.Headers.Contains("Sec-Fetch-Dest")
                                ? requestArgs.Request.Headers.GetHeader("Sec-Fetch-Dest")
                                : "missing";
                            iframeRequestObserved.TrySetResult($"{requestArgs.ResourceContext}/{destination}");
                        };
                    }
                    webView.CoreWebView2InitializationCompleted += (_, args) =>
                    {
                        if (args.IsSuccess)
                            AttachRequestObserver();
                    };
                    AttachRequestObserver();
                    await navigationTask;
                    await navigationCompleted.Task.WaitAsync(TimeSpan.FromSeconds(15));

                    var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
                    IReadOnlyList<SiteDiagnosticsService.DiagnosticSummaryEntry> entries = [];
                    while (DateTime.UtcNow < deadline &&
                           !iframeReachedServer.Task.IsCompleted &&
                           !entries.Any(entry => entry.Event == "blocked-request" && entry.Source == "filter-list-engine"))
                    {
                        entries = diagnostics.GetRecentEntries("localhost");
                        await Task.Delay(50);
                    }

                    entries = diagnostics.GetRecentEntries("localhost");
                    var blockedIframeEntries = entries.Where(entry =>
                        entry.Event == "blocked-request" &&
                        entry.RequestHost == "localhost" &&
                        entry.Source == "filter-list-engine").ToArray();
                    Assert.True(
                        blockedIframeEntries.Length > 0,
                        "No filter-engine block was recorded. Decisions: " +
                        string.Join(", ", entries.Select(entry => $"{entry.Event}/{entry.ResourceType}/{entry.Source}")) +
                        $"; observed iframe request: {(iframeRequestObserved.Task.IsCompleted ? iframeRequestObserved.Task.Result : "none")}");
                    Assert.Contains(entries, entry =>
                        entry.Event == "allowed-request" &&
                        entry.RequestHost == "localhost" &&
                        entry.ResourceType == "Document" &&
                        entry.Source == "top-level-document");
                    var observedIframeRequest = await iframeRequestObserved.Task.WaitAsync(TimeSpan.FromSeconds(2));
                    Assert.StartsWith("Document/", observedIframeRequest);
                    Assert.Contains(blockedIframeEntries, entry => entry.ResourceType == "Subdocument");
                    Assert.False(iframeReachedServer.Task.IsCompleted, "The filter-listed iframe request reached its server.");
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
            mainListener.Stop();
            iframeListener.Stop();
            try { await mainServer.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (HttpListenerException) { }
            catch (ObjectDisposedException) { }
            try { await iframeServer.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (HttpListenerException) { }
            catch (ObjectDisposedException) { }
            try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task BrowserPane_WaitsForCachedFilterListsBeforeCreatingWebView()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"SearchBrowserFilterReady_{Guid.NewGuid():N}");
        using var portProbe = new TcpListener(IPAddress.Loopback, 0);
        portProbe.Start();
        var port = ((IPEndPoint)portProbe.LocalEndpoint).Port;
        portProbe.Stop();

        var url = $"http://localhost:{port}/";
        using var listener = new HttpListener();
        listener.Prefixes.Add(url);
        listener.Start();
        var pageReachedServer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = Task.Run(async () =>
        {
            try
            {
                var context = await listener.GetContextAsync();
                pageReachedServer.TrySetResult(true);
                await WriteResponseAsync(context, "<!doctype html><title>Filter lists ready</title>");
            }
            catch (HttpListenerException) { }
            catch (ObjectDisposedException) { }
        });

        try
        {
            Directory.CreateDirectory(directory);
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

                var filterListsReady = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                SetAppProperty(app, "FilterListsReady", filterListsReady.Task);
                var pane = new BrowserPaneHost(
                    app,
                    new Space { Id = "filter-ready-test", ProfileFolderName = "filter_ready_test" },
                    new BrowserTab());
                var window = new Window
                {
                    Content = pane, Width = 480, Height = 320, Left = -10000, Top = -10000,
                    Opacity = 0.01, ShowInTaskbar = false, WindowStyle = WindowStyle.ToolWindow
                };
                Task? navigationTask = null;
                try
                {
                    window.Show();
                    navigationTask = pane.NavigateAsync(url);
                    Assert.Null(FindWebView(pane));

                    filterListsReady.TrySetResult(true);
                    await navigationTask;
                    await pageReachedServer.Task.WaitAsync(TimeSpan.FromSeconds(15));
                }
                finally
                {
                    filterListsReady.TrySetResult(true);
                    pane.Dispose();
                    window.Close();
                    if (navigationTask != null)
                    {
                        try { await navigationTask; }
                        catch { }
                    }
                }
            });
        }
        finally
        {
            listener.Stop();
            try { await server.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (HttpListenerException) { }
            catch (ObjectDisposedException) { }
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
