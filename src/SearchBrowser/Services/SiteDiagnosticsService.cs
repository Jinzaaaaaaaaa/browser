using System.IO;
using System.Text;
using System.Text.Json;
using SearchBrowser.Models;

namespace SearchBrowser.Services;

/// <summary>
/// Writes opt-in, local-only site diagnostics without storing URLs or authentication data.
/// </summary>
public sealed class SiteDiagnosticsService
{
    private const long MaxFileBytes = 2 * 1024 * 1024;
    private const int MaxPayloadLength = 32 * 1024;
    private const int MaxRecentEntries = 200;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly string[] KnownNetworkErrorCodes =
    [
        "ERR_ABORTED",
        "ERR_BLOCKED_BY_CLIENT",
        "ERR_BLOCKED_BY_RESPONSE",
        "ERR_CERT_AUTHORITY_INVALID",
        "ERR_CERT_COMMON_NAME_INVALID",
        "ERR_CERT_DATE_INVALID",
        "ERR_CONNECTION_CLOSED",
        "ERR_CONNECTION_REFUSED",
        "ERR_CONNECTION_RESET",
        "ERR_CONNECTION_TIMED_OUT",
        "ERR_FAILED",
        "ERR_HTTP2_PROTOCOL_ERROR",
        "ERR_INTERNET_DISCONNECTED",
        "ERR_NAME_NOT_RESOLVED",
        "ERR_NETWORK_CHANGED",
        "ERR_TIMED_OUT",
        "ERR_TUNNEL_CONNECTION_FAILED",
        "ERR_UNKNOWN_URL_SCHEME"
    ];

    private static readonly HashSet<string> KnownConsoleExceptionClasses = new(StringComparer.Ordinal)
    {
        "Error",
        "TypeError",
        "ReferenceError",
        "SyntaxError",
        "RangeError",
        "URIError",
        "EvalError",
        "DOMException",
        "NetworkError",
        "SecurityError"
    };

    private readonly string _path;
    private readonly Func<bool> _isEnabled;
    private readonly object _writeLock = new();
    private readonly object _memoryLock = new();
    private readonly Queue<DiagnosticSummaryEntry> _recentEntries = new();

    public SiteDiagnosticsService(string path, Func<bool> isEnabled)
    {
        _path = path;
        _isEnabled = isEnabled;
    }

    public void RecordBlockedRequest(
        string? pageHost,
        string? requestUri,
        string resourceType,
        string source,
        SiteShieldMode? shieldMode = null)
    {
        Write(new DiagnosticEntry(
            DateTimeOffset.UtcNow,
            "blocked-request",
            SafeHost(pageHost),
            SafeHost(requestUri),
            SafeLabel(resourceType, 40),
            SafeLabel(source, 80),
            null,
            null,
            null,
            null,
            null,
            shieldMode?.ToString()));
    }

    public void RecordAllowedRequest(
        string? pageHost,
        string? requestUri,
        string resourceType,
        string reason,
        SiteShieldMode? shieldMode = null)
    {
        Write(new DiagnosticEntry(
            DateTimeOffset.UtcNow,
            "allowed-request",
            SafeHost(pageHost),
            SafeHost(requestUri),
            SafeLabel(resourceType, 40),
            SafeLabel(reason, 80),
            null,
            null,
            null,
            null,
            null,
            shieldMode?.ToString()));
    }

    public void RecordCompatibilityException(
        string? pageHost,
        string? requestUri,
        string resourceType,
        string ruleId,
        CompatibilityCategory category,
        SiteShieldMode shieldMode)
    {
        Write(new DiagnosticEntry(
            DateTimeOffset.UtcNow,
            "compatibility-exception",
            SafeHost(pageHost),
            SafeHost(requestUri),
            SafeLabel(resourceType, 40),
            SafeLabel(ruleId, 80),
            null,
            SafeLabel(category.ToString(), 32),
            null,
            null,
            null,
            shieldMode.ToString()));
    }

