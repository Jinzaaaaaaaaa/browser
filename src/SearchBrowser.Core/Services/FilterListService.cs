using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using SearchBrowser.Models;

namespace SearchBrowser.Services;

[Flags]
public enum FilterResourceType
{
    None = 0,
    Script = 1 << 0,
    Image = 1 << 1,
    Stylesheet = 1 << 2,
    XmlHttpRequest = 1 << 3,
    Subdocument = 1 << 4,
    Media = 1 << 5,
    Font = 1 << 6,
    Ping = 1 << 7,
    WebSocket = 1 << 8,
    Other = 1 << 9,
    Fetch = 1 << 10,
    Document = 1 << 11,
    All = Script | Image | Stylesheet | XmlHttpRequest | Subdocument | Media | Font | Ping | WebSocket | Other | Fetch | Document
}

public sealed record ScopedNetworkRule(
    string Domain,
    bool ThirdPartyOnly,
    bool FirstPartyOnly,
    FilterResourceType IncludeTypes,
    FilterResourceType ExcludeTypes,
    string[] IncludePageDomains,
    string[] ExcludePageDomains,
    bool IsException);

public sealed record DomainPathRule(
    string Domain,
    string PathPrefix,
    bool ThirdPartyOnly,
    bool FirstPartyOnly,
    FilterResourceType IncludeTypes,
    FilterResourceType ExcludeTypes,
    string[] IncludePageDomains,
    string[] ExcludePageDomains,
    bool IsException);

