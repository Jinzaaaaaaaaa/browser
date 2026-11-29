using System.IO;
using System.Text.Json;
using System.Threading;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using SearchBrowser.Services;
using Xunit;

namespace SearchBrowser.Tests;

[Collection("WPF tests")]
public sealed class YouTubeUiSmokeTests
{
    [Fact]
    public async Task GenericCosmetics_WaitForShieldAndLeaveYouTubeIconsVisible()
    {
        const string html = """
            <!doctype html>
            <html><body>
              <header id="masthead">
                <button class="yt-icon" id="menu">Menu</button>
                <button class="yt-icon" id="search">Search</button>
              </header>
              <nav id="guide"><button class="yt-icon" id="home">Home</button></nav>
              <div class="ad-slot" id="ad">Sponsored</div>
            </body></html>
            """;

        var sitePath = Path.Combine(Path.GetTempPath(), $"YouTubeUiSmoke_{Guid.NewGuid():N}");
        Directory.CreateDirectory(sitePath);
        await File.WriteAllTextAsync(Path.Combine(sitePath, "index.html"), html);
        long genericRequestCount = 0;
        var genericRequests = new List<string>();
        try
        {
            await WpfTestHost.RunAsync(async _ =>
            {
                var webView = new WebView2();
                var window = new Window
                {
                    Content = webView,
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
                    var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(sitePath, "profile"));
                    await webView.EnsureCoreWebView2Async(environment);
                    var core = webView.CoreWebView2;
                    core.SetVirtualHostNameToFolderMapping(
                        "searchbrowser-smoke.test",
                        sitePath,
                        CoreWebView2HostResourceAccessKind.Allow);
                    await core.AddScriptToExecuteOnDocumentCreatedAsync(
                        AdBlockPageScriptService.BuildGenericCosmeticBootstrapScript());

                    core.WebMessageReceived += (_, eventArgs) =>
                    {
                        using var message = JsonDocument.Parse(eventArgs.WebMessageAsJson);
                        var root = message.RootElement;
                        if (!root.TryGetProperty("type", out var type) || type.GetString() != "adblock-generic")
                            return;

                        Interlocked.Increment(ref genericRequestCount);
                        genericRequests.Add(root.ToString());
                        var requestId = root.GetProperty("requestId").GetString();
                        core.PostWebMessageAsJson(JsonSerializer.Serialize(new
                        {
                            type = "adblock-generic-response",
                            requestId,
                            url = core.Source,
                            selectors = new[] { ".ad-slot" }
                        }));
                    };

                    var navigation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    core.NavigationCompleted += (_, eventArgs) =>
                    {
                        if (eventArgs.IsSuccess)
                            navigation.TrySetResult(true);
                        else
                            navigation.TrySetException(new InvalidOperationException($"Smoke page failed: {eventArgs.WebErrorStatus}"));
                    };

                    core.Navigate("https://searchbrowser-smoke.test/index.html");
                    await navigation.Task.WaitAsync(TimeSpan.FromSeconds(15));

                    async Task<bool> IsVisibleAsync(string selector)
                    {
                        var script = $"(() => {{ const el = document.querySelector({JsonSerializer.Serialize(selector)}); return !!el && getComputedStyle(el).display !== 'none' && el.getClientRects().length > 0; }})()";
                        var result = await core.ExecuteScriptAsync(script);
                        return JsonDocument.Parse(result).RootElement.GetBoolean();
                    }

                    async Task WaitForAsync(Func<Task<bool>> predicate, string failureMessage)
                    {
                        for (var attempt = 0; attempt < 80; attempt++)
                        {
                            if (await predicate())
                                return;
                            await Task.Delay(50);
                        }

                        throw new TimeoutException(failureMessage);
                    }

                    await Task.Delay(250);
                    Assert.Equal(0, Interlocked.Read(ref genericRequestCount));
                    Assert.True(await IsVisibleAsync(".yt-icon"));
                    Assert.True(await IsVisibleAsync(".ad-slot"));

                    core.PostWebMessageAsJson(AdBlockPageScriptService.BuildGenericCosmeticModeMessage(true));
                    await WaitForAsync(
                        () => Task.FromResult(Interlocked.Read(ref genericRequestCount) > 0),
                        "Enabled cosmetic mode did not scan the page.");
                    await WaitForAsync(
                        async () => !await IsVisibleAsync(".ad-slot"),
                        "Enabled cosmetic mode did not hide the test ad slot.");
                    Assert.True(await IsVisibleAsync(".yt-icon"));

                    core.PostWebMessageAsJson(AdBlockPageScriptService.BuildGenericCosmeticModeMessage(false));
                    await WaitForAsync(
                        () => IsVisibleAsync(".ad-slot"),
                        "Disabled cosmetic mode did not restore the page element.");

                    await Task.Delay(300);
                    var requestsBeforeMutation = Interlocked.Read(ref genericRequestCount);
                    await core.ExecuteScriptAsync("const element = document.createElement('div'); element.className = 'new-ad-slot'; document.body.append(element);");
                    await Task.Delay(350);
                    Assert.True(
                        requestsBeforeMutation == Interlocked.Read(ref genericRequestCount),
                        string.Join(Environment.NewLine, genericRequests));
                    Assert.True(await IsVisibleAsync(".yt-icon"));
                }
                finally
                {
                    window.Close();
                    webView.Dispose();
                }
            });
        }
        finally
        {
            try { Directory.Delete(sitePath, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

}
