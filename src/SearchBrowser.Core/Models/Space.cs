using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace SearchBrowser.Models;

/// <summary>
/// Isolated workspace with its own tabs, folders, pinned items, and WebView2 profile directory.
/// </summary>
public sealed class Space : ObservableObject
{
    private string _id = Guid.NewGuid().ToString("N");
    private string _name = "Personal";
    private string _icon = "✦";
    private string _accentHex = "#A1A1AA";
    private string _profileFolderName = "space_personal";
    private string _proxyServer = string.Empty;
    private string? _activeTabId;
    private bool _isActive;

    public string Id
    {
        get => _id;
        set => SetProperty(ref _id, value);
    }

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, string.IsNullOrWhiteSpace(value) ? "Space" : value);
    }

    public string Icon
    {
        get => _icon;
        set => SetProperty(ref _icon, string.IsNullOrWhiteSpace(value) ? "✦" : value);
    }

    public string AccentHex
    {
        get => _accentHex;
        set => SetProperty(ref _accentHex, string.IsNullOrWhiteSpace(value) ? "#A1A1AA" : value);
    }

    public string ProfileFolderName
    {
        get => _profileFolderName;
        set => SetProperty(ref _profileFolderName, value);
    }

    public string ProxyServer
    {
        get => _proxyServer;
        set => SetProperty(ref _proxyServer, value?.Trim() ?? string.Empty);
    }

    public ObservableCollection<TabFolder> Folders { get; set; } = [];

    public ObservableCollection<BrowserTab> Tabs { get; set; } = [];

    public string? ActiveTabId
    {
        get => _activeTabId;
        set => SetProperty(ref _activeTabId, value);
    }

    public List<string> SplitTabIds { get; set; } = [];

    [JsonIgnore]
    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }

    [JsonIgnore]
    public ObservableCollection<BrowserTab> PinnedTabs { get; } = [];

    [JsonIgnore]
    public ObservableCollection<BrowserTab> RegularTabs { get; } = [];

    [JsonIgnore]
    public bool HasPinnedTabs => PinnedTabs.Count > 0;

    /// <summary>
    /// Fast-path to update tab active and split view flags without touching collections or destroying item containers.
    /// </summary>
    public void UpdateActiveFlags()
    {
        var splitSet = new HashSet<string>(SplitTabIds);
        foreach (var tab in Tabs)
        {
            tab.IsActive = string.Equals(tab.Id, ActiveTabId, StringComparison.Ordinal);
            tab.IsInSplitView = splitSet.Count > 1 && splitSet.Contains(tab.Id);
        }
    }

    /// <summary>
    /// Recomputes PinnedTabs, Folder.Tabs, RegularTabs, and tab active/split flags from Tabs while preserving item containers.
    /// </summary>
    public void RefreshViews()
    {
        var validFolderIds = new HashSet<string>(Folders.Select(f => f.Id));

        var desiredPinned = new List<BrowserTab>();
        var desiredRegular = new List<BrowserTab>();
        var desiredByFolder = new Dictionary<string, List<BrowserTab>>();
        foreach (var folder in Folders)
        {
            desiredByFolder[folder.Id] = new List<BrowserTab>();
        }

        var splitSet = new HashSet<string>(SplitTabIds);
        foreach (var tab in Tabs)
        {
            tab.SpaceId = Id;
            tab.IsActive = string.Equals(tab.Id, ActiveTabId, StringComparison.Ordinal);
            tab.IsInSplitView = splitSet.Count > 1 && splitSet.Contains(tab.Id);

            if (!string.IsNullOrEmpty(tab.FolderId) && validFolderIds.Contains(tab.FolderId))
            {
                desiredByFolder[tab.FolderId].Add(tab);
            }
            else
            {
                if (!string.IsNullOrEmpty(tab.FolderId))
                    tab.FolderId = null;

                if (tab.IsPinned)
                    desiredPinned.Add(tab);
                else
                    desiredRegular.Add(tab);
            }
        }

        SyncList(PinnedTabs, desiredPinned);
        SyncList(RegularTabs, desiredRegular);
        foreach (var folder in Folders)
        {
            SyncList(folder.Tabs, desiredByFolder[folder.Id]);
        }

        OnPropertyChanged(nameof(HasPinnedTabs));
    }

    private static void SyncList<T>(System.Collections.ObjectModel.ObservableCollection<T> collection, List<T> desired) where T : class
    {
        if (collection.Count == desired.Count)
        {
            bool identical = true;
            for (int i = 0; i < desired.Count; i++)
            {
                if (!ReferenceEquals(collection[i], desired[i]))
                {
                    identical = false;
                    break;
                }
            }
            if (identical) return;
        }

        for (int i = collection.Count - 1; i >= 0; i--)
        {
            if (!desired.Contains(collection[i]))
                collection.RemoveAt(i);
        }

        for (int i = 0; i < desired.Count; i++)
        {
            var item = desired[i];
            int currentIdx = collection.IndexOf(item);
            if (currentIdx < 0)
            {
                collection.Insert(i, item);
            }
            else if (currentIdx != i)
            {
                collection.Move(currentIdx, i);
            }
        }
    }

    public static string SanitizeProfileFolder(string name, string id)
    {
        var clean = new string((name ?? string.Empty)
            .Trim()
            .ToLowerInvariant()
            .Take(64)
            .Select(ch => char.IsAsciiLetterOrDigit(ch) ? ch : '_')
            .ToArray())
            .Trim('_');
        if (string.IsNullOrEmpty(clean))
            clean = "space";
        var shortId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id ?? string.Empty)))[..12]
            .ToLowerInvariant();
        return $"space_{clean}_{shortId}";
    }

    public static bool IsSafeProfileFolder(string? folderName) =>
        !string.IsNullOrWhiteSpace(folderName) && folderName.Length <= 120 &&
        folderName.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-') &&
        !IsReservedWindowsName(folderName);

    private static bool IsReservedWindowsName(string value) =>
        value.Equals("CON", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("AUX", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
        (value.Length == 4 && value[3] is >= '1' and <= '9' &&
         (value.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
          value.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)));
}
