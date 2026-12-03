using System.IO;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Text.Json.Serialization;
using SearchBrowser.Models;

namespace SearchBrowser.Services;

/// <summary>
/// Local-first portable JSON storage for settings, session state, history, and crash logs.
/// </summary>
public sealed class StorageService
{
    private static readonly Regex UrlPattern = new("(?:https?|file)://[^\\s<>\"']+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _logLock = new();
    public LocalRecoveryService Recovery { get; }

    public string DataDirectory { get; }
    public string ProfilesDirectory => Path.Combine(DataDirectory, "Profiles");
    public string FaviconCacheDirectory => Path.Combine(DataDirectory, "FaviconCache");
    public string FilterListsDirectory => Path.Combine(DataDirectory, "FilterLists");
    public string ExtensionsDirectory => Path.Combine(DataDirectory, "Extensions");
    public string SettingsPath => Path.Combine(DataDirectory, "settings.json");
    public string SessionPath => Path.Combine(DataDirectory, "session.json");
    public string SessionLockPath => Path.Combine(DataDirectory, "session.lock");
    public string HistoryPath => Path.Combine(DataDirectory, "history.json");
    public string BookmarksPath => Path.Combine(DataDirectory, "bookmarks.json");
    public string SyncConfigPath => Path.Combine(DataDirectory, "sync-config.json");
    public string DownloadsPath => Path.Combine(DataDirectory, "downloads.json");
    public string VaultPath => Path.Combine(DataDirectory, "vault.dat");
    public string CrashLogPath => Path.Combine(DataDirectory, "crash.log");
    public string StartupDiagnosticsPath => Path.Combine(DataDirectory, "startup-diagnostics.log");
    public string SiteDiagnosticsPath => Path.Combine(DataDirectory, "site-diagnostics.jsonl");
    public bool DataDirectoryAclApplied { get; private set; }

    public bool WasUncleanShutdown => File.Exists(SessionLockPath);

    public void MarkSessionStarted()
    {
        try
        {
            Directory.CreateDirectory(DataDirectory);
            File.WriteAllText(SessionLockPath, $"{Environment.ProcessId}|{DateTime.UtcNow:O}");
        }
        catch (Exception ex)
        {
            LogError("MarkSessionStarted", ex);
        }
    }

    public void MarkCleanShutdown()
    {
        try
        {
            if (File.Exists(SessionLockPath))
                File.Delete(SessionLockPath);
        }
        catch
        {
            // Ignore shutdown cleanup races
        }
    }

    public StorageService() : this(ResolveDefaultDataDirectory())
    {
    }

    public StorageService(string customDataDirectory)
    {
        DataDirectory = customDataDirectory;
        Directory.CreateDirectory(DataDirectory);
        RejectReparsePointsInDataRoot(DataDirectory);
        Recovery = new LocalRecoveryService(DataDirectory);
        Directory.CreateDirectory(ProfilesDirectory);
        Directory.CreateDirectory(FaviconCacheDirectory);
        Directory.CreateDirectory(FilterListsDirectory);
        Directory.CreateDirectory(ExtensionsDirectory);
        ProtectDataDirectory();
    }

    public static string ResolveDefaultDataDirectory()
    {
        var baseDir = AppContext.BaseDirectory;
        string? candidate = null;

        var current = new DirectoryInfo(baseDir);
        for (int i = 0; i < 6 && current != null; i++)
        {
            var dataDir = Path.Combine(current.FullName, "Data");
            var slnPath = Path.Combine(current.FullName, "SearchBrowser.sln");
            var readmePath = Path.Combine(current.FullName, "README.md");

            if (Directory.Exists(dataDir) || File.Exists(slnPath) || File.Exists(readmePath))
            {
                candidate = dataDir;
                break;
            }
            current = current.Parent;
        }

        candidate ??= Path.Combine(baseDir, "Data");

        if (CanWriteDirectory(candidate))
            return candidate;

        var fallback = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SearchBrowser",
            "Data");
        Directory.CreateDirectory(fallback);
        return fallback;
    }