    public void RecordRecoverySignal(
        string? pageHost,
        string signalCategory,
        SiteShieldMode currentMode,
        SiteShieldMode recommendedMode)
    {
        Write(new DiagnosticEntry(
            DateTimeOffset.UtcNow,
            "shield-recovery",
            SafeHost(pageHost),
            null,
            null,
            SafeLabel(recommendedMode.ToString(), 32),
            null,
            SafeLabel(signalCategory, 64),
            null,
            null,
            null,
            currentMode.ToString()));
    }

    public IReadOnlyList<DiagnosticSummaryEntry> GetRecentEntries(string? pageHost = null, int maxCount = 30)
    {
        var hostFilter = SafeHost(pageHost);
        lock (_memoryLock)
        {
            IEnumerable<DiagnosticSummaryEntry> query = _recentEntries;
            if (!string.IsNullOrEmpty(hostFilter))
                query = query.Where(e => string.Equals(e.PageHost, hostFilter, StringComparison.OrdinalIgnoreCase));

            return query.Reverse().Take(Math.Clamp(maxCount, 1, MaxRecentEntries)).ToList();
        }
    }

    public void RecordPopup(string? pageHost, string? targetUri)
    {
        Write(new DiagnosticEntry(
            DateTimeOffset.UtcNow,
            "popup-opened-in-tab",
            SafeHost(pageHost),
            SafeHost(targetUri),
            null,
            null,
            null,
            null,
            null,
            null,
            null));
    }

    public void RecordNavigationFailure(string? pageHost, string errorStatus)
    {
        Write(new DiagnosticEntry(
            DateTimeOffset.UtcNow,
            "navigation-failed",
            SafeHost(pageHost),
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            SafeLabel(errorStatus, 80)));
    }

    public void RecordHttpFailure(string? pageHost, string? requestUri, string resourceType, int statusCode)
    {
        if (statusCode < 400)
            return;

        Write(new DiagnosticEntry(
            DateTimeOffset.UtcNow,
            "http-failure",
            SafeHost(pageHost),
            SafeHost(requestUri),
            SafeLabel(resourceType, 40),
            null,
            null,
            null,
            null,
            statusCode,
            null));
    }

