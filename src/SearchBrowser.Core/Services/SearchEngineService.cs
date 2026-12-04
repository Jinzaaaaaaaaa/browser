using System.Net;
using System.Text.RegularExpressions;
using SearchBrowser.Models;

namespace SearchBrowser.Services;

/// <summary>
/// Resolves omnibox / command-bar input to either a canonical URL or a configured search query URL.
/// </summary>
public static partial class SearchEngineService
{
    public static readonly IReadOnlyDictionary<string, string> Engines = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["Google"] = "https://www.google.com/search?q={query}",
        ["DuckDuckGo"] = "https://duckduckgo.com/?q={query}",
        ["Bing"] = "https://www.bing.com/search?q={query}",
        ["Brave"] = "https://search.brave.com/search?q={query}",
        ["Kagi"] = "https://kagi.com/search?q={query}"
    };

    public static List<SiteSearchBang> CreateDefaultBangs() =>
    [
        new() { Keyword = "g", Name = "Google", UrlTemplate = "https://www.google.com/search?q={query}" },
        new() { Keyword = "ddg", Name = "DuckDuckGo", UrlTemplate = "https://duckduckgo.com/?q={query}" },
        new() { Keyword = "yt", Name = "YouTube", UrlTemplate = "https://www.youtube.com/results?search_query={query}" },
        new() { Keyword = "gh", Name = "GitHub", UrlTemplate = "https://github.com/search?q={query}" },
        new() { Keyword = "w", Name = "Wikipedia", UrlTemplate = "https://en.wikipedia.org/wiki/Special:Search?search={query}" },
        new() { Keyword = "r", Name = "Reddit", UrlTemplate = "https://www.reddit.com/search/?q={query}" },
        new() { Keyword = "so", Name = "Stack Overflow", UrlTemplate = "https://stackoverflow.com/search?q={query}" },
        new() { Keyword = "mdn", Name = "MDN Web Docs", UrlTemplate = "https://developer.mozilla.org/en-US/search?q={query}" },
        new() { Keyword = "npm", Name = "npm", UrlTemplate = "https://www.npmjs.com/search?q={query}" },
        new() { Keyword = "amz", Name = "Amazon", UrlTemplate = "https://www.amazon.com/s?k={query}" }
    ];

    public static bool TryMatchBang(
        string? rawInput,
        AppSettings settings,
        out SiteSearchBang? bang,
        out string query)
    {
        bang = null;
        query = string.Empty;

        if (string.IsNullOrWhiteSpace(rawInput))
            return false;

        var trimmed = rawInput.Trim();
        if (trimmed.Length < 2 || (trimmed[0] != '@' && trimmed[0] != '!'))
            return false;

        int spaceIdx = trimmed.IndexOfAny([' ', '\t']);
        var keyword = spaceIdx > 0 ? trimmed[1..spaceIdx] : trimmed[1..];
        if (string.IsNullOrWhiteSpace(keyword))
            return false;

        query = spaceIdx > 0 ? trimmed[(spaceIdx + 1)..].Trim() : string.Empty;

        var bangs = settings.SiteSearchBangs is { Count: > 0 }
            ? settings.SiteSearchBangs
            : CreateDefaultBangs();

        bang = bangs.FirstOrDefault(b =>
            string.Equals(b.Keyword, keyword, StringComparison.OrdinalIgnoreCase));

        return bang != null;
    }

    public static string ResolveInput(string? rawInput, AppSettings settings)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
            return settings.DefaultNewTabUrl;

        var trimmed = rawInput.Trim();

        // Site-search bangs (@gh query, !yt query, or bare @gh)
        if (TryMatchBang(trimmed, settings, out var bang, out var bangQuery) && bang != null)
        {
            if (string.IsNullOrEmpty(bangQuery))
            {
                if (Uri.TryCreate(bang.UrlTemplate.Replace("{query}", "test", StringComparison.OrdinalIgnoreCase), UriKind.Absolute, out var homeUri))
                    return $"{homeUri.Scheme}://{homeUri.Authority}/";
            }

            var encodedBang = Uri.EscapeDataString(bangQuery);
            return bang.UrlTemplate.Contains("{query}", StringComparison.OrdinalIgnoreCase)
                ? bang.UrlTemplate.Replace("{query}", encodedBang, StringComparison.OrdinalIgnoreCase)
                : bang.UrlTemplate + encodedBang;
        }

        // Preserve explicit internal or standard URL schemes
        if (trimmed.StartsWith("search://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("file://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("about:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("view-source:", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }

        // Local Windows filesystem path (e.g. C:\foo\bar.html)
        if (trimmed.Length >= 3 && char.IsLetter(trimmed[0]) && trimmed[1] == ':' && (trimmed[2] == '\\' || trimmed[2] == '/'))
        {
            try
            {
                return new Uri(trimmed).AbsoluteUri;
            }
            catch
            {
                // Fall through to search
            }
        }

        // URL heuristics only when there are no spaces
        if (!trimmed.Any(char.IsWhiteSpace))
        {
            // localhost or localhost:port or localhost/path
            if (trimmed.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("localhost:", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("localhost/", StringComparison.OrdinalIgnoreCase))
            {
                return $"http://{trimmed}";
            }

            var hostPart = ExtractHostCandidate(trimmed);
            if (!string.IsNullOrEmpty(hostPart))
            {
                // IPv4 address (with optional port)
                if (IPAddress.TryParse(hostPart, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                {
                    return $"http://{trimmed}";
                }

                // Domain-like string containing a dot and plausible TLD (e.g., github.com, docs.rs, example.co.uk)
                if (DomainHostRegex().IsMatch(hostPart))
                {
                    return $"https://{trimmed}";
                }
            }
        }

        return BuildSearchUrl(trimmed, settings);
    }

    public static string BuildSearchUrl(string query, AppSettings settings)
    {
        var encoded = Uri.EscapeDataString(query);
        string template;

        if (string.Equals(settings.SearchEngine, "Custom", StringComparison.OrdinalIgnoreCase))
        {
            template = string.IsNullOrWhiteSpace(settings.CustomSearchUrlTemplate)
                ? Engines["Google"]
                : settings.CustomSearchUrlTemplate;
        }
        else if (!Engines.TryGetValue(settings.SearchEngine, out template!))
        {
            template = Engines["Google"];
        }

        if (template.Contains("{query}", StringComparison.OrdinalIgnoreCase))
        {
            return template.Replace("{query}", encoded, StringComparison.OrdinalIgnoreCase);
        }

        return template + encoded;
    }

    public static string GetDisplayHost(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Equals("search://newtab", StringComparison.OrdinalIgnoreCase))
            return "New Tab";

        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme.Equals("file", StringComparison.OrdinalIgnoreCase))
                return System.IO.Path.GetFileName(uri.LocalPath);

            var host = uri.Host;
            if (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) && host.Length > 4)
                host = host[4..];

            return string.IsNullOrEmpty(host) ? url : host;
        }

        return url;
    }

    public static string GetMonogram(string? title, string? url)
    {
        if (!string.IsNullOrWhiteSpace(url) && !url.Equals("search://newtab", StringComparison.OrdinalIgnoreCase))
        {
            var host = GetDisplayHost(url);
            foreach (var ch in host)
            {
                if (char.IsLetterOrDigit(ch))
                    return char.ToUpperInvariant(ch).ToString();
            }
        }

        if (!string.IsNullOrWhiteSpace(title))
        {
            foreach (var ch in title)
            {
                if (char.IsLetterOrDigit(ch))
                    return char.ToUpperInvariant(ch).ToString();
            }
        }

        return "X";
    }

    public static string GetDisplayName(string? engineName)
    {
        if (string.IsNullOrWhiteSpace(engineName))
            return "DuckDuckGo";
        if (string.Equals(engineName, "Brave", StringComparison.OrdinalIgnoreCase))
            return "Brave Search";
        return engineName.Trim();
    }

    private static string ExtractHostCandidate(string input)
    {
        var slashIdx = input.IndexOfAny(['/', '?', '#']);
        var authority = slashIdx >= 0 ? input[..slashIdx] : input;
        var colonIdx = authority.LastIndexOf(':');
        if (colonIdx > 0)
        {
            var portStr = authority[(colonIdx + 1)..];
            if (int.TryParse(portStr, out int port) && port is >= 1 and <= 65535)
                return authority[..colonIdx];
            return string.Empty;
        }
        return authority;
    }

    [GeneratedRegex(@"^(?:[a-zA-Z0-9-]+\.)+[a-zA-Z]{2,24}$", RegexOptions.Compiled)]
    private static partial Regex DomainHostRegex();
}
