using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using SearchBrowser.Models;

namespace SearchBrowser.Services;

/// <summary>
/// Provides cookieless OpenSearch live suggestions and local inline URL autocompletion.
/// </summary>
public static class SearchSuggestionService
{
    private const int MaxSuggestionQueryLength = 256;
    private const int MaxSuggestionResponseBytes = 256 * 1024;
    private static readonly TimeSpan SuggestionResponseTimeout = TimeSpan.FromSeconds(2.5);

    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        UseCookies = false,
        AllowAutoRedirect = false,
        Credentials = null
    })
    {
        Timeout = TimeSpan.FromSeconds(2.5)
    };

    public static string? FindInlineUrlCompletion(string? input, IEnumerable<string> candidateUrls)
    {
        if (string.IsNullOrWhiteSpace(input))
            return null;

        var query = input.Trim();
        if (query.Length < 2 || query.Any(char.IsWhiteSpace))
            return null;

        if (query.StartsWith('>') || query.StartsWith('@') || query.StartsWith('!') ||
            query.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            query.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            query.StartsWith("search://", StringComparison.OrdinalIgnoreCase) ||
            query.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string? pathMatch = null;
        foreach (var raw in candidateUrls)
        {
            if (string.IsNullOrWhiteSpace(raw) || raw.StartsWith("search://", StringComparison.OrdinalIgnoreCase))
                continue;

            if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri))
                continue;

            var host = uri.Host;
            if (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) && host.Length > 4)
                host = host[4..];

            if (host.Length > query.Length && host.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                return host;

            if (pathMatch == null)
            {
                var path = uri.AbsolutePath?.TrimEnd('/') ?? string.Empty;
                var candidate = string.IsNullOrEmpty(path) ? host : host + path;
                if (candidate.Length > query.Length && candidate.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                    pathMatch = candidate;
            }
        }

        return pathMatch;
    }

    public static string? GetSuggestionProvider(AppSettings settings) => settings.SearchEngine?.Trim() switch
    {
        var e when string.Equals(e, "Google", StringComparison.OrdinalIgnoreCase) => "Google",
        var e when string.Equals(e, "Bing", StringComparison.OrdinalIgnoreCase) => "Bing",
        var e when string.Equals(e, "Brave", StringComparison.OrdinalIgnoreCase) => "Brave",
        var e when string.Equals(e, "DuckDuckGo", StringComparison.OrdinalIgnoreCase) => "DuckDuckGo",
        _ => null
    };

    public static bool IsLikelyNavigationInput(string query, AppSettings settings)
    {
        if (string.IsNullOrWhiteSpace(query))
            return false;

        var trimmed = query.Trim();
        if (trimmed.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
            return true;

        var resolved = SearchEngineService.ResolveInput(trimmed, settings);
        return resolved.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
               (resolved.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                !resolved.Contains("/search?", StringComparison.OrdinalIgnoreCase) &&
                !resolved.Contains("?q=", StringComparison.OrdinalIgnoreCase));
    }

    public static string? BuildSuggestionEndpoint(string query, AppSettings settings)
    {
        var encoded = Uri.EscapeDataString(query);
        return GetSuggestionProvider(settings) switch
        {
            var e when string.Equals(e, "Google", StringComparison.OrdinalIgnoreCase) =>
                $"https://suggestqueries.google.com/complete/search?client=firefox&q={encoded}",
            var e when string.Equals(e, "Bing", StringComparison.OrdinalIgnoreCase) =>
                $"https://api.bing.com/osjson.aspx?query={encoded}",
            var e when string.Equals(e, "Brave", StringComparison.OrdinalIgnoreCase) =>
                $"https://search.brave.com/api/suggest?q={encoded}",
            "DuckDuckGo" => $"https://duckduckgo.com/ac/?q={encoded}&type=list",
            _ => null
        };
    }

    public static List<string> ParseOpenSearchSuggestions(string json)
    {
        var results = new List<string>();
        if (string.IsNullOrWhiteSpace(json))
            return results;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() < 2)
                return results;

            var suggestionsArray = doc.RootElement[1];
            if (suggestionsArray.ValueKind != JsonValueKind.Array)
                return results;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in suggestionsArray.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                    continue;

                var text = item.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(text) && seen.Add(text))
                {
                    results.Add(text);
                    if (results.Count >= 6)
                        break;
                }
            }
        }
        catch
        {
            return [];
        }

        return results;
    }

    public static bool IsNoisyAuthUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return false;

        return url.Contains("two_step_verification", StringComparison.OrdinalIgnoreCase) ||
               url.Contains("encrypted_context", StringComparison.OrdinalIgnoreCase) ||
               url.Contains("auth_token", StringComparison.OrdinalIgnoreCase) ||
               url.Contains("/checkpoint/", StringComparison.OrdinalIgnoreCase) ||
               url.Contains("/challenge/", StringComparison.OrdinalIgnoreCase) ||
               url.Contains("access_token=", StringComparison.OrdinalIgnoreCase) ||
               url.Contains("id_token=", StringComparison.OrdinalIgnoreCase);
    }

    public static string GetSiteRootUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (!uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
             !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            return url;
        }

        var root = new UriBuilder(uri)
        {
            UserName = string.Empty,
            Password = string.Empty,
            Path = "/",
            Query = string.Empty,
            Fragment = string.Empty
        };
        return root.Uri.AbsoluteUri;
    }

    public static bool IsExactRootHostInput(string input, AppSettings settings)
    {
        var resolved = SearchEngineService.ResolveInput(input, settings);
        return Uri.TryCreate(resolved, UriKind.Absolute, out var uri) &&
               (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) &&
               string.IsNullOrEmpty(uri.UserInfo) &&
               string.IsNullOrEmpty(uri.Query) &&
               string.IsNullOrEmpty(uri.Fragment) &&
               uri.AbsolutePath == "/" &&
               string.Equals(uri.Authority, input, StringComparison.OrdinalIgnoreCase);
    }

    public static string? ExtractSearchQueryFromUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return null;

        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            var query = uri.Query;
            if (!string.IsNullOrEmpty(query))
            {
                var parts = query.TrimStart('?').Split('&');
                foreach (var part in parts)
                {
                    var kv = part.Split('=');
                    if (kv.Length == 2)
                    {
                        var key = kv[0];
                        if (string.Equals(key, "q", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(key, "query", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(key, "search_query", StringComparison.OrdinalIgnoreCase))
                        {
                            var decoded = Uri.UnescapeDataString(kv[1].Replace('+', ' ')).Trim();
                            if (!string.IsNullOrWhiteSpace(decoded))
                                return decoded;
                        }
                    }
                }
            }
        }

        return null;
    }

    public static string CleanDisplayUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return string.Empty;

        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            var host = uri.Host;
            if (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
                host = host[4..];
            var path = uri.AbsolutePath.TrimEnd('/');
            if (string.IsNullOrEmpty(path))
                return host;
            return $"{host}{path}";
        }

        return url;
    }

    /// <summary>
    /// Normalizes equivalent URLs (trailing slashes and tracking parameters) for omnibox deduplication.
    /// </summary>
    public static string CanonicalizeUrlForDeduplication(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return string.Empty;

        var trimmed = url.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            (!uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
             !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            return trimmed;
        }

        var scheme = uri.Scheme.ToLowerInvariant();
        var authority = uri.IsDefaultPort
            ? uri.Host.ToLowerInvariant()
            : $"{uri.Host.ToLowerInvariant()}:{uri.Port}";
        var path = uri.AbsolutePath.TrimEnd('/');
        var query = uri.Query.Length > 1
            ? UrlPrivacyService.StripTrackingQuerySegments(uri.Query, out _)
            : string.Empty;

        return $"{scheme}://{authority}{path}{query}{uri.Fragment}";
    }

    public static string CleanSuggestionTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return string.Empty;

        var trimmed = title.Trim();
        if (trimmed.StartsWith('(') && trimmed.Contains(')'))
        {
            var closeParen = trimmed.IndexOf(')');
            if (closeParen < 6 && closeParen + 1 < trimmed.Length)
            {
                var candidate = trimmed[(closeParen + 1)..].TrimStart();
                if (!string.IsNullOrWhiteSpace(candidate))
                    return candidate;
            }
        }

        return trimmed;
    }

    public static bool ShouldQueryRemoteSuggestions(string? query, AppSettings settings, bool isPrivate)
    {
        if (isPrivate || !settings.EnableSearchSuggestions || string.IsNullOrWhiteSpace(query))
            return false;

        var trimmed = query.Trim();
        return trimmed.Length >= 2 &&
               trimmed.Length <= MaxSuggestionQueryLength &&
               !IsLikelyNavigationInput(trimmed, settings) &&
               !trimmed.StartsWith('>') &&
               !trimmed.StartsWith('@') &&
               !trimmed.StartsWith('!');
    }

    public static AutofillMatch? FindBestAutofillCandidate(
        string? query,
        AppSettings settings,
        bool isPrivate,
        IEnumerable<HistoryEntry>? history,
        IEnumerable<BookmarkItem>? bookmarks,
        IEnumerable<Space>? openSpaces = null)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length < 1)
            return null;

        var q = query.Trim();
        bool hasSpace = q.Contains(' ');
        var cleanQ = q.StartsWith("www.", StringComparison.OrdinalIgnoreCase) && q.Length > 4 ? q[4..] : q;

        // A bare host must open its root, not a historical page on that host.
        if (IsExactRootHostInput(q, settings))
            return null;

        // 1. Check History first (most recently visited first)
        if (!isPrivate && history != null)
        {
            foreach (var h in history)
            {
                if (string.IsNullOrWhiteSpace(h.Url) ||
                    h.Url.StartsWith("search://", StringComparison.OrdinalIgnoreCase))
                    continue;

                bool mightMatchHost = !hasSpace && h.Url.Contains(cleanQ, StringComparison.OrdinalIgnoreCase);
                bool mightMatchSearchQuery = h.Url.IndexOf('=') >= 0;
                if (!mightMatchHost && !mightMatchSearchQuery)
                    continue;

                if (IsNoisyAuthUrl(h.Url))
                    continue;

                if (mightMatchHost)
                {
                    var host = SearchEngineService.GetDisplayHost(h.Url);
                    if (!string.IsNullOrWhiteSpace(host) &&
                        !host.Equals("New Tab", StringComparison.OrdinalIgnoreCase) &&
                        host.StartsWith(cleanQ, StringComparison.OrdinalIgnoreCase))
                    {
                        string completion = q.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "www." + host : host;
                        return new AutofillMatch(
                            completion,
                            host,
                            "Website",
                            GetSiteRootUrl(h.Url),
                            false
                        );
                    }
                }

                if (mightMatchSearchQuery)
                {
                    var pastQuery = ExtractSearchQueryFromUrl(h.Url);
                    if (!string.IsNullOrWhiteSpace(pastQuery) &&
                        pastQuery.StartsWith(q, StringComparison.OrdinalIgnoreCase) &&
                        !pastQuery.Equals(q, StringComparison.OrdinalIgnoreCase))
                    {
                        var targetSearch = SearchEngineService.BuildSearchUrl(pastQuery, settings);
                        return new AutofillMatch(
                            pastQuery,
                            pastQuery,
                            $"{settings.SearchEngine} Search",
                            targetSearch,
                            true,
                            FromHistory: true
                        );
                    }
                }
            }
        }

        // 2. Check Bookmarks
        if (!hasSpace && bookmarks != null)
        {
            foreach (var b in bookmarks)
            {
                if (string.IsNullOrWhiteSpace(b.Url))
                    continue;
                var host = SearchEngineService.GetDisplayHost(b.Url);
                if (!string.IsNullOrWhiteSpace(host) &&
                    host.StartsWith(cleanQ, StringComparison.OrdinalIgnoreCase))
                {
                    string completion = q.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "www." + host : host;
                    return new AutofillMatch(
                        completion,
                        host,
                        "Website",
                        GetSiteRootUrl(b.Url),
                        false
                    );
                }
            }
        }

        // 3. Check Open Tabs
        if (!hasSpace && openSpaces != null)
        {
            foreach (var space in openSpaces)
            {
                foreach (var tab in space.Tabs)
                {
                    if (tab.IsNewTabPage || string.IsNullOrWhiteSpace(tab.Url))
                        continue;
                    var host = SearchEngineService.GetDisplayHost(tab.Url);
                    if (!string.IsNullOrWhiteSpace(host) &&
                        host.StartsWith(cleanQ, StringComparison.OrdinalIgnoreCase))
                    {
                        string completion = q.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "www." + host : host;
                        return new AutofillMatch(
                            completion,
                            host,
                            "Website",
                            GetSiteRootUrl(tab.Url),
                            false
                        );
                    }
                }
            }
        }

        return null;
    }

    public static async Task<List<string>> FetchSuggestionsAsync(
        string query,
        AppSettings settings,
        CancellationToken ct = default,
        bool isPrivate = false)
    {
        if (!ShouldQueryRemoteSuggestions(query, settings, isPrivate))
            return [];

        var trimmed = query.Trim();
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("file://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("about:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("view-source:", StringComparison.OrdinalIgnoreCase))
        {
            return [];
        }

        try
        {
            var endpoint = BuildSuggestionEndpoint(trimmed, settings);
            if (endpoint == null || ct.IsCancellationRequested)
                return [];
            using var resp = await Http.GetAsync(endpoint, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode ||
                (resp.Content.Headers.ContentLength is long contentLength && contentLength > MaxSuggestionResponseBytes))
                return [];

            using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            readTimeout.CancelAfter(SuggestionResponseTimeout);
            await using var stream = await resp.Content.ReadAsStreamAsync(readTimeout.Token);
            var rawBytes = await BoundedStreamReader.TryReadBytesAsync(stream, MaxSuggestionResponseBytes, readTimeout.Token);
            if (rawBytes == null)
                return [];
            return ParseOpenSearchSuggestions(Encoding.UTF8.GetString(rawBytes));
        }
        catch
        {
            return [];
        }
    }
}
