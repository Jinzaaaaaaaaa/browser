using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using SearchBrowser;
using SearchBrowser.Controls;
using SearchBrowser.Models;
using SearchBrowser.Services;
using Xunit;

namespace SearchBrowser.Tests;

[Collection("WPF tests")]
public sealed class CallingSmokeTests
{
    [Theory]
    [InlineData(false, "")]
    [InlineData(false, "/popup")]
    [InlineData(true, "about:blank")]
    public async Task UserPopup_PreservesOpenerProfileAndScriptClose(bool isPrivate, string url)
    {
        using var site = new LocalCallSite();
        await WpfTestHost.RunAsync(async app =>
        {
            using var fixture = new CallFixture(app, isPrivate);
            var opener = fixture.Opener;
            await opener.NavigateAsync(site.Url);
            var core = FindWebView(opener).CoreWebView2;
            await WaitForAsync(core, "document.readyState === 'complete'");
            BrowserPaneHost? popup = null;
            bool closed = false;
            opener.CreatePopupPaneHandler = () =>
            {
                popup = fixture.AddPane();
                popup.CloseRequested += (_, _) => { closed = true; popup.Dispose(); };
                return popup;
            };
            var destination = url == "/popup" ? site.Url + "popup" : url;
            await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", JsonSerializer.Serialize(new
            {
                expression = "void (window.popup = window.open(" + JsonSerializer.Serialize(destination) + ", 'call'))",
                userGesture = true
            }));
            await WaitForAsync(core, "!!window.popup && !window.popup.closed && window.popup.opener === window");
            Assert.NotNull(popup);
            var child = FindWebView(popup).CoreWebView2;
            Assert.Equal(core.Profile.ProfileName, child.Profile.ProfileName);
            Assert.Equal(core.Profile.IsInPrivateModeEnabled, child.Profile.IsInPrivateModeEnabled);
            Assert.Equal(core.Environment.UserDataFolder, child.Environment.UserDataFolder);
            if (url == "/popup")
                await WaitForAsync(core, "window.popupReply === 'connected'");
            else
            {
                await core.ExecuteScriptAsync("window.popup.opener.popupReply = 'connected'");
                await WaitForAsync(core, "window.popupReply === 'connected'");
            }
            await child.ExecuteScriptAsync("window.close()");
            for (var i = 0; i < 50 && !closed; i++) await Task.Delay(50);
            Assert.True(closed);
        });
    }

    [Fact]
    public async Task CaptureWithoutGesture_SerializesConsentAndRechecksNavigation()
    {
        using var site = new LocalCallSite();
        await WpfTestHost.RunAsync(async app =>
        {
            using var fixture = new CallFixture(app);
            // Fake devices exercise real permission events without opening a camera or microphone.
            var environment = await CoreWebView2Environment.CreateAsync(null,
                Path.Combine(fixture.DirectoryPath, "fake-devices"), new CoreWebView2EnvironmentOptions
                { AdditionalBrowserArguments = "--use-fake-device-for-media-stream" });
            var cache = (ConcurrentDictionary<string, Task<CoreWebView2Environment>>)typeof(WebViewEnvironmentManager)
                .GetField("_environments", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(app.EnvironmentManager)!;
            cache["space:calling_test"] = Task.FromResult(environment);
            var pane = fixture.Opener;
            await pane.NavigateAsync(site.Url);
            var core = FindWebView(pane).CoreWebView2;
            await WaitForAsync(core, "document.readyState === 'complete'");
            fixture.Window.Activate();
            Assert.True(fixture.Window.IsActive);
            var decision = new TaskCompletionSource<(bool, bool)>();
            var prompts = new List<CoreWebView2PermissionKind>();
            pane.PermissionPromptHandler = (_, kind) =>
            {
                prompts.Add(kind);
                return decision.Task;
            };
            await core.ExecuteScriptAsync("void navigator.mediaDevices.getUserMedia({audio:true,video:true}).then(s => {s.getTracks().forEach(t => t.stop()); window.capture='allowed'}, () => window.capture='denied')");
            for (var i = 0; i < 80 && prompts.Count == 0; i++) await Task.Delay(50);
            Assert.Single(prompts);
            await Task.Delay(150);
            Assert.Single(prompts);
            decision.SetResult((true, false));
            await WaitForAsync(core, "window.capture === 'allowed'");
            Assert.Contains(CoreWebView2PermissionKind.Camera, prompts);
            Assert.Contains(CoreWebView2PermissionKind.Microphone, prompts);

            // A stale consent result must not grant or remember access after navigation.
            decision = new TaskCompletionSource<(bool, bool)>();
            prompts.Clear();
            await core.ExecuteScriptAsync("void navigator.mediaDevices.getUserMedia({audio:true}).then(s => s.getTracks().forEach(t => t.stop()), () => {})");
            for (var i = 0; i < 80 && prompts.Count == 0; i++) await Task.Delay(50);
            Assert.Single(prompts);
            await pane.NavigateAsync(site.Url + "next");
            await WaitForAsync(core, "location.pathname === '/next' && document.readyState === 'complete'");
            decision.SetResult((true, true));
            await Task.Delay(150);
            Assert.Empty(app.Settings.SitePermissions);
        });
    }

    private static async Task WaitForAsync(CoreWebView2 core, string expression)
    {
        for (var i = 0; i < 100; i++)
        {
            if (await core.ExecuteScriptAsync(expression) == "true") return;
            await Task.Delay(50);
        }
        Assert.Fail("WebView condition timed out: " + expression);
    }

    private static WebView2 FindWebView(BrowserPaneHost pane) =>
        pane.Children.OfType<Grid>().SelectMany(grid => grid.Children.OfType<WebView2>()).Single();

    private sealed class CallFixture : IDisposable
    {
        public string DirectoryPath { get; } = Path.Combine(Path.GetTempPath(), "SearchBrowserCalling_" + Guid.NewGuid().ToString("N"));
        public Window Window { get; }
        public BrowserPaneHost Opener { get; }
        private readonly App _app;
        private readonly bool _isPrivate;
        private readonly Space _space = new() { Id = "calling-test", ProfileFolderName = "calling_test" };
        private readonly Grid _stage = new();
        private readonly List<BrowserPaneHost> _panes = [];

        public CallFixture(App app, bool isPrivate = false)
        {
            _app = app;
            _isPrivate = isPrivate;
            var storage = new StorageService(Path.Combine(DirectoryPath, "data"));
            var settings = new AppSettings { AdBlockEnabled = false, AutoUpdateFilterLists = false, HttpsOnlyMode = false };
            var filters = new FilterListService(storage);
            void Set(string name, object value) => typeof(App).GetProperty(name)!.SetValue(app, value);
            Set(nameof(App.Storage), storage);
            Set(nameof(App.Settings), settings);
            Set(nameof(App.Session), new SessionState());
            Set(nameof(App.FilterLists), filters);
            Set(nameof(App.AdBlock), new AdBlockService(filters));
            Set(nameof(App.EnvironmentManager), new WebViewEnvironmentManager(storage, () => settings));
            Set(nameof(App.Favicons), new FaviconService(storage));
            Set(nameof(App.SiteDiagnostics), new SiteDiagnosticsService(storage.SiteDiagnosticsPath, () => false));
            Opener = AddPane();
            Window = new Window
            {
                Content = _stage, Width = 480, Height = 320, Left = -10000, Top = -10000,
                Opacity = 0.01, ShowInTaskbar = false, WindowStyle = WindowStyle.ToolWindow
            };
            Window.Show();
        }

        public BrowserPaneHost AddPane()
        {
            var pane = new BrowserPaneHost(_app, _space, new BrowserTab { SpaceId = _space.Id, IsActive = true }, _isPrivate);
            _panes.Add(pane);
            _stage.Children.Add(pane);
            return pane;
        }

        public void Dispose()
        {
            foreach (var pane in _panes) pane.Dispose();
            Window.Close();
            try { Directory.Delete(DirectoryPath, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private sealed class LocalCallSite : IDisposable
    {
        private readonly HttpListener _listener = new();
        public string Url { get; }

        public LocalCallSite()
        {
            using var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            Url = "http://localhost:" + ((IPEndPoint)probe.LocalEndpoint).Port + "/";
            probe.Stop();
            _listener.Prefixes.Add(Url);
            _listener.Start();
            _ = ServeAsync();
        }

        private async Task ServeAsync()
        {
            try
            {
                while (_listener.IsListening)
                {
                    var context = await _listener.GetContextAsync();
                    var bytes = Encoding.UTF8.GetBytes(context.Request.Url?.AbsolutePath == "/popup"
                        ? "<!doctype html><title>Call popup</title><script>opener.postMessage('connected','*')</script>"
                        : "<!doctype html><title>Call test</title><script>addEventListener('message',e=>window.popupReply=e.data)</script>");
                    context.Response.ContentType = "text/html; charset=utf-8";
                    context.Response.ContentLength64 = bytes.Length;
                    await context.Response.OutputStream.WriteAsync(bytes);
                    context.Response.Close();
                }
            }
            catch (HttpListenerException) { }
            catch (ObjectDisposedException) { }
        }

        public void Dispose() => _listener.Close();
    }
}
