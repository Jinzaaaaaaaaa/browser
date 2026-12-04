using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SearchBrowser.Services;

/// <summary>
/// Caches site favicons locally on disk and in memory as frozen BitmapImages.
/// </summary>
public sealed class FaviconService
{
    private const int MaxIconBytes = 512 * 1024;
    private const int MaxMemoryCacheEntries = 512;
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        UseCookies = false,
        AllowAutoRedirect = false,
        Credentials = null
    }) { Timeout = TimeSpan.FromSeconds(5) };
    private readonly StorageService _storage;
    private readonly object _cacheLock = new();
    private readonly Dictionary<string, ImageSource> _memoryCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _cacheOrder = new();

    public FaviconService(StorageService storage)
    {
        _storage = storage;
    }

    public ImageSource? TryGetCached(string? hostOrUrl)
    {
        if (string.IsNullOrWhiteSpace(hostOrUrl))
            return null;

        lock (_cacheLock)
        {
            if (_memoryCache.TryGetValue(hostOrUrl, out var cached))
                return cached;
        }

        var diskPath = GetDiskPath(hostOrUrl);
        if (File.Exists(diskPath))
        {
            var img = LoadFrozenBitmap(diskPath);
            if (img != null)
            {
                CacheInMemory(hostOrUrl, img);
                return img;
            }
        }

        return null;
    }

    public ImageSource? LoadFromStreamInMemory(Stream stream)
    {
        try
        {
            var bytes = ReadBounded(stream);
            if (bytes == null)
                return null;

            return LoadFrozenBitmap(bytes);
        }
        catch
        {
            return null;
        }
    }

    public ImageSource? SaveFromStream(string key, Stream stream)
    {
        try
        {
            var bytes = ReadBounded(stream);
            if (bytes == null)
                return null;

            var img = LoadFrozenBitmap(bytes);
            if (img == null)
                return null;
            var diskPath = GetDiskPath(key);
            File.WriteAllBytes(diskPath, bytes);

            CacheInMemory(key, img);
            return img;
        }
        catch
        {
            return null;
        }
    }

    public async Task<ImageSource?> FetchAndCacheAsync(string key, string faviconUri)
    {
        if (TryGetCached(key) is { } existing)
            return existing;

        // Only explicit bookmark-provider requests may leave the host process. Page favicon URLs use WebView2's stream API.
        if (!Uri.TryCreate(faviconUri, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo) ||
            !((uri.Host.Equals("www.google.com", StringComparison.OrdinalIgnoreCase) && uri.AbsolutePath == "/s2/favicons") ||
              (uri.Host.Equals("icons.duckduckgo.com", StringComparison.OrdinalIgnoreCase) && uri.AbsolutePath.StartsWith("/ip3/", StringComparison.Ordinal))))
        {
            return null;
        }

        try
        {
            using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxIconBytes)
                return null;

            using var stream = await response.Content.ReadAsStreamAsync();
            var bytes = await ReadBoundedAsync(stream);
            if (bytes == null)
                return null;
            var img = LoadFrozenBitmap(bytes);
            if (img == null)
                return null;
            var diskPath = GetDiskPath(key);
            await File.WriteAllBytesAsync(diskPath, bytes);

            CacheInMemory(key, img);
            return img;
        }
        catch
        {
            return null;
        }
    }

    private void CacheInMemory(string key, ImageSource image)
    {
        lock (_cacheLock)
        {
            if (!_memoryCache.ContainsKey(key))
            {
                _cacheOrder.Enqueue(key);
                while (_memoryCache.Count >= MaxMemoryCacheEntries && _cacheOrder.Count > 0)
                {
                    var oldest = _cacheOrder.Dequeue();
                    _memoryCache.Remove(oldest);
                }
            }
            _memoryCache[key] = image;
        }
    }

    private string GetDiskPath(string key)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.ToLowerInvariant())))[..24];
        return Path.Combine(_storage.FaviconCacheDirectory, $"{hash}.ico");
    }

    private static byte[]? ReadBounded(Stream stream)
        => BoundedStreamReader.TryReadBytes(stream, MaxIconBytes, rejectEmpty: true);

    private static async Task<byte[]?> ReadBoundedAsync(Stream stream)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        return await BoundedStreamReader.TryReadBytesAsync(stream, MaxIconBytes, timeout.Token, rejectEmpty: true);
    }

    private static ImageSource? LoadFrozenBitmap(string path)
    {
        try
        {
            if (new FileInfo(path).Length > MaxIconBytes)
                return null;
            var bytes = File.ReadAllBytes(path);
            return LoadFrozenBitmap(bytes);
        }
        catch
        {
            return null;
        }
    }

    private static ImageSource? LoadFrozenBitmap(byte[] bytes)
    {
        if (bytes.Length == 0 || bytes.Length > MaxIconBytes)
            return null;
        try
        {
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 32;
            bmp.DecodePixelHeight = 32;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }
}
