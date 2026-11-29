using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using SearchBrowser.Models;

namespace SearchBrowser.Services;

public sealed record DetectedBrowserSource(string Name, string BookmarksPath, int EstimatedBookmarks);

public sealed class ImportedBookmark
{
    public string Title { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
}

public sealed class ImportedFolder
{
    public string Name { get; set; } = string.Empty;
    public List<ImportedBookmark> Bookmarks { get; set; } = [];
}

public sealed class ImportedBookmarkResult
{
    public List<ImportedBookmark> TopLevelBookmarks { get; set; } = [];
    public List<ImportedFolder> Folders { get; set; } = [];
    public int TotalCount => TopLevelBookmarks.Count + Folders.Sum(f => f.Bookmarks.Count);
}

/// <summary>
/// Imports bookmarks from Chromium/Edge/Brave/Vivaldi/Arc/HTML files and handles single-file Search backups.
/// </summary>
public static partial class BrowserImportService
{
    private static readonly byte[] EncryptedBackupHeader = "SEARCHBACKUP\0\x01"u8.ToArray();
    private static readonly byte[] BackupEntropy = "SearchBrowser.Backup.v1"u8.ToArray();
    private const int MaxBackupBytes = 32 * 1024 * 1024;
    private static readonly JsonSerializerOptions BackupJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static List<DetectedBrowserSource> DetectInstalledBrowsers()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = new List<(string Name, string Path)>
        {
            ("Google Chrome", Path.Combine(local, "Google", "Chrome", "User Data", "Default", "Bookmarks")),
            ("Microsoft Edge", Path.Combine(local, "Microsoft", "Edge", "User Data", "Default", "Bookmarks")),
            ("Brave", Path.Combine(local, "BraveSoftware", "Brave-Browser", "User Data", "Default", "Bookmarks")),
            ("Vivaldi", Path.Combine(local, "Vivaldi", "User Data", "Default", "Bookmarks"))
        };

        var pkgRoot = Path.Combine(local, "Packages");
        if (Directory.Exists(pkgRoot))
        {
            try
            {
                foreach (var arcPkg in Directory.GetDirectories(pkgRoot, "TheBrowserCompany.Arc_*"))
                {
                    candidates.Add(("Arc", Path.Combine(arcPkg, "LocalCache", "Local", "Arc", "User Data", "Default", "Bookmarks")));
                }
            }
            catch
            {
                // Ignore inaccessible package folders
            }
        }

        var detected = new List<DetectedBrowserSource>();
        foreach (var (name, path) in candidates)
        {
            if (!File.Exists(path))
                continue;

            try
            {
                var json = File.ReadAllText(path);
                var parsed = ParseChromiumBookmarksJson(json);
                if (parsed.TotalCount > 0)
                    detected.Add(new DetectedBrowserSource(name, path, parsed.TotalCount));
            }
            catch
            {
                // Skip unreadable file
            }
        }

        return detected;
    }

    public static ImportedBookmarkResult ParseChromiumBookmarksJson(string json)
    {
        var result = new ImportedBookmarkResult();
        if (string.IsNullOrWhiteSpace(json))
            return result;

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("roots", out var roots))
            return result;

        foreach (var rootProp in roots.EnumerateObject())
        {
            if (rootProp.Value.ValueKind != JsonValueKind.Object)
                continue;
            CollectChromiumNode(rootProp.Value, currentFolderName: null, result);
        }

