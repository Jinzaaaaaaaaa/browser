using System.Net;
using System.Net.Sockets;
using System.Text;

namespace SearchBrowser.BenchHarness;

internal sealed class LocalFixtureServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;

    public string BaseUrl { get; }

    public LocalFixtureServer()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        BaseUrl = $"http://127.0.0.1:{port}/";
        _listener.Prefixes.Add(BaseUrl);
        _listener.Start();
        _loop = Task.Run(ServeAsync);
    }

    private async Task ServeAsync()
    {
        while (!_cts.IsCancellationRequested && _listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); }
            catch { break; }

            _ = Task.Run(() => HandleRequestAsync(ctx));
        }
    }

    private static async Task HandleRequestAsync(HttpListenerContext ctx)
    {
        try
        {
            string path = ctx.Request.Url?.AbsolutePath ?? "/";
            string contentType = "text/html; charset=utf-8";
            string body;

            if (path == "/app.js")
            {
                contentType = "application/javascript; charset=utf-8";
                body = """
                    window.__fixtureState = { items: [] };
                    const root = document.getElementById('cards');
                    if (root) {
                        for (let i = 0; i < 120; i++) {
                            const div = document.createElement('div');
                            div.className = 'card';
                            div.textContent = 'Article ' + i + ' — reproducible fixture item';
                            root.appendChild(div);
                            window.__fixtureState.items.push({ id: i, buf: new Uint8Array(2048) });
                        }
                    }
                    """;
            }
            else if (path == "/style.css")
            {
                contentType = "text/css; charset=utf-8";
                body = """
                    body { font-family: system-ui, sans-serif; margin: 24px; background: #111; color: #eee; }
                    .grid { display: grid; grid-template-columns: repeat(3, 1fr); gap: 12px; }
                    .card { padding: 12px; border: 1px solid #333; border-radius: 8px; background: #1c1c1c; }
                    """;
            }
            else
            {
                string pageId = Uri.EscapeDataString(path.Trim('/'));
                body = $$"""
                    <!doctype html>
                    <html>
                    <head>
                        <meta charset="utf-8" />
                        <title>Fixture {{pageId}}</title>
                        <link rel="stylesheet" href="/style.css" />
                    </head>
                    <body>
                        <h1 id="heading">Fixture Page {{pageId}}</h1>
                        <div class="ad-banner">Simulated Ad Banner</div>
                        <div id="cards" class="grid"></div>
                        <script src="/app.js"></script>
                    </body>
                    </html>
                    """;
            }

            byte[] bytes = Encoding.UTF8.GetBytes(body);
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = contentType;
            ctx.Response.ContentLength64 = bytes.Length;
            await ctx.Response.OutputStream.WriteAsync(bytes);
        }
        catch
        {
        }
        finally
        {
            try { ctx.Response.Close(); } catch { }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        try { _listener.Close(); } catch { }
        try { _loop.Wait(500); } catch { }
        _cts.Dispose();
    }
}