    private static bool CanWriteDirectory(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            RejectReparsePointsInDataRoot(path);
            var probe = Path.Combine(path, $".write_probe_{Guid.NewGuid():N}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public AppSettings LoadSettings()
    {
        var loaded = LoadJson<AppSettings>(SettingsPath);
        bool hasLegacyFanboyCookieUrl = loaded?.FilterListSubscriptions?.Any(s =>
            s != null &&
            string.Equals(s.Id, "fanboy-cookie", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(s.Url?.Trim(), "https://secure.fanboy.co.nz/fanboy-cookiemonster.txt", StringComparison.OrdinalIgnoreCase)) == true;
        bool needsSave = loaded == null ||
                         loaded.SearchSuggestionConsentVersion < 1 ||
                         loaded.FilterListCatalogVersion < 1 ||
                         loaded.ShieldPolicyVersion < SiteShieldModeStore.CurrentMigrationVersion ||
                         hasLegacyFanboyCookieUrl;
        loaded = NormalizeSettings(loaded);

        if (needsSave)
            SaveSettings(loaded);

        return loaded;
    }

    public static AppSettings NormalizeSettings(AppSettings? settings)
    {
        var loaded = settings ?? new AppSettings();

        loaded.AdBlockAllowlist ??= [];
        loaded.CustomBlockedDomains ??= [];
        loaded.HttpAllowlist ??= [];
        var shortcuts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (loaded.CustomShortcuts != null)
        {
            foreach (var shortcut in loaded.CustomShortcuts)
            {
                if (!string.IsNullOrWhiteSpace(shortcut.Key) && !string.IsNullOrWhiteSpace(shortcut.Value))
                    shortcuts[shortcut.Key] = shortcut.Value;
            }
        }
        loaded.CustomShortcuts = shortcuts;

        var hiddenSelectors = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (loaded.HiddenSelectorsByHost != null)
        {
            foreach (var entry in loaded.HiddenSelectorsByHost)
            {
                if (string.IsNullOrWhiteSpace(entry.Key) || entry.Value == null)
                    continue;
                var sanitized = ElementZapperService.SanitizeSelectors(entry.Value);
                if (sanitized.Count > 0)
                    hiddenSelectors[entry.Key] = sanitized;
            }
        }
        loaded.HiddenSelectorsByHost = hiddenSelectors;
        loaded.SitePermissions = loaded.SitePermissions != null
            ? NormalizePermissions(loaded.SitePermissions)
            : new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        loaded.SiteFingerprintProtectionModes ??= new Dictionary<string, FingerprintProtectionMode>(StringComparer.OrdinalIgnoreCase);

        loaded.SiteSearchBangs = loaded.SiteSearchBangs?.Where(bang => bang != null).ToList() ?? [];
        if (loaded.SiteSearchBangs.Count == 0)
        {
            loaded.SiteSearchBangs = SearchEngineService.CreateDefaultBangs();
        }
        loaded.FilterListSubscriptions = loaded.FilterListSubscriptions?.Where(subscription => subscription != null).ToList() ?? [];
        if (loaded.FilterListSubscriptions.Count == 0)
        {
            loaded.FilterListSubscriptions = FilterListService.CreateDefaultSubscriptions();
        }
        else if (loaded.FilterListCatalogVersion < 1)
        {
            foreach (var defSub in FilterListService.CreateDefaultSubscriptions())
            {
                if (!loaded.FilterListSubscriptions.Any(s => string.Equals(s.Id, defSub.Id, StringComparison.OrdinalIgnoreCase)))
                    loaded.FilterListSubscriptions.Add(defSub);
            }
        }
        foreach (var sub in loaded.FilterListSubscriptions)
        {
            if (string.Equals(sub.Id, "fanboy-cookie", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(sub.Url?.Trim(), "https://secure.fanboy.co.nz/fanboy-cookiemonster.txt", StringComparison.OrdinalIgnoreCase))
            {
                sub.Url = "https://secure.fanboy.co.nz/fanboy-cookiemonster_ubo.txt";
            }
        }
        loaded.FilterListCatalogVersion = 1;

        loaded.TabSleepMinutes = Math.Clamp(loaded.TabSleepMinutes <= 0 ? 10 : loaded.TabSleepMinutes, 1, 120);
        loaded.SidebarWidth = Math.Clamp(loaded.SidebarWidth <= 0 ? 248 : loaded.SidebarWidth, 190, 420);
        if (string.IsNullOrWhiteSpace(loaded.Theme)) loaded.Theme = "Dark";
        if (string.IsNullOrWhiteSpace(loaded.SearchEngine)) loaded.SearchEngine = "DuckDuckGo";
        loaded.CustomSearchUrlTemplate ??= "https://duckduckgo.com/?q={query}";
        if (string.IsNullOrWhiteSpace(loaded.DefaultNewTabUrl)) loaded.DefaultNewTabUrl = "search://newtab";
        if (!string.Equals(loaded.PeekModifier, "Alt", StringComparison.OrdinalIgnoreCase))
            loaded.PeekModifier = "Shift";
        loaded.TrackingPreventionLevel = loaded.TrackingPreventionLevel?.Trim() switch
        {
            var l when string.Equals(l, "None", StringComparison.OrdinalIgnoreCase) => "None",
            var l when string.Equals(l, "Basic", StringComparison.OrdinalIgnoreCase) => "Basic",
            var l when string.Equals(l, "Strict", StringComparison.OrdinalIgnoreCase) => "Strict",
            _ => "Balanced"
        };
        loaded.CustomDohTemplate ??= string.Empty;
        loaded.EnableAnimations = true;

        if (loaded.SearchSuggestionConsentVersion < 1)
        {
            loaded.EnableSearchSuggestions = false;
            loaded.SearchSuggestionConsentVersion = 1;
        }

        if (loaded.SpellCheckDefaultVersion < 1)
        {
            loaded.SpellCheckingEnabled = false;
            loaded.SpellCheckDefaultVersion = 1;
        }

        SiteShieldModeStore.MigrateLegacySettings(loaded);
        FingerprintProtectionModeStore.NormalizeSettings(loaded);

        return loaded;
    }

    public bool SaveSettings(AppSettings settings) => SaveJsonAtomic(SettingsPath, settings);

    private static Dictionary<string, Dictionary<string, string>> NormalizePermissions(
        Dictionary<string, Dictionary<string, string>> raw)
    {
        var res = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in raw)
        {
            if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value == null) continue;
            var rules = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rule in kv.Value)
            {
                if (!string.IsNullOrWhiteSpace(rule.Key) && !string.IsNullOrWhiteSpace(rule.Value))
                    rules[rule.Key] = rule.Value;
            }
            res[kv.Key] = rules;
        }
        return res;
    }

    private void ProtectDataDirectory()
    {
        var timings = new List<string>();
        var totalTimer = Stopwatch.StartNew();

        void Measure(string operation, string path, Action action)
        {
            var timer = Stopwatch.StartNew();
            try
            {
                action();
            }
            finally
            {
                timer.Stop();
                var elapsedMs = timer.Elapsed.TotalMilliseconds.ToString("F2", CultureInfo.InvariantCulture);
                timings.Add($"{operation}\t{GetStartupTimingPath(path)}\t{elapsedMs} ms");
            }
        }

        try
        {
            Measure("CheckDataDirectory", DataDirectory, () =>
            {
                if ((File.GetAttributes(DataDirectory) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("The browser data directory cannot be a symbolic link or junction.");
            });

            SecurityIdentifier? userSid = null;
            SecurityIdentifier? systemSid = null;
            Measure("ResolveWindowsSids", DataDirectory, () =>
            {
                userSid = WindowsIdentity.GetCurrent().User
                    ?? throw new InvalidOperationException("The current Windows user SID is unavailable.");
                systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            });

            var currentUserSid = userSid ?? throw new InvalidOperationException("The current Windows user SID is unavailable.");
            var localSystemSid = systemSid ?? throw new InvalidOperationException("The Local System SID is unavailable.");

            Measure("ProtectDirectory", DataDirectory, () =>
                ProtectDirectory(DataDirectory, currentUserSid, localSystemSid));
            Measure("EnumerateAndProtectDirectories", DataDirectory, () =>
            {
                foreach (var path in Directory.EnumerateDirectories(DataDirectory))
                {
                    Measure("ProtectDirectory", path, () =>
                    {
                        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                            throw new InvalidDataException("Browser data folders cannot be symbolic links or junctions.");
                        ProtectDirectory(path, currentUserSid, localSystemSid);
                    });
                }
            });
            Measure("EnumerateAndProtectFiles", DataDirectory, () =>
            {
                foreach (var path in Directory.EnumerateFiles(DataDirectory))
                {
                    Measure("ProtectFile", path, () =>
                    {
                        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                            throw new InvalidDataException("Browser data files cannot be symbolic links.");
                        ProtectFile(path, currentUserSid, localSystemSid);
                    });
                }
            });

            DataDirectoryAclApplied = true;
        }
        catch (Exception ex)
        {
            LogError("ProtectDataDirectory", ex);
        }
        finally
        {
            totalTimer.Stop();
            var elapsedMs = totalTimer.Elapsed.TotalMilliseconds.ToString("F2", CultureInfo.InvariantCulture);
            timings.Add($"ProtectDataDirectory\t(root)\t{elapsedMs} ms");
            AppendStartupTimings(timings);
        }
    }

    private string GetStartupTimingPath(string path)
    {
        try
        {
            var relativePath = Path.GetRelativePath(DataDirectory, path);
            return relativePath == "."
                ? "(root)"
                : relativePath.Replace('\\', '/').Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
        }
        catch
        {
            return "(unresolved)";
        }
    }

    private void AppendStartupTimings(IEnumerable<string> timings)
    {
        try
        {
            var timestamp = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            var lines = timings.Select(timing => $"[{timestamp}] {timing}");
            lock (_logLock)
                File.AppendAllLines(StartupDiagnosticsPath, lines);
        }
        catch
        {
            // Diagnostics must never prevent data-folder protection or startup.
        }
    }

    private static void RejectReparsePointsInDataRoot(string dataDirectory)
    {
        if ((File.GetAttributes(dataDirectory) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("The browser data directory cannot be a symbolic link or junction.");

        foreach (var path in Directory.EnumerateDirectories(dataDirectory))
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Browser data folders cannot be symbolic links or junctions.");
        }

        foreach (var path in Directory.EnumerateFiles(dataDirectory))
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Browser data files cannot be symbolic links.");
        }
    }

    private static void ProtectDirectory(string path, SecurityIdentifier userSid, SecurityIdentifier systemSid)
    {
        var inheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        var directory = new DirectoryInfo(path);
        if (HasExpectedAccessRules(directory.GetAccessControl(), userSid, systemSid, inheritance))
            return;

        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(userSid, FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));
        directory.SetAccessControl(security);
    }

    private static void ProtectFile(string path, SecurityIdentifier userSid, SecurityIdentifier systemSid)
    {
        var file = new FileInfo(path);
        if (HasExpectedAccessRules(file.GetAccessControl(), userSid, systemSid, InheritanceFlags.None))
            return;

        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(userSid, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl, AccessControlType.Allow));
        file.SetAccessControl(security);
    }

    private static bool HasExpectedAccessRules(
        FileSystemSecurity security,
        SecurityIdentifier userSid,
        SecurityIdentifier systemSid,
        InheritanceFlags inheritance)
    {
        if (!security.AreAccessRulesProtected)
            return false;

        var rules = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .OfType<FileSystemAccessRule>()
            .ToArray();

        return rules.Length == 2 &&
               rules.All(rule => rule.AccessControlType == AccessControlType.Allow &&
                                 rule.FileSystemRights == FileSystemRights.FullControl &&
                                 rule.InheritanceFlags == inheritance &&
                                 rule.PropagationFlags == PropagationFlags.None &&
                                 !rule.IsInherited) &&
               rules.Any(rule => rule.IdentityReference.Equals(userSid)) &&
               rules.Any(rule => rule.IdentityReference.Equals(systemSid));
    }

    public SessionState LoadSession()
    {
        var session = LoadJson<SessionState>(SessionPath) ?? CreateDefaultSession();
        var spaces = session.Spaces?.Where(space => space != null).ToList() ?? [];

        if (spaces.Count == 0)
        {
            session = CreateDefaultSession();
            spaces = session.Spaces.ToList();
        }

        var spaceIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var profileFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tabIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var space in spaces)
        {
            NormalizeSpaceIdentity(space, spaceIds, profileFolders);

            space.Folders ??= [];
            space.Tabs ??= [];
            space.SplitTabIds ??= [];
            space.Folders = new ObservableCollection<TabFolder>(space.Folders.Where(folder => folder != null));
            space.Tabs = new ObservableCollection<BrowserTab>(space.Tabs.Where(tab => tab != null));

            foreach (var tab in space.Tabs)
            {
                if (string.IsNullOrWhiteSpace(tab.Id) || !tabIds.Add(tab.Id))
                {
                    do { tab.Id = Guid.NewGuid().ToString("N"); }
                    while (!tabIds.Add(tab.Id));
                }
            }

            var folderIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var folder in space.Folders)
            {
                if (string.IsNullOrWhiteSpace(folder.Id) || !folderIds.Add(folder.Id))
                {
                    do { folder.Id = Guid.NewGuid().ToString("N"); }
                    while (!folderIds.Add(folder.Id));
                }
            }

            var validFolderIds = new HashSet<string>(folderIds, StringComparer.Ordinal);
            foreach (var tab in space.Tabs)
            {
                if (!string.IsNullOrEmpty(tab.FolderId) && !validFolderIds.Contains(tab.FolderId))
                    tab.FolderId = null;
            }

            if (space.Tabs.Count == 0)
            {
                var tab = new BrowserTab { SpaceId = space.Id };
                space.Tabs.Add(tab);
                space.ActiveTabId = tab.Id;
            }
            else if (string.IsNullOrEmpty(space.ActiveTabId) || space.Tabs.All(t => t.Id != space.ActiveTabId))
            {
                space.ActiveTabId = space.Tabs[0].Id;
            }

            space.SplitTabIds = space.SplitTabIds
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Where(id => space.Tabs.Any(t => t.Id == id))
                .Distinct()
                .Take(4)
                .ToList();

            space.RefreshViews();
        }