        return result;
    }

    private static void CollectChromiumNode(JsonElement node, string? currentFolderName, ImportedBookmarkResult result)
    {
        var type = node.TryGetProperty("type", out var typeProp) ? typeProp.GetString() : null;
        var name = node.TryGetProperty("name", out var nameProp) ? nameProp.GetString() ?? string.Empty : string.Empty;

        if (string.Equals(type, "url", StringComparison.OrdinalIgnoreCase))
        {
            var url = node.TryGetProperty("url", out var urlProp) ? urlProp.GetString() : null;
            if (IsHttpOrFileUrl(url))
            {
                var item = new ImportedBookmark
                {
                    Title = string.IsNullOrWhiteSpace(name) ? SearchEngineService.GetDisplayHost(url) : name.Trim(),
                    Url = url!.Trim()
                };
                if (!string.IsNullOrWhiteSpace(currentFolderName))
                {
                    var folder = GetOrCreateFolder(result, currentFolderName);
                    folder.Bookmarks.Add(item);
                }
                else
                {
                    result.TopLevelBookmarks.Add(item);
                }
            }
            return;
        }

        if (node.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
        {
            // Keep top-level root names ("Bookmarks bar", "Other bookmarks", "Mobile bookmarks") flattened unless nested
            bool isRootContainer = name.Equals("Bookmarks bar", StringComparison.OrdinalIgnoreCase) ||
                                   name.Equals("Other bookmarks", StringComparison.OrdinalIgnoreCase) ||
                                   name.Equals("Synced bookmarks", StringComparison.OrdinalIgnoreCase) ||
                                   name.Equals("Favorites bar", StringComparison.OrdinalIgnoreCase) ||
                                   name.Equals("Other favorites", StringComparison.OrdinalIgnoreCase);

            var childFolder = isRootContainer || string.IsNullOrWhiteSpace(name)
                ? currentFolderName
                : name.Trim();

            foreach (var child in children.EnumerateArray())
            {
                CollectChromiumNode(child, childFolder, result);
            }
        }
    }

    public static ImportedBookmarkResult ParseNetscapeHtmlBookmarks(string html)
    {
        var result = new ImportedBookmarkResult();
        if (string.IsNullOrWhiteSpace(html))
            return result;

        var folderStack = new Stack<string>();
        using var reader = new StringReader(html);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            var trimmed = line.Trim();
            if (trimmed.Contains("</DL>", StringComparison.OrdinalIgnoreCase) && folderStack.Count > 0)
            {
                folderStack.Pop();
            }

            var h3Match = H3FolderRegex().Match(trimmed);
            if (h3Match.Success)
            {
                var folderTitle = WebUtility.HtmlDecode(h3Match.Groups[1].Value).Trim();
                if (!string.IsNullOrWhiteSpace(folderTitle))
                    folderStack.Push(folderTitle);
                continue;
            }

            var linkMatch = AnchorRegex().Match(trimmed);
            if (linkMatch.Success)
            {
                var url = WebUtility.HtmlDecode(linkMatch.Groups[1].Value).Trim();
                var title = WebUtility.HtmlDecode(linkMatch.Groups[2].Value).Trim();
                if (IsHttpOrFileUrl(url))
                {
                    var item = new ImportedBookmark
                    {
                        Title = string.IsNullOrWhiteSpace(title) ? SearchEngineService.GetDisplayHost(url) : title,
                        Url = url
                    };

                    var folderName = folderStack.Count > 0 ? folderStack.Peek() : null;
                    if (!string.IsNullOrWhiteSpace(folderName) &&
                        !folderName.Equals("Bookmarks", StringComparison.OrdinalIgnoreCase) &&
                        !folderName.Equals("Bookmarks Toolbar", StringComparison.OrdinalIgnoreCase) &&
                        !folderName.Equals("Bookmarks Menu", StringComparison.OrdinalIgnoreCase))
                    {
                        GetOrCreateFolder(result, folderName).Bookmarks.Add(item);
                    }
                    else
                    {
                        result.TopLevelBookmarks.Add(item);
                    }
                }
            }
        }

        return result;
    }

    public static void ApplyImportedBookmarksToSpace(ImportedBookmarkResult imported, Space targetSpace)
    {
        var existingUrls = new HashSet<string>(targetSpace.Tabs.Select(t => t.Url), StringComparer.OrdinalIgnoreCase);

        foreach (var bm in imported.TopLevelBookmarks)
        {
            if (!existingUrls.Add(bm.Url)) continue;
            targetSpace.Tabs.Add(new BrowserTab
            {
                SpaceId = targetSpace.Id,
                Title = bm.Title,
                Url = bm.Url,
                DisplayHost = SearchEngineService.GetDisplayHost(bm.Url),
                Monogram = SearchEngineService.GetMonogram(bm.Title, bm.Url),
                IsPinned = true
            });
        }

        foreach (var impFolder in imported.Folders.Where(f => f.Bookmarks.Count > 0))
        {
            var folder = targetSpace.Folders.FirstOrDefault(f =>
                string.Equals(f.Name, impFolder.Name, StringComparison.OrdinalIgnoreCase));
            if (folder == null)
            {
                folder = new TabFolder { Name = impFolder.Name, IsExpanded = false };
                targetSpace.Folders.Add(folder);
            }

            foreach (var bm in impFolder.Bookmarks)
            {
                if (!existingUrls.Add(bm.Url)) continue;
                targetSpace.Tabs.Add(new BrowserTab
                {
                    SpaceId = targetSpace.Id,
                    Title = bm.Title,
                    Url = bm.Url,
                    DisplayHost = SearchEngineService.GetDisplayHost(bm.Url),
                    Monogram = SearchEngineService.GetMonogram(bm.Title, bm.Url),
                    IsPinned = true,
                    FolderId = folder.Id
                });
            }
        }

        targetSpace.RefreshViews();
    }

    public static void ExportBackup(string filePath, AppSettings settings, SessionState session)
    {
        var bundle = new SearchBackupBundle
        {
            ExportedUtc = DateTime.UtcNow,
            AppVersion = AppUpdateService.CurrentVersion,
            Settings = settings,
            Spaces = session.Spaces.ToList()
        };

        var tmp = $"{filePath}.{Guid.NewGuid():N}.tmp";
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(bundle, BackupJsonOptions);
        try
        {
            var encrypted = ProtectedData.Protect(plaintext, BackupEntropy, DataProtectionScope.CurrentUser);
            if (encrypted.Length + EncryptedBackupHeader.Length > MaxBackupBytes)
                throw new InvalidDataException("Backup files must not exceed 32 MB.");
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(EncryptedBackupHeader);
                stream.Write(encrypted);
            }
            File.Move(tmp, filePath, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
            if (File.Exists(tmp))
                File.Delete(tmp);
        }
    }

    public static void ExportBackup(string filePath, AppSettings settings, SessionState session,
        IEnumerable<BookmarkItem> bookmarks, string passphrase)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(bookmarks);

        var bundle = new SearchBackupBundle
        {
            SchemaVersion = 2,
            ExportedUtc = DateTime.UtcNow,
            AppVersion = AppUpdateService.CurrentVersion,
            Settings = settings,
            Spaces = session.Spaces.ToList(),
            ActiveSpaceId = session.ActiveSpaceId,
            Bookmarks = bookmarks.ToList()
        };

        var encrypted = PortableBackupCodec.Encode(bundle, passphrase);
        var tmp = $"{filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.Write(encrypted);
            File.Move(tmp, filePath, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(encrypted);
            if (File.Exists(tmp))
                File.Delete(tmp);
        }
    }

    public static SearchBackupBundle ImportBackup(string filePath)
        => ImportBackup(filePath, passphrase: null);

    public static SearchBackupBundle ImportBackup(string filePath, string? passphrase)
    {
        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length == 0 || stream.Length > MaxBackupBytes)
            throw new InvalidDataException("Backup files must not exceed 32 MB.");

        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        bool isPortable = PortableBackupCodec.IsPortableEnvelope(bytes);
        bool isLegacyEncrypted = bytes.AsSpan().StartsWith(EncryptedBackupHeader);
        bool wasEncrypted = isPortable || isLegacyEncrypted;
        byte[]? decrypted = null;
        try
        {
            SearchBackupBundle bundle;
            if (isPortable)
            {
                if (passphrase == null)
                    throw new InvalidDataException("This portable backup requires a passphrase.");
                bundle = PortableBackupCodec.Decode(bytes, passphrase);
            }
            else if (isLegacyEncrypted)
            {
                try
                {
                    decrypted = ProtectedData.Unprotect(bytes[EncryptedBackupHeader.Length..], BackupEntropy, DataProtectionScope.CurrentUser);
                }
                catch (CryptographicException ex)
                {
                    throw new InvalidDataException("The Windows user profile that created this encrypted backup could not decrypt it.", ex);
                }

                bundle = DeserializeBackup(decrypted);
            }
            else
            {
                if (PortableBackupCodec.HasBackupMagic(bytes))
                    throw new InvalidDataException("Unsupported Search Browser backup format.");
                bundle = DeserializeBackup(bytes);
            }

            ValidateBackupSpaces(bundle);
            ValidateBackupBookmarks(bundle);
            bundle.Settings = StorageService.NormalizeSettings(bundle.Settings);
            bundle.WasEncrypted = wasEncrypted;
            if (!wasEncrypted)
            {
                bundle.Settings.SitePermissions.Clear();
                bundle.Settings.EnableSearchSuggestions = false;
                bundle.Settings.EnableRemoteFavicons = false;
                bundle.Settings.CustomDohTemplate = string.Empty;
                bundle.Settings.AutoUpdateFilterLists = false;
                bundle.Settings.FilterListSubscriptions = FilterListService.CreateDefaultSubscriptions();
                bundle.Settings.DefaultNewTabUrl = "search://newtab";
                bundle.Settings.CustomSearchUrlTemplate = "https://duckduckgo.com/?q={query}";
                var builtInSearchEngines = new[] { "Google", "DuckDuckGo", "Bing", "Brave", "Kagi" };
                if (string.Equals(bundle.Settings.SearchEngine, "Custom", StringComparison.OrdinalIgnoreCase) ||
                    !builtInSearchEngines.Contains(bundle.Settings.SearchEngine, StringComparer.OrdinalIgnoreCase))
                {
                    bundle.Settings.SearchEngine = "DuckDuckGo";
                }

                var profileFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var space in bundle.Spaces)
                {
                    space.ProxyServer = string.Empty;
                    string profileFolder;
                    do
                    {
                        profileFolder = Space.SanitizeProfileFolder(space.Name, Guid.NewGuid().ToString("N"));
                    }
                    while (!profileFolders.Add(profileFolder));

                    space.ProfileFolderName = profileFolder;
                }
            }
            return bundle;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            if (decrypted != null)
                CryptographicOperations.ZeroMemory(decrypted);
        }
    }

    public static bool RequiresPassphrase(string filePath)
    {
        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> header = stackalloc byte[14];
        var read = stream.Read(header);
        return PortableBackupCodec.IsPortableEnvelope(header[..read]);
    }

    private static SearchBackupBundle DeserializeBackup(byte[] bytes)
    {
        try
        {
            return JsonSerializer.Deserialize<SearchBackupBundle>(bytes, BackupJsonOptions)
                   ?? throw new InvalidDataException("Invalid Search Browser backup file.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Invalid Search Browser backup file.", ex);
        }
    }

    internal static void ValidateBackupSpaces(SearchBackupBundle bundle)
    {
        if (bundle.Settings == null || bundle.Spaces == null || bundle.Spaces.Count > 256 || bundle.Spaces.Any(s => s == null))
            throw new InvalidDataException("Invalid backup settings or Spaces.");

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tabIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var space in bundle.Spaces)
        {
            StorageService.NormalizeSpaceIdentity(space, ids, folders);

            if (space.Tabs == null || space.Folders == null || space.Tabs.Count > 10000 ||
                space.Tabs.Any(t => t == null || string.IsNullOrWhiteSpace(t.Id)) ||
                space.Folders.Any(f => f == null || string.IsNullOrWhiteSpace(f.Id)))
                throw new InvalidDataException("Invalid backup tabs or folders.");

            if (space.Tabs.Any(t => !tabIds.Add(t.Id)) ||
                space.Folders.Select(f => f.Id).Distinct(StringComparer.Ordinal).Count() != space.Folders.Count)
                throw new InvalidDataException("Backup tabs must have unique IDs across Spaces, and folders within each Space.");

            foreach (var tab in space.Tabs)
            {
                if (!WebViewPrivacyPolicyService.IsSafeTopLevelNavigationUrl(tab.Url))
                    tab.Url = "search://newtab";
            }

            space.SplitTabIds ??= [];
            space.RefreshViews();
        }

        if (string.IsNullOrWhiteSpace(bundle.ActiveSpaceId) || !ids.Contains(bundle.ActiveSpaceId))
            bundle.ActiveSpaceId = bundle.Spaces.FirstOrDefault()?.Id;
    }

    internal static void ValidateBackupBookmarks(SearchBackupBundle bundle)
    {
        if (bundle.Bookmarks == null)
            return;
        if (bundle.Bookmarks.Count > 100_000)
            throw new InvalidDataException("Backup contains too many bookmarks.");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (var index = bundle.Bookmarks.Count - 1; index >= 0; index--)
        {
            var bookmark = bundle.Bookmarks[index];
            if (bookmark == null || !WebViewPrivacyPolicyService.IsSafeTopLevelNavigationUrl(bookmark.Url))
            {
                bundle.Bookmarks.RemoveAt(index);
                continue;
            }

            if (string.IsNullOrWhiteSpace(bookmark.Id) || bookmark.Id.Length > 128 || !ids.Add(bookmark.Id))
            {
                do
                {
                    bookmark.Id = Guid.NewGuid().ToString("N")[..12];
                }
                while (!ids.Add(bookmark.Id));
            }

            bookmark.Title ??= string.Empty;
            if (string.IsNullOrWhiteSpace(bookmark.Folder))
                bookmark.Folder = "Bookmarks Bar";
        }
    }

    private static ImportedFolder GetOrCreateFolder(ImportedBookmarkResult result, string name)
    {
        var existing = result.Folders.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
            return existing;

        var created = new ImportedFolder { Name = name };
        result.Folders.Add(created);
        return created;
    }

    private static bool IsHttpOrFileUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return false;
        var trimmed = url.Trim();
        return (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("file://", StringComparison.OrdinalIgnoreCase)) &&
               WebViewPrivacyPolicyService.IsSafeTopLevelNavigationUrl(trimmed);
    }

    [GeneratedRegex(@"<H3[^>]*>(.*?)</H3>", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex H3FolderRegex();

    [GeneratedRegex(@"<A\s+[^>]*HREF=""([^""]+)""[^>]*>(.*?)</A>", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex AnchorRegex();
}
