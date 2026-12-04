using SearchBrowser.Models;

namespace Xer.Mobile.Services;

public static class MobileTabQuery
{
    public static IEnumerable<BrowserTab> Filter(IEnumerable<BrowserTab> tabs, Func<string, bool> isPrivate,
        bool privateMode, string spaceId, bool allSpaces, string? query)
    {
        query = query?.Trim() ?? "";
        return tabs.Where(t => isPrivate(t.Id) == privateMode &&
            (privateMode || allSpaces || t.SpaceId == spaceId) &&
            (query.Length == 0 || t.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             t.Url.Contains(query, StringComparison.OrdinalIgnoreCase)));
    }
}

public static class MobilePreviewSize
{
    public static (int Width, int Height) ForViewport(int viewportWidth, int viewportHeight, bool lowRam)
    {
        if (viewportWidth <= 0 || viewportHeight <= 0) return (0, 0);
        int width = Math.Min(lowRam ? 160 : 240, viewportWidth);
        return (width, Math.Min(viewportHeight, width * 5 / 4));
    }
}

/// <summary>One identity per main-frame load; repeated finish/title callbacks update the same visit.</summary>
public sealed class MobileNavigationLedger
{
    private sealed record Navigation(long Revision, string Url, bool Restoring)
    {
        public bool Failed { get; set; }
        public string? VisitId { get; set; }
        public string? CommittedUrl { get; set; }
    }
    private readonly Dictionary<string, Navigation> _loads = new(StringComparer.Ordinal);
    private long _revision;

    public long Begin(string tabId, string url, bool restoring)
    {
        var revision = ++_revision;
        _loads[tabId] = new(revision, url, restoring);
        return revision;
    }

    public long Revision(string tabId) => _loads.TryGetValue(tabId, out var n) ? n.Revision : 0;
    public string? CommittedVisitId(string tabId) => _loads.TryGetValue(tabId, out var n) && !n.Failed ? n.VisitId : null;
    public void MarkDocumentCommitted(string tabId, long revision, string url)
    {
        if (_loads.TryGetValue(tabId, out var n) && n.Revision == revision) n.CommittedUrl = url;
    }
    public bool CanFinish(string tabId, long revision, string? callbackUrl, string? currentEngineUrl) =>
        _loads.TryGetValue(tabId, out var n) && n.Revision == revision && !string.IsNullOrWhiteSpace(callbackUrl) &&
        string.Equals(callbackUrl, currentEngineUrl, StringComparison.Ordinal) &&
        string.Equals(callbackUrl, n.CommittedUrl ?? n.Url, StringComparison.Ordinal);

    public static bool IsMainFrameSslFailure(string? errorUrl, string? mainUrl) =>
        !string.IsNullOrWhiteSpace(errorUrl) && string.Equals(errorUrl, mainUrl, StringComparison.Ordinal);
    public void Fail(string tabId, long revision)
    {
        if (_loads.TryGetValue(tabId, out var n) && n.Revision == revision) n.Failed = true;
    }
    public string? Commit(string tabId, long revision, string url, bool isPrivate)
    {
        if (!_loads.TryGetValue(tabId, out var n) || n.Revision != revision || n.Failed || n.Restoring || isPrivate ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https") ||
            !string.IsNullOrEmpty(uri.UserInfo)) return null;
        return n.VisitId ??= Guid.NewGuid().ToString("N");
    }
    public void Remove(string tabId) => _loads.Remove(tabId);
}

/// <summary>Compressed bytes plus the estimated decoded RGBA footprint share a single memory budget.</summary>
public sealed class MobilePreviewCache(long byteBudget = 20 * 1024 * 1024)
{
    private sealed record Item(string Key, long Revision, byte[] Bytes, long Cost);
    private readonly object _gate = new();
    private readonly Dictionary<string, long> _revisions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LinkedListNode<Item>> _items = new(StringComparer.Ordinal);
    private readonly LinkedList<Item> _lru = new();
    public long ByteBudget { get; } = Math.Max(0, byteBudget);
    private long _generation;
    public long Generation { get { lock (_gate) return _generation; } }
    public long BytesUsed { get; private set; }
    public event Action<string>? Changed;

    public void Begin(string key, long revision)
    {
        lock (_gate) { RemoveItem(key); _revisions[key] = revision; }
        Changed?.Invoke(key);
    }

    public bool Put(string key, long revision, byte[] bytes, long decodedBytes, long? generation = null)
    {
        var changed = new List<string>();
        lock (_gate)
        {
            if (generation.HasValue && generation.Value != _generation) return false;
            long cost = bytes.LongLength + Math.Max(0, decodedBytes);
            if (!_revisions.TryGetValue(key, out var expected) || expected != revision || cost > ByteBudget) return false;
            RemoveItem(key);
            while (BytesUsed + cost > ByteBudget && _lru.Last is { } last)
            {
                changed.Add(last.Value.Key);
                if (last.Value.Key.StartsWith("icon:", StringComparison.Ordinal)) _revisions.Remove(last.Value.Key);
                RemoveItem(last.Value.Key);
            }
            _items[key] = _lru.AddFirst(new Item(key, revision, bytes, cost));
            BytesUsed += cost;
            changed.Add(key);
        }
        foreach (var id in changed) Changed?.Invoke(id);
        return true;
    }

    public byte[]? Get(string key, long revision)
    {
        lock (_gate)
        {
            if (!_items.TryGetValue(key, out var node) || node.Value.Revision != revision) return null;
            _lru.Remove(node); _lru.AddFirst(node);
            return node.Value.Bytes;
        }
    }
    public void Remove(string key)
    {
        lock (_gate) { RemoveItem(key); _revisions.Remove(key); }
        Changed?.Invoke(key);
    }
    public void Clear()
    {
        string[] keys;
        lock (_gate) { ++_generation; keys = _items.Keys.ToArray(); _items.Clear(); _lru.Clear(); _revisions.Clear(); BytesUsed = 0; }
        foreach (var key in keys) Changed?.Invoke(key);
    }
    public void ClearImages()
    {
        string[] keys;
        lock (_gate)
        {
            ++_generation;
            keys = _items.Keys.ToArray(); _items.Clear(); _lru.Clear(); BytesUsed = 0;
            foreach (var key in _revisions.Keys.Where(k => k.StartsWith("icon:", StringComparison.Ordinal)).ToArray()) _revisions.Remove(key);
        }
        foreach (var key in keys) Changed?.Invoke(key);
    }
    private void RemoveItem(string key)
    {
        if (!_items.Remove(key, out var node)) return;
        _lru.Remove(node); BytesUsed -= node.Value.Cost;
    }
}