        session.Spaces = new ObservableCollection<Space>(spaces);

        if (string.IsNullOrEmpty(session.ActiveSpaceId) || session.Spaces.All(s => s.Id != session.ActiveSpaceId))
        {
            session.ActiveSpaceId = session.Spaces[0].Id;
        }

        foreach (var space in session.Spaces)
        {
            space.IsActive = string.Equals(space.Id, session.ActiveSpaceId, StringComparison.Ordinal);
        }

        if (!double.IsFinite(session.WindowWidth) || session.WindowWidth < 600) session.WindowWidth = 1360;
        if (!double.IsFinite(session.WindowHeight) || session.WindowHeight < 420) session.WindowHeight = 860;
        if (session.WindowLeft is double l && !double.IsFinite(l)) session.WindowLeft = null;
        if (session.WindowTop is double t && !double.IsFinite(t)) session.WindowTop = null;

        return session;
    }

    internal static void NormalizeSpaceIdentity(
        Space space,
        HashSet<string> spaceIds,
        HashSet<string> profileFolders)
    {
        if (!IsSafeSpaceId(space.Id) || !spaceIds.Add(space.Id))
        {
            do { space.Id = Guid.NewGuid().ToString("N"); }
            while (!spaceIds.Add(space.Id));
        }

        if (!Space.IsSafeProfileFolder(space.ProfileFolderName) ||
            space.ProfileFolderName.StartsWith("_private_host", StringComparison.OrdinalIgnoreCase) ||
            !profileFolders.Add(space.ProfileFolderName))
        {
            space.ProfileFolderName = Space.SanitizeProfileFolder(space.Name, space.Id);
            while (!profileFolders.Add(space.ProfileFolderName))
                space.ProfileFolderName = $"space_{Guid.NewGuid():N}";
        }
    }

    internal static bool IsSafeSpaceId(string? id) =>
        !string.IsNullOrWhiteSpace(id) &&
        id.Length <= 128 &&
        !id.Equals("__private_host__", StringComparison.OrdinalIgnoreCase) &&
        id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-');

    public bool SaveSession(SessionState session) => SaveJsonAtomic(SessionPath, session);

    public List<HistoryEntry> LoadHistory()
    {
        var list = LoadJson<List<HistoryEntry>>(HistoryPath) ?? [];
        return list.OrderByDescending(h => h.VisitedUtc).Take(5000).ToList();
    }

    public void SaveHistory(IEnumerable<HistoryEntry> entries)
    {
        var trimmed = entries
            .OrderByDescending(h => h.VisitedUtc)
            .Take(5000)
            .ToList();
        SaveJsonAtomic(HistoryPath, trimmed);
    }

    public List<BookmarkItem> LoadBookmarks()
    {
        var list = LoadJson<List<BookmarkItem>>(BookmarksPath);
        if (list == null || IsDefaultOldBookmarkSet(list))
        {
            var defaults = GetDefaultBookmarks();
            SaveBookmarks(defaults);
            return defaults;
        }

        var filtered = list
            .Where(b => b != null && WebViewPrivacyPolicyService.IsSafeTopLevelNavigationUrl(b.Url))
            .ToList();
        if (filtered.Count != list.Count)
            SaveBookmarks(filtered);
        return filtered;
    }

    private static bool IsDefaultOldBookmarkSet(List<BookmarkItem> list)
    {
        if (list.Count == 4 &&
            list.Any(b => b.Title == "GitHub" || b.Url.Contains("github.com")) &&
            list.Any(b => b.Title == "DuckDuckGo" || b.Url.Contains("duckduckgo.com")) &&
            list.Any(b => b.Title == "Wikipedia" || b.Url.Contains("wikipedia.org")) &&
            list.Any(b => b.Title == "Hacker News" || b.Url.Contains("ycombinator.com")))
        {
            return true;
        }
        return false;
    }

    public static List<BookmarkItem> GetDefaultBookmarks()
    {
        return
        [
            new() { Title = "UseAnimations", Url = "https://useanimations.com", Folder = "Bookmarks Bar" },
            new() { Title = "Getloaf", Url = "https://getloaf.io", Folder = "Bookmarks Bar" },
            new() { Title = "Lordicon", Url = "https://lordicon.com", Folder = "Bookmarks Bar" },
            new() { Title = "Flaticon", Url = "https://www.flaticon.com/animated-icons", Folder = "Bookmarks Bar" },
            new() { Title = "LottieFiles", Url = "https://lottiefiles.com/featured", Folder = "Bookmarks Bar" },
            new() { Title = "Icons8", Url = "https://icons8.com/animated-icons", Folder = "Bookmarks Bar" }
        ];
    }

    public bool SaveBookmarks(IEnumerable<BookmarkItem> bookmarks)
    {
        return SaveJsonAtomic(BookmarksPath, bookmarks.ToList());
    }

    public static string GenerateNetscapeBookmarksHtml(IEnumerable<BookmarkItem> bookmarks)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("<!DOCTYPE NETSCAPE-Bookmark-file-1>");
        sb.AppendLine("<!-- This is an automatically generated file. -->");
        sb.AppendLine("<META HTTP-EQUIV=\"Content-Type\" CONTENT=\"text/html; charset=UTF-8\">");
        sb.AppendLine("<TITLE>Bookmarks</TITLE>");
        sb.AppendLine("<H1>Bookmarks</H1>");
        sb.AppendLine("<DL><p>");

        var grouped = bookmarks.GroupBy(b => string.IsNullOrWhiteSpace(b.Folder) ? "Bookmarks Bar" : b.Folder);
        foreach (var group in grouped)
        {
            sb.AppendLine($"    <DT><H3 ADD_DATE=\"{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}\">{System.Net.WebUtility.HtmlEncode(group.Key)}</H3>");
            sb.AppendLine("    <DL><p>");
            foreach (var bm in group)
            {
                var epoch = new DateTimeOffset(bm.CreatedUtc).ToUnixTimeSeconds();
                sb.AppendLine($"        <DT><A HREF=\"{System.Net.WebUtility.HtmlEncode(bm.Url)}\" ADD_DATE=\"{epoch}\">{System.Net.WebUtility.HtmlEncode(bm.Title)}</A>");
            }
            sb.AppendLine("    </DL><p>");
        }

        sb.AppendLine("</DL><p>");
        return sb.ToString();
    }

    public void ExportBookmarksHtml(string filePath, IEnumerable<BookmarkItem> bookmarks)
    {
        var html = GenerateNetscapeBookmarksHtml(bookmarks);
        File.WriteAllText(filePath, html, System.Text.Encoding.UTF8);
    }

    public List<DownloadItem> LoadDownloads()
    {
        var list = LoadJson<List<DownloadItem>>(DownloadsPath) ?? [];
        foreach (var item in list)
        {
            if (item.State is DownloadState.InProgress or DownloadState.Paused)
                item.State = DownloadState.Interrupted;
        }
        return list.OrderByDescending(d => d.StartedUtc).Take(200).ToList();
    }

    public void SaveDownloads(IEnumerable<DownloadItem> downloads)
    {
        var list = downloads.OrderByDescending(d => d.StartedUtc).Take(200).ToList();
        SaveJsonAtomic(DownloadsPath, list);
    }

    public void LogError(string context, Exception ex)
    {
        try
        {
            var safeContext = RedactUrls(context);
            var safeException = RedactUrls(ex.ToString());
            lock (_logLock)
            {
                var line = $"[{DateTime.UtcNow:O}] [{safeContext}] {safeException}{Environment.NewLine}{new string('-', 60)}{Environment.NewLine}";
                File.AppendAllText(CrashLogPath, line);
            }
        }
        catch
        {
            // Swallow secondary logging failures
        }
    }

    private static string RedactUrls(string value) => UrlPattern.Replace(value, "[URL redacted]");

    public static SessionState CreateDefaultSession()
    {
        var personalSpace = new Space
        {
            Id = "personal",
            Name = "Personal",
            Icon = "✦",
            AccentHex = "#A1A1AA",
            ProfileFolderName = "space_personal"
        };
        var personalTab = new BrowserTab { SpaceId = personalSpace.Id };
        personalSpace.Tabs.Add(personalTab);
        personalSpace.ActiveTabId = personalTab.Id;
        personalSpace.IsActive = true;
        personalSpace.RefreshViews();

        var workSpace = new Space
        {
            Id = "work",
            Name = "Work",
            Icon = "⚡",
            AccentHex = "#60A5FA",
            ProfileFolderName = "space_work"
        };
        var workTab = new BrowserTab { SpaceId = workSpace.Id };
        workSpace.Tabs.Add(workTab);
        workSpace.ActiveTabId = workTab.Id;
        workSpace.RefreshViews();

        return new SessionState
        {
            Spaces = [personalSpace, workSpace],
            ActiveSpaceId = personalSpace.Id
        };
    }

    private T? LoadJson<T>(string path)
    {
        try
        {
            if (!File.Exists(path))
                return default;

            var json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json))
                return default;

            return JsonSerializer.Deserialize<T>(json, JsonOptions);
        }
        catch (Exception ex)
        {
            LogError($"LoadJson({Path.GetFileName(path)})", ex);
            return default;
        }
    }

    private bool SaveJsonAtomic<T>(string path, T data)
    {
        string? tmp = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            tmp = $"{path}.{Guid.NewGuid():N}.tmp";
            var json = JsonSerializer.Serialize(data, JsonOptions);
            CaptureRecoveryBeforeReplace(path, json);
            File.WriteAllText(tmp, json);
            const int maxMoveAttempts = 3;
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(tmp, path, overwrite: true);
                    break;
                }
                catch (Exception ex) when (attempt < maxMoveAttempts &&
                                           (ex is UnauthorizedAccessException or IOException))
                {
                    Thread.Sleep(25 * attempt);
                }
            }
            tmp = null;
            return true;
        }
        catch (Exception ex)
        {
            LogError($"SaveJsonAtomic({Path.GetFileName(path)})", ex);
            return false;
        }
        finally
        {
            if (tmp != null)
            {
                try
                {
                    File.Delete(tmp);
                }
                catch (Exception ex)
                {
                    LogError($"SaveJsonAtomic cleanup ({Path.GetFileName(path)})", ex);
                }
            }
        }
    }

    private void CaptureRecoveryBeforeReplace(string path, string nextJson)
    {
        var fullPath = Path.GetFullPath(path);
        RecoveryDataKind? kind =
            string.Equals(fullPath, Path.GetFullPath(SettingsPath), StringComparison.OrdinalIgnoreCase) ? RecoveryDataKind.Settings :
            string.Equals(fullPath, Path.GetFullPath(SessionPath), StringComparison.OrdinalIgnoreCase) ? RecoveryDataKind.Session :
            string.Equals(fullPath, Path.GetFullPath(BookmarksPath), StringComparison.OrdinalIgnoreCase) ? RecoveryDataKind.Bookmarks :
            null;
        if (kind == null || !File.Exists(path))
            return;

        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Recovery source files cannot be symbolic links or junctions.");
            if (!string.Equals(File.ReadAllText(path), nextJson, StringComparison.Ordinal))
                Recovery.Capture(kind.Value);
        }
        catch (Exception ex)
        {
            LogError("CaptureRecoveryBeforeReplace", ex);
        }
    }
}