/// <summary>
/// Thread-safe compiled filter snapshot parsed from Adblock Plus / uBlock / hosts filter lists.
/// </summary>
public sealed class CompiledFilterRules
{
    public HashSet<string> BlockedDomains { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> ThirdPartyBlockedDomains { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> ExceptionDomains { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<ScopedNetworkRule>> ScopedDomainRules { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<DomainPathRule>> DomainPathRules { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> ThirdPartyPathPatterns { get; } = [];
    public Dictionary<string, List<string>> HostCosmeticSelectors { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> GlobalCosmeticSelectors { get; } = [];

    public int TotalRuleCount =>
        BlockedDomains.Count +
        ThirdPartyBlockedDomains.Count +
        ExceptionDomains.Count +
        ScopedDomainRules.Sum(kv => kv.Value.Count) +
        DomainPathRules.Sum(kv => kv.Value.Count) +
        ThirdPartyPathPatterns.Count +
        HostCosmeticSelectors.Sum(kv => kv.Value.Count) +
        GlobalCosmeticSelectors.Count;
}

/// <summary>
/// Downloads, caches, and compiles EasyList, EasyPrivacy, and custom ABP filter subscriptions.
/// </summary>
public sealed class FilterListService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly string[] UnsupportedCosmeticSelectorMarkers =
    [
        ":-abp-",
        ":has-text",
        ":upward",
        ":xpath",
        ":matches-css",
        ":matches-path",
        ":style(",
        ":remove(",
        ":min-text-length",
        ":watch-attr",
        "+js("
    ];
    private static readonly string BundledResourcesPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AdBlock", "resources.json");
    private const string BraveResourcesUrl = "https://raw.githubusercontent.com/brave/adblock-rust/master/data/brave/brave-resources.json";
    private const int MaximumResourcePackBytes = 64 * 1024 * 1024;
    private const int MaximumResourceCount = 4096;
    private readonly StorageService _storage;
    private readonly ReaderWriterLockSlim _nativeEngineLock = new();
    private volatile CompiledFilterRules _compiled = new();
    private NativeAdBlockEngine? _nativeEngine;

    public CompiledFilterRules Compiled => _compiled;

    internal bool IsNativeEngineAvailable
    {
        get
        {
            _nativeEngineLock.EnterReadLock();
            try { return _nativeEngine != null; }
            finally { _nativeEngineLock.ExitReadLock(); }
        }
    }

    public FilterListService(StorageService storage)
    {
        _storage = storage;
    }

    internal bool TryCheckNetworkRequest(
        string requestUri,
        string sourceUrl,
        FilterResourceType resourceType,
        string requestMethod,
        out NativeNetworkMatch match)
    {
        _nativeEngineLock.EnterReadLock();
        try
        {
            if (_nativeEngine == null)
            {
                match = new NativeNetworkMatch(false, false, false, null, null, null);
                return false;
            }

            match = _nativeEngine.Check(requestUri, sourceUrl, resourceType, requestMethod);
            return true;
        }
        finally
        {
            _nativeEngineLock.ExitReadLock();
        }
    }

    internal NativeCosmeticResources? GetCosmeticResources(
        string url,
        IReadOnlyCollection<string>? classes = null,
        IReadOnlyCollection<string>? ids = null)
    {
        _nativeEngineLock.EnterReadLock();
        try
        {
            return _nativeEngine?.GetCosmetics(url, classes, ids);
        }
        finally
        {
            _nativeEngineLock.ExitReadLock();
        }
    }

    public static List<FilterListSubscription> CreateDefaultSubscriptions() =>
    [
        new()
        {
            Id = "easylist",
            Name = "EasyList",
            Url = "https://easylist.to/easylist/easylist.txt",
            FileName = "easylist.txt",
            Enabled = true
        },
        new()
        {
            Id = "easyprivacy",
            Name = "EasyPrivacy",
            Url = "https://easylist.to/easylist/easyprivacy.txt",
            FileName = "easyprivacy.txt",
            Enabled = true
        },
        new()
        {
            Id = "peterlowe",
            Name = "Peter Lowe's Ad & Tracking List",
            Url = "https://pgl.yoyo.org/adservers/serverlist.php?hostformat=adblockplus&showintro=0&mimetype=plaintext",
            FileName = "peterlowe.txt",
            Enabled = true
        },
        new()
        {
            Id = "fanboy-cookie",
            Name = "EasyList Cookie List",
            Url = "https://secure.fanboy.co.nz/fanboy-cookiemonster_ubo.txt",
            FileName = "fanboy-cookie.txt",
            Enabled = false
        },
        new()
        {
            Id = "fanboy-annoyance",
            Name = "Fanboy's Annoyances List",
            Url = "https://secure.fanboy.co.nz/fanboy-annoyance.txt",
            FileName = "fanboy-annoyance.txt",
            Enabled = false
        },
        new()
        {
            Id = "ublock-filters",
            Name = "uBlock Filters – Ads",
            Url = "https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/filters/filters.txt",
            FileName = "ublock-filters.txt",
            Enabled = true
        },
        new()
        {
            Id = "ublock-privacy",
            Name = "uBlock Filters – Privacy",
            Url = "https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/filters/privacy.txt",
            FileName = "ublock-privacy.txt",
            Enabled = true
        },
        new()
        {
            Id = "ublock-quick-fixes",
            Name = "uBlock Filters – Quick Fixes",
            Url = "https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/filters/quick-fixes.txt",
            FileName = "ublock-quick-fixes.txt",
            Enabled = true
        },
        new()
        {
            Id = "ublock-unbreak",
            Name = "uBlock Filters – Unbreak",
            Url = "https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/filters/unbreak.txt",
            FileName = "ublock-unbreak.txt",
            Enabled = true
        },
        new()
        {
            Id = "ublock-badware",
            Name = "uBlock Filters – Badware Risks",
            Url = "https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/filters/badware.txt",
            FileName = "ublock-badware.txt",
            Enabled = true
        },
        new()
        {
            Id = "ublock-resource-abuse",
            Name = "uBlock Filters – Resource Abuse",
            Url = "https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/filters/resource-abuse.txt",
            FileName = "ublock-resource-abuse.txt",
            Enabled = true
        },
        new()
        {
            Id = "brave-unbreak",
            Name = "Brave Unbreak",
            Url = "https://raw.githubusercontent.com/brave/adblock-lists/master/brave-unbreak.txt",
            FileName = "brave-unbreak.txt",
            Enabled = true
        },
        new()
        {
            Id = "brave-specific",
            Name = "Brave Specific",
            Url = "https://raw.githubusercontent.com/brave/adblock-lists/master/brave-lists/brave-specific.txt",
            FileName = "brave-specific.txt",
            Enabled = true
        },
        new()
        {
            Id = "brave-social",
            Name = "Brave Social",
            Url = "https://raw.githubusercontent.com/brave/adblock-lists/master/brave-lists/brave-social.txt",
            FileName = "brave-social.txt",
            Enabled = true
        },
        new()
        {
            Id = "brave-sugarcoat",
            Name = "Brave SugarCoat",
            Url = "https://raw.githubusercontent.com/brave/adblock-lists/master/brave-lists/brave-sugarcoat.txt",
            FileName = "brave-sugarcoat.txt",
            Enabled = true
        },
        new()
        {
            Id = "brave-firstparty",
            Name = "Brave First-Party Filters",
            Url = "https://raw.githubusercontent.com/brave/adblock-lists/master/brave-lists/brave-firstparty.txt",
            FileName = "brave-firstparty.txt",
            Enabled = true
        },
        new()
        {
            Id = "brave-firstparty-regional",
            Name = "Brave First-Party Regional Filters",
            Url = "https://raw.githubusercontent.com/brave/adblock-lists/master/brave-lists/brave-firstparty-regional.txt",
            FileName = "brave-firstparty-regional.txt",
            Enabled = true
        },
        new()
        {
            Id = "urlhaus",
            Name = "URLhaus Malicious URL Blocklist",
            Url = "https://malware-filter.gitlab.io/malware-filter/urlhaus-filter-agh-online.txt",
            FileName = "urlhaus.txt",
            Enabled = true
        }
    ];

    public Task LoadCachedListsAsync(AppSettings settings)
    {
        return Task.Run(() =>
        {
            var next = new CompiledFilterRules();
            var nativeFilterLists = new List<NativeFilterList>();
            foreach (var sub in settings.FilterListSubscriptions.Where(s => s.Enabled))
            {
                var path = GetListPath(sub);
                if (!File.Exists(path))
                    continue;

                try
                {
                    var text = FilterListConditionalPreprocessor.Process(File.ReadAllText(path));
                    nativeFilterLists.Add(new NativeFilterList(text, GetTrustedPermissions(sub)));
                    var perListCount = ParseFilterList(text, next);
                    sub.RuleCount = perListCount;
                }
                catch (Exception ex)
                {
                    _storage.LogError($"LoadFilterList({sub.Name})", ex);
                }
            }

            NativeAdBlockEngine? nextNativeEngine = null;
            if (nativeFilterLists.Count > 0)
            {
                try
                {
                    nextNativeEngine = NativeAdBlockEngine.Create(nativeFilterLists, LoadBundledResources());
                }
                catch (Exception ex)
                {
                    _storage.LogError("BuildNativeAdBlockEngine", ex);
                }
            }

            NativeAdBlockEngine? previousNativeEngine;
            _nativeEngineLock.EnterWriteLock();
            try
            {
                previousNativeEngine = _nativeEngine;
                _nativeEngine = nextNativeEngine;
                _compiled = next;
            }
            finally
            {
                _nativeEngineLock.ExitWriteLock();
            }
            previousNativeEngine?.Dispose();
        });
    }

    private string LoadBundledResources()
    {
        string bundled;
        try
        {
            bundled = PlatformSecurityDefaults.ReadBundledAsset?.Invoke("AdBlock/resources.json")
                ?? (File.Exists(BundledResourcesPath)
                    ? File.ReadAllText(BundledResourcesPath)
                    : "[]");
        }
        catch
        {
            bundled = "[]";
        }

        var latestPath = Path.Combine(_storage.FilterListsDirectory, "brave-resources.json");
        try
        {
            return File.Exists(latestPath)
                ? MergeResourcePacks(bundled, File.ReadAllText(latestPath))
                : bundled;
        }
        catch (Exception ex)
        {
            _storage.LogError("LoadBraveAdBlockResources", ex);
            return bundled;
        }
    }

    private static string MergeResourcePacks(string bundledJson, string latestJson)
    {
        var resources = ParseResourcePack(bundledJson);
        foreach (var (name, json) in ParseResourcePack(latestJson))
            resources[name] = json;

        var merged = new StringBuilder("[");
        bool first = true;
        foreach (var resource in resources.Values)
        {
            if (!first)
                merged.Append(',');
            merged.Append(resource);
            first = false;
        }
        var result = merged.Append(']').ToString();
        if (Encoding.UTF8.GetByteCount(result) > MaximumResourcePackBytes)
            throw new InvalidDataException("Merged ad-block resource pack exceeds the size limit.");
        return result;
    }

    private static Dictionary<string, string> ParseResourcePack(string json)
    {
        if (Encoding.UTF8.GetByteCount(json) > MaximumResourcePackBytes)
            throw new InvalidDataException("Ad-block resource pack exceeds the size limit.");

        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array ||
            document.RootElement.GetArrayLength() > MaximumResourceCount)
        {
            throw new InvalidDataException("Ad-block resource pack has an invalid root or item count.");
        }

        var resources = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in document.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty("name", out var nameValue) || nameValue.ValueKind != JsonValueKind.String ||
                !item.TryGetProperty("kind", out var kindValue) ||
                !item.TryGetProperty("content", out var contentValue) || contentValue.ValueKind != JsonValueKind.String)
            {
                throw new InvalidDataException("Ad-block resource pack contains an invalid item.");
            }

            var name = nameValue.GetString();
            bool validKind = kindValue.ValueKind == JsonValueKind.Object &&
                             kindValue.TryGetProperty("mime", out var mimeValue) && mimeValue.ValueKind == JsonValueKind.String &&
                             !string.IsNullOrWhiteSpace(mimeValue.GetString()) ||
                             (kindValue.ValueKind == JsonValueKind.String &&
                              string.Equals(kindValue.GetString(), "template", StringComparison.Ordinal));
            bool validAliases = !item.TryGetProperty("aliases", out var aliasesValue) ||
                                (aliasesValue.ValueKind == JsonValueKind.Array &&
                                 aliasesValue.EnumerateArray().All(alias => alias.ValueKind == JsonValueKind.String));
            if (string.IsNullOrWhiteSpace(name) || name.Length > 2048 || name.Any(char.IsControl) ||
                !validKind || !validAliases || !resources.TryAdd(name, item.GetRawText()))
            {
                throw new InvalidDataException("Ad-block resource pack contains an invalid or duplicate resource.");
            }
        }

        return resources;
    }

    private string GetBraveResourcesPath() => Path.Combine(_storage.FilterListsDirectory, "brave-resources.json");

    private bool AreBraveResourcesStale(DateTime nowUtc)
    {
        var path = GetBraveResourcesPath();
        return !File.Exists(path) || (nowUtc - File.GetLastWriteTimeUtc(path)) > TimeSpan.FromDays(7);
    }

    private async Task<(bool Success, string? Error)> DownloadBraveResourcesAsync(
        bool force,
        DateTime nowUtc,
        IProgress<string>? progress)
    {
        if (!force && !AreBraveResourcesStale(nowUtc))
            return (false, null);

        progress?.Report("Updating Brave ad-block resources...");
        string? temporaryPath = null;
        try
        {
            var content = await DownloadBraveResourcePackAsync();
            _ = ParseResourcePack(content);

            var path = GetBraveResourcesPath();
            temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
            await File.WriteAllTextAsync(temporaryPath, content, Encoding.UTF8);
            File.Move(temporaryPath, path, overwrite: true);
            return (true, null);
        }
        catch (Exception ex)
        {
            _storage.LogError("UpdateBraveAdBlockResources", ex);
            return (false, $"Brave ad-block resources: {ex.Message}");
        }
        finally
        {
            if (temporaryPath != null && File.Exists(temporaryPath))
            {
                try { File.Delete(temporaryPath); } catch { }
            }
        }
    }

    private static async Task<string> DownloadBraveResourcePackAsync()
    {
        using var response = await Http.GetAsync(BraveResourcesUrl, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MaximumResourcePackBytes)
            throw new InvalidDataException("Brave ad-block resource pack exceeds the size limit.");

        await using var stream = await response.Content.ReadAsStreamAsync();
        var content = await BoundedStreamReader.ReadBytesOrThrowAsync(
            stream,
            MaximumResourcePackBytes,
            "Brave ad-block resource pack exceeds the size limit.");

        return Encoding.UTF8.GetString(content);
    }

    private static byte GetTrustedPermissions(FilterListSubscription subscription)
    {
        if (subscription.Id.StartsWith("ublock-", StringComparison.OrdinalIgnoreCase) ||
            subscription.Id.StartsWith("brave-", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(subscription.Id, "easylist", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(subscription.Id, "easyprivacy", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(subscription.Id, "peterlowe", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(subscription.Id, "fanboy-cookie", StringComparison.OrdinalIgnoreCase))
        {
            var official = CreateDefaultSubscriptions().FirstOrDefault(defaultList =>
                string.Equals(defaultList.Id, subscription.Id, StringComparison.OrdinalIgnoreCase));
            if (official != null && Uri.TryCreate(subscription.Url, UriKind.Absolute, out var configured) &&
                Uri.TryCreate(official.Url, UriKind.Absolute, out var canonical) &&
                (string.Equals(configured.AbsoluteUri, canonical.AbsoluteUri, StringComparison.OrdinalIgnoreCase) ||
                 (string.Equals(subscription.Id, "fanboy-cookie", StringComparison.OrdinalIgnoreCase) &&
                  string.Equals(configured.AbsoluteUri, "https://secure.fanboy.co.nz/fanboy-cookiemonster.txt", StringComparison.OrdinalIgnoreCase))))
            {
                return 1;
            }
        }

        return 0;
    }

    public async Task<(int UpdatedCount, List<string> Errors)> UpdateSubscriptionsAsync(
        AppSettings settings,
        IProgress<string>? progress = null)
    {
        int updated = 0;
        var errors = new List<string>();
        Directory.CreateDirectory(_storage.FilterListsDirectory);

        foreach (var sub in settings.FilterListSubscriptions.Where(s => s.Enabled))
        {
            var (ok, err) = await DownloadSubscriptionAsync(sub, progress);
            if (ok) updated++;
            else if (err != null) errors.Add(err);
        }

        var (resourcesUpdated, resourceError) = await DownloadBraveResourcesAsync(
            force: true,
            DateTime.UtcNow,
            progress);
        if (resourceError != null)
            errors.Add(resourceError);

        await LoadCachedListsAsync(settings);
        _storage.SaveSettings(settings);
        var resourceStatus = resourcesUpdated ? " and Brave resources" : string.Empty;
        progress?.Report(errors.Count == 0
            ? $"Updated {updated} filter list(s){resourceStatus}"
            : $"Updated {updated} filter list(s){resourceStatus}, {errors.Count} error(s)");
        return (updated, errors);
    }

    public bool NeedsAutoUpdate(AppSettings settings, DateTime? nowUtc = null)
    {
        if (!settings.AutoUpdateFilterLists)
            return false;

        var now = nowUtc ?? DateTime.UtcNow;
        foreach (var sub in settings.FilterListSubscriptions.Where(s => s.Enabled))
        {
            if (IsSubscriptionStale(sub, now))
                return true;
        }
        return AreBraveResourcesStale(now);
    }

    public async Task<(int UpdatedCount, List<string> Errors)> UpdateStaleSubscriptionsAsync(
        AppSettings settings,
        DateTime? nowUtc = null)
    {
        if (!settings.AutoUpdateFilterLists)
            return (0, []);

        var now = nowUtc ?? DateTime.UtcNow;
        int updated = 0;
        bool resourcesUpdated = false;
        var errors = new List<string>();
        Directory.CreateDirectory(_storage.FilterListsDirectory);

        foreach (var sub in settings.FilterListSubscriptions.Where(s => s.Enabled))
        {
            if (!IsSubscriptionStale(sub, now))
                continue;

            var (ok, err) = await DownloadSubscriptionAsync(sub, progress: null);
            if (ok) updated++;
            else if (err != null) errors.Add(err);
        }

        if (AreBraveResourcesStale(now))
        {
            var resourceResult = await DownloadBraveResourcesAsync(force: false, now, progress: null);
            resourcesUpdated = resourceResult.Success;
            if (resourceResult.Error != null)
                errors.Add(resourceResult.Error);
        }

        if (updated > 0 || resourcesUpdated)
        {
            await LoadCachedListsAsync(settings);
            _storage.SaveSettings(settings);
        }

        return (updated, errors);
    }

    private bool IsSubscriptionStale(FilterListSubscription sub, DateTime nowUtc)
    {
        if (!File.Exists(GetListPath(sub)))
            return true;

        if (sub.LastUpdatedUtc == null)
            return true;

        return (nowUtc - sub.LastUpdatedUtc.Value) > TimeSpan.FromDays(7);
    }

    private async Task<(bool Success, string? Error)> DownloadSubscriptionAsync(
        FilterListSubscription sub,
        IProgress<string>? progress)
    {
        progress?.Report($"Updating {sub.Name}...");
        try
        {
            var content = await Http.GetStringAsync(sub.Url);
            if (string.IsNullOrWhiteSpace(content))
                return (false, $"{sub.Name}: Empty response");

            var path = GetListPath(sub);
            var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
            await File.WriteAllTextAsync(tmp, content);
            File.Move(tmp, path, overwrite: true);

            var probeRules = new CompiledFilterRules();
            sub.RuleCount = ParseFilterList(content, probeRules);
            sub.LastUpdatedUtc = DateTime.UtcNow;
            return (true, null);
        }
        catch (Exception ex)
        {
            _storage.LogError($"UpdateSubscription({sub.Name})", ex);
            return (false, $"{sub.Name}: {ex.Message}");
        }
    }

    public static int ParseFilterList(string content, CompiledFilterRules target)
    {
        int count = 0;
        using var reader = new StringReader(content);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed[0] == '!' || trimmed[0] == '[')
                continue;

            // Cosmetic hiding rule: "##selector" or "domain.com,other.com##selector"
            int hideIdx = trimmed.IndexOf("##", StringComparison.Ordinal);
            if (hideIdx >= 0 &&
                !trimmed.Contains("#@#", StringComparison.Ordinal) &&
                !trimmed.Contains("#?#", StringComparison.Ordinal) &&
                !trimmed.Contains("#$#", StringComparison.Ordinal))
            {
                var domainsPart = trimmed[..hideIdx].Trim();
                var selector = trimmed[(hideIdx + 2)..].Trim();
                if (IsSafeCssSelector(selector))
                {
                    if (string.IsNullOrEmpty(domainsPart))
                    {
                        if (target.GlobalCosmeticSelectors.Count < 600)
                        {
                            target.GlobalCosmeticSelectors.Add(selector);
                            count++;
                        }
                    }
                    else
                    {
                        foreach (var rawDomain in domainsPart.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            if (rawDomain.StartsWith('~')) continue;
                            var norm = AdBlockService.NormalizeHost(rawDomain);
                            if (norm.Length == 0) continue;

                            if (!target.HostCosmeticSelectors.TryGetValue(norm, out var list))
                            {
                                list = [];
                                target.HostCosmeticSelectors[norm] = list;
                            }
                            if (list.Count < 80)
                            {
                                list.Add(selector);
                                count++;
                            }
                        }
                    }
                }
                continue;
            }

            // Skip unsupported exception/extended cosmetic/scriptlet rules
            if (trimmed.Contains("#@#", StringComparison.Ordinal) ||
                trimmed.Contains("#?#", StringComparison.Ordinal) ||
                trimmed.Contains("#$#", StringComparison.Ordinal))
                continue;

            bool isException = trimmed.StartsWith("@@", StringComparison.Ordinal);
            var rule = isException ? trimmed[2..] : trimmed;

            // Split options after '$'
            bool thirdPartyOnly = false;
            bool firstPartyOnly = false;
            var includeTypes = FilterResourceType.None;
            var excludeTypes = FilterResourceType.None;
            List<string>? includePageDomains = null;
            List<string>? excludePageDomains = null;

            int dollarIdx = rule.IndexOf('$');
            if (dollarIdx >= 0)
            {
                var opts = rule[(dollarIdx + 1)..];
                rule = rule[..dollarIdx];

                if (!TryParseRuleOptions(
                        opts,
                        out thirdPartyOnly,
                        out firstPartyOnly,
                        out includeTypes,
                        out excludeTypes,
                        out includePageDomains,
                        out excludePageDomains))
                {
                    continue;
                }
            }

            // Domain rule: ||example.com^ or ||example.com/path
            if (rule.StartsWith("||", StringComparison.Ordinal))
            {
                var candidate = rule[2..].TrimEnd('^', '|', '*');
                int slashIdx = candidate.IndexOf('/');
                if (slashIdx < 0)
                {
                    // Pure domain anchor (no path slashes or wildcards)
                    if (candidate.Length is >= 3 and <= 253 &&
                        !candidate.Contains('*') &&
                        !candidate.Contains('?') &&
                        candidate.Contains('.'))
                    {
                        bool hasScopedConstraints =
                            firstPartyOnly ||
                            includeTypes != FilterResourceType.None ||
                            excludeTypes != FilterResourceType.None ||
                            includePageDomains is { Count: > 0 } ||
                            excludePageDomains is { Count: > 0 };

                        if (!hasScopedConstraints)
                        {
                            if (isException)
                            {
                                if (target.ExceptionDomains.Add(candidate)) count++;
                            }
                            else if (thirdPartyOnly)
                            {
                                if (target.ThirdPartyBlockedDomains.Add(candidate)) count++;
                            }
                            else
                            {
                                if (target.BlockedDomains.Add(candidate)) count++;
                            }
                        }
                        else
                        {
                            if (!target.ScopedDomainRules.TryGetValue(candidate, out var scopedList))
                            {
                                scopedList = [];
                                target.ScopedDomainRules[candidate] = scopedList;
                            }
                            scopedList.Add(new ScopedNetworkRule(
                                candidate,
                                thirdPartyOnly,
                                firstPartyOnly,
                                includeTypes,
                                excludeTypes,
                                includePageDomains?.ToArray() ?? [],
                                excludePageDomains?.ToArray() ?? [],
                                isException));
                            count++;
                        }
                    }
                    continue;
                }

                // Domain + path anchor: ||example.com/pagead/
                var domainPart = candidate[..slashIdx];
                var pathPart = candidate[slashIdx..];
                if (domainPart.Length is >= 3 and <= 253 &&
                    !domainPart.Contains('*') &&
                    !domainPart.Contains('?') &&
                    domainPart.Contains('.') &&
                    pathPart.Length is >= 2 and <= 120 &&
                    !pathPart.Contains('*'))
                {
                    if (!target.DomainPathRules.TryGetValue(domainPart, out var pathList))
                    {
                        pathList = [];
                        target.DomainPathRules[domainPart] = pathList;
                    }
                    if (pathList.Count < 120)
                    {
                        pathList.Add(new DomainPathRule(
                            domainPart,
                            pathPart,
                            thirdPartyOnly,
                            firstPartyOnly,
                            includeTypes,
                            excludeTypes,
                            includePageDomains?.ToArray() ?? [],
                            excludePageDomains?.ToArray() ?? [],
                            isException));
                        count++;
                    }
                }
                continue;
            }

            // Hosts-file format fallback (0.0.0.0 bad.com or 127.0.0.1 bad.com)
            if (!isException && (rule.StartsWith("0.0.0.0 ", StringComparison.Ordinal) || rule.StartsWith("127.0.0.1 ", StringComparison.Ordinal)))
            {
                var parts = rule.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && parts[1].Contains('.') && !parts[1].Equals("localhost", StringComparison.OrdinalIgnoreCase))
                {
                    if (target.BlockedDomains.Add(parts[1])) count++;
                }
                continue;
            }

            // Simple third-party path pattern (e.g. /ads/banner or /pagead/)
            if (!isException &&
                rule.StartsWith('/') &&
                !rule.Contains('*') &&
                rule.Length is >= 6 and <= 64 &&
                target.ThirdPartyPathPatterns.Count < 800)
            {
                target.ThirdPartyPathPatterns.Add(rule.TrimEnd('^', '|'));
                count++;
            }
        }

        return count;
    }

    private static bool TryParseRuleOptions(
        string opts,
        out bool thirdPartyOnly,
        out bool firstPartyOnly,
        out FilterResourceType includeTypes,
        out FilterResourceType excludeTypes,
        out List<string>? includePageDomains,
        out List<string>? excludePageDomains)
    {
        thirdPartyOnly = false;
        firstPartyOnly = false;
        includeTypes = FilterResourceType.None;
        excludeTypes = FilterResourceType.None;
        includePageDomains = null;
        excludePageDomains = null;

        // Reject complex uBlock/ABP rewrite/prune modifiers before comma-splitting
        // because regex payloads inside replace=/.../ can contain commas.
        if (opts.Contains("replace=", StringComparison.OrdinalIgnoreCase) ||
            opts.Contains("rewrite=", StringComparison.OrdinalIgnoreCase) ||
            opts.Contains("denyallow=", StringComparison.OrdinalIgnoreCase) ||
            opts.Contains("urlskip=", StringComparison.OrdinalIgnoreCase) ||
            opts.Contains("urltransform=", StringComparison.OrdinalIgnoreCase) ||
            opts.Contains("uritransform=", StringComparison.OrdinalIgnoreCase) ||
            opts.Contains("permissions=", StringComparison.OrdinalIgnoreCase) ||
            opts.Contains("hls=", StringComparison.OrdinalIgnoreCase) ||
            opts.Contains("jsonprune=", StringComparison.OrdinalIgnoreCase) ||
            opts.Contains("xmlprune=", StringComparison.OrdinalIgnoreCase) ||
            opts.Contains("header=", StringComparison.OrdinalIgnoreCase) ||
            opts.Contains("csp=", StringComparison.OrdinalIgnoreCase) ||
            opts.Contains("redirect=", StringComparison.OrdinalIgnoreCase) ||
            opts.Contains("redirect-rule=", StringComparison.OrdinalIgnoreCase) ||
            opts.Contains("removeparam", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        foreach (var rawOpt in opts.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (rawOpt.Equals("elemhide", StringComparison.OrdinalIgnoreCase) ||
                rawOpt.Equals("generichide", StringComparison.OrdinalIgnoreCase) ||
                rawOpt.Equals("specifichide", StringComparison.OrdinalIgnoreCase) ||
                rawOpt.Equals("document", StringComparison.OrdinalIgnoreCase) ||
                rawOpt.Equals("doc", StringComparison.OrdinalIgnoreCase) ||
                rawOpt.Equals("popup", StringComparison.OrdinalIgnoreCase) ||
                rawOpt.Equals("popunder", StringComparison.OrdinalIgnoreCase) ||
                rawOpt.Equals("badfilter", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (rawOpt.Equals("third-party", StringComparison.OrdinalIgnoreCase) ||
                rawOpt.Equals("3p", StringComparison.OrdinalIgnoreCase) ||
                rawOpt.Equals("~first-party", StringComparison.OrdinalIgnoreCase))
            {
                thirdPartyOnly = true;
                continue;
            }

            if (rawOpt.Equals("~third-party", StringComparison.OrdinalIgnoreCase) ||
                rawOpt.Equals("1p", StringComparison.OrdinalIgnoreCase) ||
                rawOpt.Equals("~3p", StringComparison.OrdinalIgnoreCase) ||
                rawOpt.Equals("first-party", StringComparison.OrdinalIgnoreCase))
            {
                firstPartyOnly = true;
                continue;
            }

            if (rawOpt.Equals("important", StringComparison.OrdinalIgnoreCase) ||
                rawOpt.Equals("match-case", StringComparison.OrdinalIgnoreCase) ||
                rawOpt.Equals("~match-case", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (rawOpt.StartsWith("domain=", StringComparison.OrdinalIgnoreCase) ||
                rawOpt.StartsWith("from=", StringComparison.OrdinalIgnoreCase))
            {
                int eqIdx = rawOpt.IndexOf('=');
                var domainsPart = rawOpt[(eqIdx + 1)..];
                foreach (var entry in domainsPart.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (entry.StartsWith('~'))
                    {
                        var norm = AdBlockService.NormalizeHost(entry[1..]);
                        if (norm.Length > 0 && !norm.Contains('*') && !norm.Contains('/'))
                        {
                            excludePageDomains ??= [];
                            excludePageDomains.Add(norm);
                        }
                    }
                    else
                    {
                        var norm = AdBlockService.NormalizeHost(entry);
                        if (norm.Length > 0 && !norm.Contains('*') && !norm.Contains('/'))
                        {
                            includePageDomains ??= [];
                            includePageDomains.Add(norm);
                        }
                    }
                }
                continue;
            }

            bool negated = rawOpt.StartsWith('~');
            var token = negated ? rawOpt[1..] : rawOpt;
            if (TryMapResourceType(token, out var rType))
            {
                if (negated)
                    excludeTypes |= rType;
                else
                    includeTypes |= rType;
                continue;
            }

            // Never miscompile unknown option modifiers into unconditional network blocks
            return false;
        }

        return true;
    }

    private static bool TryMapResourceType(string token, out FilterResourceType resourceType)
    {
        resourceType = token.ToLowerInvariant() switch
        {
            "script" => FilterResourceType.Script,
            "image" => FilterResourceType.Image,
            "stylesheet" => FilterResourceType.Stylesheet,
            "xmlhttprequest" or "xhr" => FilterResourceType.XmlHttpRequest,
            "fetch" => FilterResourceType.Fetch,
            "subdocument" => FilterResourceType.Subdocument,
            "media" => FilterResourceType.Media,
            "font" => FilterResourceType.Font,
            "ping" or "beacon" => FilterResourceType.Ping,
            "websocket" => FilterResourceType.WebSocket,
            "other" => FilterResourceType.Other,
            _ => FilterResourceType.None
        };
        return resourceType != FilterResourceType.None;
    }

    public static bool IsSafeCssSelector(string selector) => IsSafeCssSelector(selector, 200);

    internal static bool IsSafeNativeCosmeticSelector(string selector) => IsSafeCssSelector(selector, 4096);

    private static bool IsSafeCssSelector(string selector, int maximumLength)
    {
        if (string.IsNullOrWhiteSpace(selector) || selector.Length < 2 || selector.Length > maximumLength)
            return false;

        int parens = 0;
        int brackets = 0;
        char quote = '\0';
        bool escaped = false;
        for (int i = 0; i < selector.Length; i++)
        {
            char ch = selector[i];
            if (ch is '\r' or '\n')
                return false;
            if (escaped)
            {
                escaped = false;
                continue;
            }
            if (ch == '\\')
            {
                escaped = true;
                continue;
            }
            if (quote != '\0')
            {
                if (ch == quote)
                    quote = '\0';
                continue;
            }
            if (ch is '\'' or '"')
            {
                quote = ch;
                continue;
            }
            if (ch is '{' or '}')
                return false;
            if ((ch == '/' && i + 1 < selector.Length && selector[i + 1] == '*') ||
                (ch == '*' && i + 1 < selector.Length && selector[i + 1] == '/'))
            {
                return false;
            }
            if (ch is ':' or '+')
            {
                foreach (var marker in UnsupportedCosmeticSelectorMarkers)
                {
                    if (selector.AsSpan(i).StartsWith(marker, StringComparison.OrdinalIgnoreCase))
                        return false;
                }
            }

            if (ch == '(') parens++;
            else if (ch == ')') { if (--parens < 0) return false; }
            else if (ch == '[') brackets++;
            else if (ch == ']') { if (--brackets < 0) return false; }
        }
        return !escaped && quote == '\0' && parens == 0 && brackets == 0;
    }

    public static bool MatchesDomainHierarchy(string host, HashSet<string> domainSet)
    {
        if (domainSet.Count == 0 || string.IsNullOrWhiteSpace(host))
            return false;

        if (domainSet.Contains(host))
            return true;

        int dot = host.IndexOf('.');
        while (dot > 0 && dot < host.Length - 1)
        {
            var parent = host[(dot + 1)..];
            if (domainSet.Contains(parent))
                return true;
            dot = host.IndexOf('.', dot + 1);
        }

        return false;
    }

    private string GetListPath(FilterListSubscription sub)
    {
        var safeName = string.IsNullOrWhiteSpace(sub.FileName) ? $"{sub.Id}.txt" : Path.GetFileName(sub.FileName);
        return Path.Combine(_storage.FilterListsDirectory, safeName);
    }
}
