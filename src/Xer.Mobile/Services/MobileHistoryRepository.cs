using System.Globalization;
using System.IO;
using System.Text.Json;
using SearchBrowser.Models;

namespace Xer.Mobile.Services;

public sealed record MobileHistoryPage(IReadOnlyList<HistoryEntry> Items, int Total);

/// <summary>Checked mobile access to the shared JSON format. Failed reads never become an empty writable history.</summary>
public sealed class MobileHistoryRepository(string path)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private List<HistoryEntry>? _entries;
    private Dictionary<string, string> _search = new(StringComparer.Ordinal);
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };

    public Task<MobileHistoryPage> QueryAsync(string? query, int offset, int limit, CancellationToken token = default) =>
        Task.Run(() => QueryCoreAsync(query, offset, limit, token), token);

    private async Task<MobileHistoryPage> QueryCoreAsync(string? query, int offset, int limit, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await LoadAsync(token).ConfigureAwait(false);
            var terms = query?.Trim() ?? "";
            var items = new List<HistoryEntry>();
            int count = 0;
            foreach (var entry in _entries!)
            {
                token.ThrowIfCancellationRequested();
                if (terms.Length > 0 && !_search[entry.Id].Contains(terms, StringComparison.OrdinalIgnoreCase)) continue;
                if (count >= Math.Max(0, offset) && items.Count < Math.Clamp(limit, 1, 200)) items.Add(Clone(entry));
                count++;
            }
            return new(items, count);
        }
        finally { _gate.Release(); }
    }

    public Task UpsertAsync(HistoryEntry entry, bool updateOnly = false) => Task.Run(() => UpsertCoreAsync(entry, updateOnly));

    private async Task UpsertCoreAsync(HistoryEntry entry, bool updateOnly)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await LoadAsync(default).ConfigureAwait(false);
            var next = _entries!.ToList();
            int index = next.FindIndex(h => h.Id == entry.Id);
            if (index < 0 && updateOnly) return;
            if (index < 0) next.Add(Clone(entry)); else next[index] = Clone(entry);
            next.Sort((a, b) => b.VisitedUtc.CompareTo(a.VisitedUtc));
            await PersistAsync(next).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    public Task<int> DeleteAsync(string? id = null, DateTime? sinceUtc = null) => Task.Run(() => DeleteCoreAsync(id, sinceUtc));

    private async Task<int> DeleteCoreAsync(string? id, DateTime? sinceUtc)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await LoadAsync(default).ConfigureAwait(false);
            var next = _entries!.Where(h => id != null ? h.Id != id : sinceUtc.HasValue && h.VisitedUtc < sinceUtc.Value).ToList();
            int removed = _entries!.Count - next.Count;
            if (removed > 0) await PersistAsync(next).ConfigureAwait(false);
            return removed;
        }
        finally { _gate.Release(); }
    }

    public Task ReloadAsync(CancellationToken token = default) => Task.Run(() => ReloadCoreAsync(token), token);

    private async Task ReloadCoreAsync(CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try { _entries = null; await LoadAsync(token).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    private async Task LoadAsync(CancellationToken token)
    {
        if (_entries != null) return;
        List<HistoryEntry> loaded;
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 16384, true);
            loaded = await JsonSerializer.DeserializeAsync<List<HistoryEntry>>(stream, Options, token).ConfigureAwait(false)
                ?? throw new JsonException("History must contain a list of visits.");
        }
        catch (FileNotFoundException) { loaded = []; }
        if (loaded.Any(h => h == null || string.IsNullOrWhiteSpace(h.Id)) || loaded.Select(h => h.Id).Distinct().Count() != loaded.Count)
            throw new JsonException("History contains invalid visit identities.");
        _entries = loaded.OrderByDescending(h => h.VisitedUtc).ToList();
        BuildIndex();
    }

    private async Task PersistAsync(List<HistoryEntry> next)
    {
        var temporary = path + ".mobile-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16384, true))
            {
                await JsonSerializer.SerializeAsync(stream, next, Options).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
            _entries = next;
            BuildIndex();
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private void BuildIndex() => _search = _entries!.ToDictionary(h => h.Id, h => $"{h.Title}\n{Host(h.Url)}\n{h.Url}", StringComparer.Ordinal);
    public static string Host(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : url;
    public static string DateHeading(DateTime local, DateTime now) => local.Date == now.Date ? $"Today - {local.ToString("m", CultureInfo.CurrentCulture)}"
        : local.Date == now.Date.AddDays(-1) ? $"Yesterday - {local.ToString("m", CultureInfo.CurrentCulture)}" : local.ToString("D", CultureInfo.CurrentCulture);
    private static HistoryEntry Clone(HistoryEntry h) => new() { Id = h.Id, Url = h.Url, Title = h.Title, SpaceId = h.SpaceId, VisitedUtc = h.VisitedUtc };
}
