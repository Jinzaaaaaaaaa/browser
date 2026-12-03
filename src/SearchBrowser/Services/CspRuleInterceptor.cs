using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using SearchBrowser.Models;

namespace SearchBrowser.Services;

internal sealed class CspRuleInterceptor : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly CoreWebView2 _core;
    private readonly FilterListService _filterLists;
    private readonly Func<AppSettings> _getSettings;
    private readonly Action<string, Exception>? _logError;
    private CoreWebView2DevToolsProtocolEventReceiver? _receiver;
    private bool _disposed;

    private CspRuleInterceptor(
        CoreWebView2 core,
        FilterListService filterLists,
        Func<AppSettings> getSettings,
        Action<string, Exception>? logError)
    {
        _core = core;
        _filterLists = filterLists;
        _getSettings = getSettings;
        _logError = logError;
    }

    public static async Task<CspRuleInterceptor?> TryEnableAsync(
        CoreWebView2 core,
        FilterListService filterLists,
        Func<AppSettings> getSettings,
        Action<string, Exception>? logError = null)
    {
        var interceptor = new CspRuleInterceptor(core, filterLists, getSettings, logError);
        try
        {
            interceptor._receiver = core.GetDevToolsProtocolEventReceiver("Fetch.requestPaused");
            interceptor._receiver.DevToolsProtocolEventReceived += interceptor.OnRequestPaused;
            await core.CallDevToolsProtocolMethodAsync("Fetch.enable", """
                {"patterns":[
                  {"urlPattern":"http://*/*","resourceType":"Document","requestStage":"Response"},
                  {"urlPattern":"https://*/*","resourceType":"Document","requestStage":"Response"}
                ]}
                """);
            return interceptor;
        }
        catch (Exception ex)
        {
            if (interceptor._receiver != null)
                interceptor._receiver.DevToolsProtocolEventReceived -= interceptor.OnRequestPaused;
            interceptor._receiver = null;
            logError?.Invoke("EnableAdBlockCspInterception", ex);
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (_receiver != null)
        {
            _receiver.DevToolsProtocolEventReceived -= OnRequestPaused;
            _receiver = null;
        }

        _ = DisableAsync();
    }

    private async void OnRequestPaused(object? sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
    {
        string? requestId = null;
        try
        {
            using var document = JsonDocument.Parse(e.ParameterObjectAsJson);
            var root = document.RootElement;
            if (!root.TryGetProperty("requestId", out var requestIdValue) ||
                requestIdValue.ValueKind != JsonValueKind.String)
            {
                return;
            }

            requestId = requestIdValue.GetString();
            if (string.IsNullOrWhiteSpace(requestId))
                return;

            if (root.TryGetProperty("responseErrorReason", out var errorReason) &&
                errorReason.ValueKind == JsonValueKind.String &&
                !string.IsNullOrEmpty(errorReason.GetString()))
            {
                await ContinueRequestAsync(requestId);
                return;
            }

            int responseCode = root.TryGetProperty("responseStatusCode", out var responseCodeValue) &&
                               responseCodeValue.TryGetInt32(out var parsedCode)
                ? parsedCode
                : 0;
            bool canModifyResponse = responseCode >= 200 &&
                                     responseCode != 204 &&
                                     responseCode != 304 &&
                                     responseCode is not (>= 300 and < 400);

            var settings = _getSettings();
            if (canModifyResponse && (settings.AdBlockEnabled || settings.TrackerBlockEnabled))
            {
                var resourceType = root.TryGetProperty("resourceType", out var resourceTypeValue)
                    ? resourceTypeValue.GetString()
                    : null;
                var request = root.TryGetProperty("request", out var requestValue) ? requestValue : default;
                var url = request.ValueKind == JsonValueKind.Object && request.TryGetProperty("url", out var urlValue)
                    ? urlValue.GetString()
                    : null;
                var method = request.ValueKind == JsonValueKind.Object &&
                             request.TryGetProperty("method", out var methodValue) &&
                             methodValue.ValueKind == JsonValueKind.String &&
                             !string.IsNullOrWhiteSpace(methodValue.GetString())
                    ? methodValue.GetString()!
                    : "GET";
                var pageHost = Uri.TryCreate(url, UriKind.Absolute, out var pageUri) ? pageUri.Host : null;
                var policy = pageUri != null
                    ? ShieldPolicyResolver.Resolve(settings, pageHost, pageUri, FilterResourceType.Document, isMainDocument: true)
                    : null;

                if (policy?.EnableCspInterception == true &&
                    string.Equals(resourceType, "Document", StringComparison.OrdinalIgnoreCase) &&
                    WebViewPrivacyPolicyService.IsSafeHttpUrl(url) &&
                    _filterLists.TryCheckNetworkRequest(url!, url!, FilterResourceType.Document, method, out var match) &&
                    !match.Exception &&
                    !string.IsNullOrWhiteSpace(match.Csp) && match.Csp!.Length <= 8192 &&
                    !match.Csp.Any(char.IsControl))
                {
                    var headers = ReadHeaders(root);
                    headers.Add(new HeaderEntry("Content-Security-Policy", match.Csp));
                    var modified = JsonSerializer.Serialize(new
                    {
                        requestId,
                        responseCode,
                        responseHeaders = headers
                    }, JsonOptions);
                    await _core.CallDevToolsProtocolMethodAsync("Fetch.continueResponse", modified);
                    return;
                }
            }

            await ContinueUnmodifiedAsync(requestId);
        }
        catch (Exception ex)
        {
            if (_disposed)
                return;
            if (requestId != null)
            {
                try { await ContinueUnmodifiedAsync(requestId); }
                catch (Exception continueError) { _logError?.Invoke("ContinueAdBlockCspResponse", continueError); }
            }
            _logError?.Invoke("ApplyAdBlockCspResponse", ex);
        }
    }

    private static List<HeaderEntry> ReadHeaders(JsonElement root)
    {
        var headers = new List<HeaderEntry>();
        if (!root.TryGetProperty("responseHeaders", out var source) || source.ValueKind != JsonValueKind.Array)
            return headers;

        foreach (var header in source.EnumerateArray())
        {
            if (header.ValueKind != JsonValueKind.Object ||
                !header.TryGetProperty("name", out var nameValue) ||
                !header.TryGetProperty("value", out var valueValue))
            {
                continue;
            }

            var name = nameValue.GetString();
            var value = valueValue.GetString();
            if (string.IsNullOrWhiteSpace(name) || value == null || name.Any(char.IsControl))
                continue;

            // CDP Fetch.requestPaused can join duplicate headers (such as multiple Set-Cookie headers) with '\n'.
            if (!value.Contains('\n'))
            {
                var single = value.TrimEnd('\r');
                if (IsSafeHeaderValue(single))
                    headers.Add(new HeaderEntry(name, single));
                continue;
            }

            foreach (var rawPart in value.Split('\n'))
            {
                var part = rawPart.TrimEnd('\r');
                if (!string.IsNullOrEmpty(part) && IsSafeHeaderValue(part))
                    headers.Add(new HeaderEntry(name, part));
            }
        }
        return headers;
    }

    private static bool IsSafeHeaderValue(string value) =>
        value.All(ch => ch == '\t' || !char.IsControl(ch));

    private Task ContinueRequestAsync(string requestId) =>
        _core.CallDevToolsProtocolMethodAsync("Fetch.continueRequest", JsonSerializer.Serialize(new { requestId }, JsonOptions));

    private async Task ContinueUnmodifiedAsync(string requestId)
    {
        try
        {
            await _core.CallDevToolsProtocolMethodAsync("Fetch.continueResponse", JsonSerializer.Serialize(new { requestId }, JsonOptions));
        }
        catch
        {
            await _core.CallDevToolsProtocolMethodAsync("Fetch.continueRequest", JsonSerializer.Serialize(new { requestId }, JsonOptions));
        }
    }

    private async Task DisableAsync()
    {
        try { await _core.CallDevToolsProtocolMethodAsync("Fetch.disable", "{}"); }
        catch { }
    }

    private sealed record HeaderEntry(string Name, string Value);
}