    public void RecordConsoleProtocolEvent(string? pageHost, string? parameterObjectAsJson)
    {
        if (string.IsNullOrWhiteSpace(parameterObjectAsJson) || parameterObjectAsJson.Length > MaxPayloadLength)
            return;

        try
        {
            using var document = JsonDocument.Parse(parameterObjectAsJson, new JsonDocumentOptions { MaxDepth = 8 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("type", out var typeElement) ||
                typeElement.ValueKind != JsonValueKind.String)
                return;

            var level = typeElement.GetString();
            if (level is not ("warning" or "error"))
                return;

            var messageParts = new List<string>();
            string? exceptionClass = null;
            if (root.TryGetProperty("args", out var args) && args.ValueKind == JsonValueKind.Array)
            {
                foreach (var arg in args.EnumerateArray().Take(4))
                {
                    if (arg.ValueKind != JsonValueKind.Object)
                        continue;

                    if (arg.TryGetProperty("className", out var className) &&
                        className.ValueKind == JsonValueKind.String &&
                        KnownConsoleExceptionClasses.Contains(className.GetString() ?? string.Empty))
                    {
                        exceptionClass = className.GetString();
                    }

                    if (arg.TryGetProperty("type", out var argType) &&
                        argType.ValueKind == JsonValueKind.String &&
                        string.Equals(argType.GetString(), "string", StringComparison.Ordinal) &&
                        arg.TryGetProperty("value", out var value) &&
                        value.ValueKind == JsonValueKind.String)
                    {
                        var text = value.GetString();
                        if (!string.IsNullOrWhiteSpace(text))
                            messageParts.Add(text.Length > 500 ? text[..500] : text);
                    }
                }
            }

            int? lineNumber = null;
            if (root.TryGetProperty("stackTrace", out var stackTrace) &&
                stackTrace.ValueKind == JsonValueKind.Object &&
                stackTrace.TryGetProperty("callFrames", out var frames) &&
                frames.ValueKind == JsonValueKind.Array &&
                frames.GetArrayLength() > 0 &&
                frames[0].ValueKind == JsonValueKind.Object &&
                frames[0].TryGetProperty("lineNumber", out var lineElement) &&
                lineElement.TryGetInt32(out var parsedLine) && parsedLine >= 0 && parsedLine < 10_000_000)
            {
                lineNumber = parsedLine + 1;
            }

            var category = exceptionClass is null
                ? ClassifyConsoleMessage(string.Join(" ", messageParts))
                : $"exception:{exceptionClass}";

            Write(new DiagnosticEntry(
                DateTimeOffset.UtcNow,
                "console",
                SafeHost(pageHost),
                null,
                null,
                null,
                SafeLabel(level, 16),
                category,
                lineNumber,
                null,
                null));
        }
        catch (JsonException)
        {
            // Ignore malformed or unexpected DevTools payloads.
        }
    }

    private void Write(DiagnosticEntry entry)
    {
        lock (_memoryLock)
        {
            if (_recentEntries.Count >= MaxRecentEntries)
                _recentEntries.Dequeue();
            _recentEntries.Enqueue(new DiagnosticSummaryEntry(
                entry.TimestampUtc,
                entry.Event,
                entry.PageHost,
                entry.RequestHost,
                entry.ResourceType,
                entry.Source,
                entry.Category,
                entry.ShieldMode,
                entry.StatusCode,
                entry.Error));
        }

        if (!_isEnabled())
            return;

        try
        {
            var line = JsonSerializer.Serialize(entry, JsonOptions) + Environment.NewLine;
            var lineBytes = Encoding.UTF8.GetByteCount(line);
            lock (_writeLock)
            {
                var currentBytes = File.Exists(_path) ? new FileInfo(_path).Length : 0;
                if (currentBytes + lineBytes > MaxFileBytes)
                    return;

                File.AppendAllText(_path, line, Encoding.UTF8);
            }
        }
        catch
        {
            // Diagnostics must not affect browsing.
        }
    }

    private static string? SafeHost(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        if (Uri.TryCreate(value, UriKind.Absolute, out var uri))
            value = uri.Host;

        var host = value.Trim().TrimEnd('.').ToLowerInvariant();
        if (host.Length is 0 or > 253 ||
            host.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not '.' and not '-' and not ':' and not '[' and not ']'))
            return null;

        return host;
    }

    private static string? SafeLabel(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var label = new string(value.Where(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.' or ':').ToArray());
        return label.Length > maxLength ? label[..maxLength] : label;
    }

    private static string ClassifyConsoleMessage(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "other";

        foreach (var code in KnownNetworkErrorCodes)
        {
            if (value.Contains(code, StringComparison.OrdinalIgnoreCase))
                return $"net:{code}";
        }

        if (value.Contains("cors", StringComparison.OrdinalIgnoreCase))
            return "cors";
        if (value.Contains("content security policy", StringComparison.OrdinalIgnoreCase))
            return "csp-blocked";
        if (value.Contains("mixed content", StringComparison.OrdinalIgnoreCase))
            return "mixed-content";
        if (value.Contains("blocked", StringComparison.OrdinalIgnoreCase))
            return "blocked";
        if (value.Contains("refused", StringComparison.OrdinalIgnoreCase))
            return "refused";
        if (value.Contains("failed to load", StringComparison.OrdinalIgnoreCase))
            return "failed-to-load";
        if (value.Contains("certificate", StringComparison.OrdinalIgnoreCase))
            return "certificate";
        if (value.Contains("websocket", StringComparison.OrdinalIgnoreCase))
            return "websocket";

        return "other";
    }

    public sealed record DiagnosticSummaryEntry(
        DateTimeOffset TimestampUtc,
        string Event,
        string? PageHost,
        string? RequestHost,
        string? ResourceType,
        string? Source,
        string? Category,
        string? ShieldMode,
        int? StatusCode,
        string? Error);

    private sealed record DiagnosticEntry(
        DateTimeOffset TimestampUtc,
        string Event,
        string? PageHost,
        string? RequestHost,
        string? ResourceType,
        string? Source,
        string? Level,
        string? Category,
        int? LineNumber,
        int? StatusCode,
        string? Error,
        string? ShieldMode = null);
}
