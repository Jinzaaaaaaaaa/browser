using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using SearchBrowser.Helpers;
using SearchBrowser.Models;
using SearchBrowser.Services;

namespace SearchBrowser.Views;

public sealed class ShortcutRowItem
{
    public string ActionId { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public string GestureLabel { get; init; } = string.Empty;
}

public sealed class ExtensionRowItem
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public bool IsEnabled { get; init; }
    public string PermissionSummary { get; init; } = string.Empty;
    public string ToggleLabel => IsEnabled ? "Disable" : "Enable";
}

public sealed class CookieDomainRow
{
    public string Domain { get; init; } = string.Empty;
    public int Count { get; init; }
    public string Summary => $"{Count} cookie{(Count == 1 ? "" : "s")}";
    public List<CoreWebView2Cookie> Cookies { get; init; } = [];
}

public sealed class SettingsSearchEntry
{
    public string Title { get; init; } = string.Empty;
    public string Subtitle { get; init; } = string.Empty;
    public string Section { get; init; } = string.Empty;
    public string SectionLabel { get; init; } = string.Empty;
    public string Keywords { get; init; } = string.Empty;
}

public partial class SettingsHistoryWindow : Window
{
    private readonly App _app;
    private readonly BrowserSyncService _syncService;
    private readonly bool _isPrivate;
    private readonly Func<Task>? _clearSpaceBrowsingDataAsync;
    private readonly Func<Task<CoreWebView2Profile?>>? _ensureActiveProfileAsync;
    private readonly Space _activeSpace;
    private bool _initializing = true;
    private string? _capturingActionId;
    private string _currentSection = "General";
    private List<CookieDomainRow> _allCookieRows = [];
    private AppUpdateService.ReleaseCheckResult? _latestReleaseResult;
    private readonly List<SettingsSearchEntry> _searchIndex;

    public event EventHandler<string>? OpenUrlRequested;
    public event EventHandler<(string Title, ImportedBookmarkResult Data, bool CreateNewSpace)>? ImportBookmarksRequested;
    public event Func<SearchBackupBundle, IReadOnlyList<RecoverySnapshot>, bool>? RestoreBackupRequested;
    public event EventHandler<RecoveryDataKind>? RecoverySnapshotRestoredRequested;
    public event EventHandler<VaultCredential>? AutofillCredentialRequested;
    public event EventHandler? OpenTaskManagerRequested;
    public event EventHandler? SettingsUpdated;

    public SettingsHistoryWindow(
        App app,
        Window owner,
        Space activeSpace,
        string initialSection = "General",
        Func<Task>? clearSpaceBrowsingDataAsync = null,
        Func<Task<CoreWebView2Profile?>>? ensureActiveProfileAsync = null,
        bool isPrivate = false)
    {
        InitializeComponent();
        _app = app;
        _syncService = new BrowserSyncService(app.Storage);
        _isPrivate = isPrivate;
        Owner = owner;
        _activeSpace = activeSpace;
        _clearSpaceBrowsingDataAsync = clearSpaceBrowsingDataAsync;
        _ensureActiveProfileAsync = ensureActiveProfileAsync;
        _searchIndex = BuildSettingsSearchIndex();

        LoadValues();
        ShowSection(initialSection);
        _initializing = false;

        Loaded += async (_, _) =>
        {
            Win32WindowHelper.ApplyWindowChromeEffects(this, _app.IsDarkTheme);
            AnimationHelper.AnimateEntrance(SettingsRootBorder, fromY: 8, fromScale: 0.985, ms: 165);
            RefreshRecoverySnapshots();
            if (initialSection == "Extensions")
                await RefreshExtensionsAsync();
            else if (initialSection == "Privacy")
                await RefreshCookiesAsync();
        };
    }

    private void LoadValues()
    {
        UpdateThemeButtons();
        UpdateLayoutButtons();
        UpdatePeekButtons();

        ShowBookmarksBarCheck.IsChecked = _app.Settings.ShowBookmarksBar;
        CenterAddressBarCheck.IsChecked = _app.Settings.CenterAddressBar;
        RoundedContentFrameCheck.IsChecked = _app.Settings.RoundedContentFrame;
        ShowNewTabClockCheck.IsChecked = _app.Settings.ShowNewTabClock;
        SpellCheckingCheck.IsChecked = _app.Settings.SpellCheckingEnabled;

        foreach (ComboBoxItem item in SearchEngineCombo.Items)
        {
            if (string.Equals(item.Content?.ToString(), _app.Settings.SearchEngine, StringComparison.OrdinalIgnoreCase))
            {
                SearchEngineCombo.SelectedItem = item;
                break;
            }
        }
        if (SearchEngineCombo.SelectedIndex < 0)
            SearchEngineCombo.SelectedIndex = 0;

        CustomEngineBox.Text = _app.Settings.CustomSearchUrlTemplate;
        bool showCustom = string.Equals(_app.Settings.SearchEngine, "Custom", StringComparison.OrdinalIgnoreCase);
        bool wasVisible = CustomEnginePanel.Visibility == Visibility.Visible;
        CustomEnginePanel.Visibility = showCustom ? Visibility.Visible : Visibility.Collapsed;
        if (showCustom && !wasVisible)
            AnimationHelper.AnimateEntrance(CustomEnginePanel, fromY: 6, fromScale: 1.0, ms: 180);
        SearchSuggestionsCheck.IsChecked = _app.Settings.EnableSearchSuggestions;
        RefreshSuggestionDisclosure();

        RefreshBangsList();

        MemorySaverCheck.IsChecked = _app.Settings.MemorySaverEnabled;
        SleepMinutesBox.Text = _app.Settings.TabSleepMinutes.ToString();
        RefreshDefaultBrowserStatus();
        RefreshVersionAndUpdateInfo();

        RestoreSessionCheck.IsChecked = _app.Settings.RestoreSessionOnStart;
        DataPathText.Text = _app.Storage.DataDirectory;
        RestoreBackupButton.IsEnabled = !_isPrivate;
        RestoreRecoverySnapshotButton.IsEnabled = false;
        SyncSettingsBorder.Visibility = _isPrivate ? Visibility.Collapsed : Visibility.Visible;
        LoadSyncConfiguration();
        StorageProtectionText.Text = _app.Storage.DataDirectoryAclApplied
            ? "Folder access is restricted to this Windows account and SYSTEM."
            : "Warning: Windows could not restrict this folder. Local browser data may be accessible to other accounts. See crash.log.";
        StorageProtectionText.Foreground = (Brush)FindResource(
            _app.Storage.DataDirectoryAclApplied ? "BadgeGreenBrush" : "DangerBrush");

        AdBlockCheck.IsChecked = _app.Settings.AdBlockEnabled;
        TrackerBlockCheck.IsChecked = _app.Settings.TrackerBlockEnabled;
        StripTrackingCheck.IsChecked = _app.Settings.StripTrackingParams;
        HttpsOnlyCheck.IsChecked = _app.Settings.HttpsOnlyMode;
        CookieBannersCheck.IsChecked = _app.Settings.BlockCookieBanners;
        SiteDiagnosticsCheck.IsChecked = _app.Settings.SiteDiagnosticsEnabled;
        SiteDiagnosticsPathText.Text = $"Local log: {_app.Storage.SiteDiagnosticsPath}";
        TotalBlockedText.Text = $"{_app.Session.TotalAdsBlocked:N0} ads & trackers blocked";

        SelectComboByText(TrackingPreventionCombo, _app.Settings.TrackingPreventionLevel, fallbackIndex: 0);
        SendGpcCheck.IsChecked = _app.Settings.SendGlobalPrivacyControl;
        SendDntCheck.IsChecked = _app.Settings.SendDoNotTrack;
        StripRefererCheck.IsChecked = _app.Settings.StripCrossSiteReferer;
        WebRtcProtectionCheck.IsChecked = _app.Settings.WebRtcIpLeakProtection;
        HardenChromiumCheck.IsChecked = _app.Settings.HardenChromiumFlags;
        AutoUpdateFiltersCheck.IsChecked = _app.Settings.AutoUpdateFilterLists;
        RemoteFaviconsCheck.IsChecked = _app.Settings.EnableRemoteFavicons;

        LoadDohSelection(_app.Settings.CustomDohTemplate);

        ClearCookiesOnExitCheck.IsChecked = _app.Settings.ClearCookiesOnExit;
        ClearCacheOnExitCheck.IsChecked = _app.Settings.ClearCacheOnExit;
        ClearHistoryOnExitCheck.IsChecked = _app.Settings.ClearHistoryOnExit;

        RefreshFilterSubscriptions();
        RefreshPermissionsList();
        RefreshZappedHosts();
        RefreshBlockLists();

        PasswordAutosaveCheck.IsChecked = _app.Settings.PasswordAutosaveEnabled;
        GeneralAutofillCheck.IsChecked = _app.Settings.GeneralAutofillEnabled;
        RefreshVaultList();

        RefreshDetectedBrowsers();
        RefreshHistoryList(string.Empty);

        DownloadsListBox.ItemsSource = _app.Downloads;
        DownloadsEmptyText.Visibility = _app.Downloads.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        RefreshShortcutsList();
    }

    private static List<SettingsSearchEntry> BuildSettingsSearchIndex() =>
    [
        new() { Title = "Theme", Subtitle = "Switch between dark slate and light daylight surfaces", Section = "General", SectionLabel = "General", Keywords = "dark light theme color appearance" },
        new() { Title = "Navigation layout", Subtitle = "Choose between a top tab strip or a vertical sidebar", Section = "General", SectionLabel = "General", Keywords = "sidebar top bar tabs layout" },
        new() { Title = "Centered address bar", Subtitle = "Center the address and search prompt inside the toolbar", Section = "General", SectionLabel = "General", Keywords = "centered address bar omnibox url" },
        new() { Title = "Rounded content frame", Subtitle = "Show a subtle rounded border around web pages in Top Bar mode", Section = "General", SectionLabel = "General", Keywords = "rounded frame border content stage" },
        new() { Title = "Show clock & greeting on New Tab", Subtitle = "Display the live clock, date, and greeting above the search box", Section = "General", SectionLabel = "General", Keywords = "new tab clock date greeting" },
        new() { Title = "Spell checking in web text fields", Subtitle = "Highlight misspelled words inside text inputs and rich editors across websites", Section = "General", SectionLabel = "General", Keywords = "spell check spelling underline typing facebook" },
        new() { Title = "Link Peek shortcut", Subtitle = "Hold modifier while clicking any link to preview in an overlay card", Section = "General", SectionLabel = "General", Keywords = "peek shift alt click preview" },
        new() { Title = "On startup & data", Subtitle = "Restore spaces and open tabs on launch, or open local data folder", Section = "General", SectionLabel = "General", Keywords = "startup restore session data folder" },
        new() { Title = "Default browser", Subtitle = "Register or unregister Search Browser as Windows default HTTP/HTTPS handler", Section = "General", SectionLabel = "General", Keywords = "default browser windows register" },
        new() { Title = "About & updates", Subtitle = "Check version, upstream repository updates, or rebuild from source", Section = "General", SectionLabel = "General", Keywords = "about version updates rebuild" },
        new() { Title = "Default search engine", Subtitle = "Choose Google, DuckDuckGo, Bing, Brave, Kagi, or a custom search template", Section = "Search", SectionLabel = "Search Engine", Keywords = "search engine google duckduckgo bing brave kagi custom" },
        new() { Title = "Live search suggestions", Subtitle = "Cookieless autocomplete while typing", Section = "Search", SectionLabel = "Search Engine", Keywords = "suggestions autocomplete search" },
        new() { Title = "Quick site bangs", Subtitle = "Add or customize @keyword site search shortcuts", Section = "Search", SectionLabel = "Search Engine", Keywords = "bangs shortcuts @gh @yt @w" },
        new() { Title = "Ad & Tracker Shield", Subtitle = "Block ads, trackers, cookie banners, HTTPS-Only mode, and URL tracking params", Section = "Privacy", SectionLabel = "Privacy & Security", Keywords = "adblock tracker shield https cookie banner utm" },
        new() { Title = "Site diagnostics", Subtitle = "Opt-in local log for blocked requests, failed loads, and console warnings", Section = "Privacy", SectionLabel = "Privacy & Security", Keywords = "diagnostics site failure blocked request console warning error log" },
        new() { Title = "Network & tracking hardening", Subtitle = "Tracking Prevention, Sec-GPC, DNT, Referer stripping, WebRTC, and DoH DNS", Section = "Privacy", SectionLabel = "Privacy & Security", Keywords = "privacy gpc dnt referer webrtc doh dns" },
        new() { Title = "Clear data on exit", Subtitle = "Automatically clear cookies, cache, or browsing history when exiting", Section = "Privacy", SectionLabel = "Privacy & Security", Keywords = "clear exit cookies cache history" },
        new() { Title = "Cookie Manager", Subtitle = "Inspect and delete stored site cookies for the active Space", Section = "Privacy", SectionLabel = "Privacy & Security", Keywords = "cookies manager domain delete" },
        new() { Title = "Filter list subscriptions", Subtitle = "Manage EasyList, EasyPrivacy, and custom filter lists", Section = "Privacy", SectionLabel = "Privacy & Security", Keywords = "filter lists easylist ublock" },
        new() { Title = "Per-site permissions & allowlist", Subtitle = "Manage camera, mic, notifications, hidden elements, and custom block/allow domains", Section = "Privacy", SectionLabel = "Privacy & Security", Keywords = "permissions camera mic notifications allowlist blocklist zap" },
        new() { Title = "Memory Saver", Subtitle = "Sleep inactive background tabs and open Task Manager", Section = "Performance", SectionLabel = "Performance", Keywords = "memory saver sleep inactive tabs task manager" },
        new() { Title = "Passwords & Vault", Subtitle = "Autofill settings and DPAPI user-encrypted credential vault", Section = "Passwords", SectionLabel = "Passwords", Keywords = "passwords autofill vault dpapi credentials" },
        new() { Title = "Extensions", Subtitle = "Install Chrome Web Store or unpacked extensions per Space", Section = "Extensions", SectionLabel = "Extensions", Keywords = "extensions crx unpacked chrome store" },
        new() { Title = "Bookmarks Manager", Subtitle = "Search, organize, add, delete, and import or export HTML bookmarks", Section = "Bookmarks", SectionLabel = "Bookmarks", Keywords = "bookmarks favorites urls html export import" },
        new() { Title = "History", Subtitle = "Search or clear local browsing history", Section = "History", SectionLabel = "History", Keywords = "history visited pages clear" },
        new() { Title = "Downloads", Subtitle = "View, pause, resume, or open downloaded files", Section = "Downloads", SectionLabel = "Downloads", Keywords = "downloads files pause resume" },
        new() { Title = "Import & Backup", Subtitle = "Import bookmarks from other browsers or export/restore JSON backups", Section = "Import", SectionLabel = "Import & Backup", Keywords = "import bookmarks html export backup restore" },
        new() { Title = "Keyboard Shortcuts", Subtitle = "View and remap browser keyboard shortcuts", Section = "Shortcuts", SectionLabel = "Shortcuts", Keywords = "shortcuts keybindings hotkeys remap" }
    ];

    private void ApplyPanelVisibility(string? visibleSection)
    {
        GeneralPanel.Visibility = visibleSection == "General" ? Visibility.Visible : Visibility.Collapsed;
        SearchPanel.Visibility = visibleSection == "Search" ? Visibility.Visible : Visibility.Collapsed;
        PrivacyPanel.Visibility = visibleSection == "Privacy" ? Visibility.Visible : Visibility.Collapsed;
        PerformancePanel.Visibility = visibleSection == "Performance" ? Visibility.Visible : Visibility.Collapsed;
        ExtensionsPanel.Visibility = visibleSection == "Extensions" ? Visibility.Visible : Visibility.Collapsed;
        PasswordsPanel.Visibility = visibleSection == "Passwords" ? Visibility.Visible : Visibility.Collapsed;
        BookmarksPanel.Visibility = visibleSection == "Bookmarks" ? Visibility.Visible : Visibility.Collapsed;
        ImportPanel.Visibility = visibleSection == "Import" ? Visibility.Visible : Visibility.Collapsed;
        HistoryPanel.Visibility = visibleSection == "History" ? Visibility.Visible : Visibility.Collapsed;
        DownloadsPanel.Visibility = visibleSection == "Downloads" ? Visibility.Visible : Visibility.Collapsed;
        ShortcutsPanel.Visibility = visibleSection == "Shortcuts" ? Visibility.Visible : Visibility.Collapsed;
        SettingsSearchResultsPanel.Visibility = visibleSection == null ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void ShowSection(string section)
    {
        _currentSection = section;
        ApplyPanelVisibility(section);
        if (!_initializing)
        {
            FrameworkElement activePanel = section switch
            {
                "Search" => SearchPanel,
                "Privacy" => PrivacyPanel,
                "Performance" => PerformancePanel,
                "Extensions" => ExtensionsPanel,
                "Passwords" => PasswordsPanel,
                "Bookmarks" => BookmarksPanel,
                "Import" => ImportPanel,
                "History" => HistoryPanel,
                "Downloads" => DownloadsPanel,
                "Shortcuts" => ShortcutsPanel,
                _ => GeneralPanel
            };
            var animTarget = activePanel is ScrollViewer { Content: FrameworkElement inner } ? inner : activePanel;
            AnimationHelper.AnimateEntrance(animTarget, fromY: 14, fromScale: 1.0, ms: 400);
        }

        SectionTitleText.Text = section switch
        {
            "Search" => "Search Engine",
            "Privacy" => "Privacy & Security",
            "Performance" => "Performance",
            "Extensions" => "Extensions",
            "Passwords" => "Passwords",
            "Bookmarks" => "Bookmarks",
            "Import" => "Import & Backup",
            "History" => "History",
            "Downloads" => "Downloads",
            "Shortcuts" => "Keyboard Shortcuts",
            _ => "General"
        };

        SectionSubtitleText.Text = section switch
        {
            "Search" => "Default search provider, live suggestions, and quick @bang shortcuts",
            "Privacy" => "Ad & tracker shield, network hardening, cookies, filter lists & permissions",
            "Performance" => "Background tab sleeping and live memory monitor",
            "Extensions" => "Chromium extensions isolated per Space profile",
            "Passwords" => "DPAPI user-encrypted local credential vault & autofill",
            "Bookmarks" => "Manage, search, export and import your saved bookmarks",
            "Import" => "Import bookmarks from other browsers or export single-file backups",
            "History" => "Locally stored browsing history across non-private tabs",
            "Downloads" => "Manage active, paused, and completed file downloads",
            "Shortcuts" => "Click any key binding to customize keyboard navigation",
            _ => "Appearance, layout, startup, default browser & updates"
        };

        ResetNavHighlight(NavGeneralBtn, section == "General");
        ResetNavHighlight(NavSearchBtn, section == "Search");
        ResetNavHighlight(NavPrivacyBtn, section == "Privacy");
        ResetNavHighlight(NavPerformanceBtn, section == "Performance");
        ResetNavHighlight(NavExtensionsBtn, section == "Extensions");
        ResetNavHighlight(NavPasswordsBtn, section == "Passwords");
        ResetNavHighlight(NavBookmarksBtn, section == "Bookmarks");
        ResetNavHighlight(NavImportBtn, section == "Import");
        ResetNavHighlight(NavHistoryBtn, section == "History");
        ResetNavHighlight(NavDownloadsBtn, section == "Downloads");
        ResetNavHighlight(NavShortcutsBtn, section == "Shortcuts");

        if (section == "Bookmarks")
        {
            RefreshBookmarksList();
        }
        else if (section == "Downloads")
        {
            RefreshDownloadsStatus();
        }
        else if (section == "Extensions" && !_initializing)
        {
            await RefreshExtensionsAsync();
        }
        else if (section == "Privacy" && !_initializing)
        {
            await RefreshCookiesAsync();
        }
    }

    private static void ResetNavHighlight(Button btn, bool active) =>
        ControlHints.SetIsSelected(btn, active);

    private void UpdateThemeButtons()
    {
        bool dark = _app.IsDarkTheme;
        ControlHints.SetIsSelected(ThemeDarkBtn, dark);
        ControlHints.SetIsSelected(ThemeLightBtn, !dark);
    }

    private void UpdateLayoutButtons()
    {
        bool sidebar = _app.Settings.LayoutMode == BrowserLayoutMode.Sidebar;
        ControlHints.SetIsSelected(LayoutSidebarBtn, sidebar);
        ControlHints.SetIsSelected(LayoutTopBtn, !sidebar);
    }

    private void UpdatePeekButtons()
    {
        bool isShift = !string.Equals(_app.Settings.PeekModifier, "Alt", StringComparison.OrdinalIgnoreCase);
        ControlHints.SetIsSelected(PeekShiftBtn, isShift);
        ControlHints.SetIsSelected(PeekAltBtn, !isShift);
    }

    private void Nav_Click(object sender, RoutedEventArgs e)
    {
        _capturingActionId = null;
        if (sender is Button { Tag: string section })
        {
            if (!string.IsNullOrEmpty(SettingsSearchBox.Text))
                SettingsSearchBox.Clear();
            ShowSection(section);
        }
    }

    private void SettingsSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var query = SettingsSearchBox.Text.Trim();
        SettingsSearchPlaceholder.Visibility = string.IsNullOrEmpty(SettingsSearchBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (string.IsNullOrEmpty(query))
        {
            ShowSection(_currentSection);
            return;
        }

        var matches = _searchIndex
            .Where(entry =>
                entry.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                entry.Subtitle.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                entry.SectionLabel.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                entry.Keywords.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var wasResultsVisible = SettingsSearchResultsPanel.Visibility == Visibility.Visible;
        ApplyPanelVisibility(null);
        SectionTitleText.Text = "Search Settings";
        SectionSubtitleText.Text = $"{matches.Count} matching setting{(matches.Count == 1 ? "" : "s")} for \"{query}\"";
        SettingsSearchResultsList.ItemsSource = matches;
        SettingsSearchEmptyText.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!wasResultsVisible && SettingsSearchResultsPanel.Content is FrameworkElement resultsContent)
            AnimationHelper.AnimateEntrance(resultsContent, fromY: 10, fromScale: 1.0, ms: 200);
    }

    private void SettingsSearchResultsList_Click(object sender, MouseButtonEventArgs e)
    {
        if (SettingsSearchResultsList.SelectedItem is SettingsSearchEntry entry)
        {
            var targetSection = entry.Section;
            SettingsSearchBox.Clear();
            ShowSection(targetSection);
        }
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
        => UiShellHelper.FindAncestor<T>(current);

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        if (FindAncestor<Button>(source) != null || FindAncestor<TextBox>(source) != null)
            return;

        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }
        else if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void AppearanceToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _app.Settings.ShowBookmarksBar = ShowBookmarksBarCheck.IsChecked == true;
        _app.Settings.CenterAddressBar = CenterAddressBarCheck.IsChecked == true;
        _app.Settings.RoundedContentFrame = RoundedContentFrameCheck.IsChecked == true;
        _app.Settings.ShowNewTabClock = ShowNewTabClockCheck.IsChecked == true;
        _app.Settings.SpellCheckingEnabled = SpellCheckingCheck.IsChecked == true;
        _app.Settings.SpellCheckDefaultVersion = 1;
        _app.Storage.SaveSettings(_app.Settings);
        SettingsUpdated?.Invoke(this, EventArgs.Empty);
    }

    private void ThemeDark_Click(object sender, RoutedEventArgs e)
    {
        _app.ApplyTheme("Dark");
        UpdateThemeButtons();
        SettingsUpdated?.Invoke(this, EventArgs.Empty);
    }

    private void ThemeLight_Click(object sender, RoutedEventArgs e)
    {
        _app.ApplyTheme("Light");
        UpdateThemeButtons();
        SettingsUpdated?.Invoke(this, EventArgs.Empty);
    }

    private void LayoutSidebar_Click(object sender, RoutedEventArgs e)
    {
        _app.Settings.LayoutMode = BrowserLayoutMode.Sidebar;
        _app.Storage.SaveSettings(_app.Settings);
        UpdateLayoutButtons();
        SettingsUpdated?.Invoke(this, EventArgs.Empty);
    }

    private void LayoutTop_Click(object sender, RoutedEventArgs e)
    {
        _app.Settings.LayoutMode = BrowserLayoutMode.TopBar;
        _app.Storage.SaveSettings(_app.Settings);
        UpdateLayoutButtons();
        SettingsUpdated?.Invoke(this, EventArgs.Empty);
    }

    private void PeekShift_Click(object sender, RoutedEventArgs e)
    {
        _app.Settings.PeekModifier = "Shift";
        _app.Storage.SaveSettings(_app.Settings);
        UpdatePeekButtons();
        SettingsUpdated?.Invoke(this, EventArgs.Empty);
    }

    private void PeekAlt_Click(object sender, RoutedEventArgs e)
    {
        _app.Settings.PeekModifier = "Alt";
        _app.Storage.SaveSettings(_app.Settings);
        UpdatePeekButtons();
        SettingsUpdated?.Invoke(this, EventArgs.Empty);
    }

    private void SearchEngineCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || SearchEngineCombo.SelectedItem is not ComboBoxItem item)
            return;

        _app.Settings.SearchEngine = item.Content?.ToString() ?? "DuckDuckGo";
        bool showCustom = string.Equals(_app.Settings.SearchEngine, "Custom", StringComparison.OrdinalIgnoreCase);
        bool wasVisible = CustomEnginePanel.Visibility == Visibility.Visible;
        CustomEnginePanel.Visibility = showCustom ? Visibility.Visible : Visibility.Collapsed;
        if (showCustom && !wasVisible)
            AnimationHelper.AnimateEntrance(CustomEnginePanel, fromY: 6, fromScale: 1.0, ms: 180);
        RefreshSuggestionDisclosure();
        _app.Storage.SaveSettings(_app.Settings);
        SettingsUpdated?.Invoke(this, EventArgs.Empty);
    }

    private void CustomEngineBox_LostFocus(object sender, RoutedEventArgs e)
    {
        _app.Settings.CustomSearchUrlTemplate = CustomEngineBox.Text.Trim();
        _app.Storage.SaveSettings(_app.Settings);
    }

    private void SearchSuggestionsCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _app.Settings.EnableSearchSuggestions = SearchSuggestionsCheck.IsChecked == true;
        _app.Settings.SearchSuggestionConsentVersion = 1;
        _app.Storage.SaveSettings(_app.Settings);
        SettingsUpdated?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshSuggestionDisclosure()
    {
        var provider = SearchSuggestionService.GetSuggestionProvider(_app.Settings);
        SearchSuggestionsCheck.IsEnabled = true;
        SuggestionProviderText.Text = provider == null
            ? "Live suggestions are unavailable for this search engine. No queries are sent to another provider. Choose Google, DuckDuckGo, Bing, or Brave above to use suggestions."
            : $"When enabled, text you type is sent to {provider} before you press Enter, without browser cookies. Change the search engine above to change this provider. Always disabled in Private windows.";
    }

    private void RemoteFaviconsCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _app.Settings.EnableRemoteFavicons = RemoteFaviconsCheck.IsChecked == true;
        _app.Storage.SaveSettings(_app.Settings);
        SettingsUpdated?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshBangsList()
    {
        BangsListBox.ItemsSource = null;
        BangsListBox.ItemsSource = _app.Settings.SiteSearchBangs.ToList();
    }

    private void AddBang_Click(object sender, RoutedEventArgs e)
    {
        var kw = BangKeywordBox.Text.Trim().TrimStart('@', '!');
        var name = BangNameBox.Text.Trim();
        var url = BangUrlBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(kw) || string.IsNullOrWhiteSpace(url))
            return;

        _app.Settings.SiteSearchBangs.RemoveAll(b => string.Equals(b.Keyword, kw, StringComparison.OrdinalIgnoreCase));
        _app.Settings.SiteSearchBangs.Add(new SiteSearchBang
        {
            Keyword = kw,
            Name = string.IsNullOrWhiteSpace(name) ? kw : name,
            UrlTemplate = url
        });
        _app.Storage.SaveSettings(_app.Settings);
        BangKeywordBox.Clear();
        BangNameBox.Clear();
        BangUrlBox.Clear();
        RefreshBangsList();
    }

    private void RemoveBang_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string kw })
        {
            _app.Settings.SiteSearchBangs.RemoveAll(b => string.Equals(b.Keyword, kw, StringComparison.OrdinalIgnoreCase));
            _app.Storage.SaveSettings(_app.Settings);
            RefreshBangsList();
        }
    }

    private void ResetBangs_Click(object sender, RoutedEventArgs e)
    {
        _app.Settings.SiteSearchBangs = SearchEngineService.CreateDefaultBangs();
        _app.Storage.SaveSettings(_app.Settings);
        RefreshBangsList();
    }

    private void RestoreSessionCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _app.Settings.RestoreSessionOnStart = RestoreSessionCheck.IsChecked == true;
        _app.Storage.SaveSettings(_app.Settings);
    }

    private void MemorySaver_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _app.Settings.MemorySaverEnabled = MemorySaverCheck.IsChecked == true;
        _app.Storage.SaveSettings(_app.Settings);
        SettingsUpdated?.Invoke(this, EventArgs.Empty);
    }

    private void SleepMinutesBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (int.TryParse(SleepMinutesBox.Text.Trim(), out int mins))
        {
            _app.Settings.TabSleepMinutes = Math.Clamp(mins, 1, 120);
            SleepMinutesBox.Text = _app.Settings.TabSleepMinutes.ToString();
            _app.Storage.SaveSettings(_app.Settings);
            SettingsUpdated?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            SleepMinutesBox.Text = _app.Settings.TabSleepMinutes.ToString();
        }
    }

    private void OpenTaskManager_Click(object sender, RoutedEventArgs e)
    {
        OpenTaskManagerRequested?.Invoke(this, EventArgs.Empty);
        Close();
    }

    private void RefreshDefaultBrowserStatus()
    {
        bool reg = DefaultBrowserService.IsRegistered();
        DefaultBrowserStatusText.Text = reg
            ? "Search Browser is registered with Windows."
            : "Not registered as a Windows browser handler yet.";
        UnregisterBrowserBtn.IsEnabled = reg;
    }

    private void RegisterDefaultBrowser_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "SearchBrowser.exe");
            var icoPath = Path.Combine(AppContext.BaseDirectory, "..", "src", "SearchBrowser", "Assets", "app.ico");
            if (!File.Exists(icoPath))
                icoPath = null;
            DefaultBrowserService.RegisterAsBrowser(exePath, icoPath);
            RefreshDefaultBrowserStatus();
            DefaultBrowserService.OpenWindowsDefaultAppsSettings();
        }
        catch (Exception ex)
        {
            SearchDialogWindow.ShowNotice(this, "Registration failed", ex.Message, eyebrow: "DEFAULT BROWSER", iconGlyph: "\uE7BA");
        }
    }

    private void UnregisterDefaultBrowser_Click(object sender, RoutedEventArgs e)
    {
        DefaultBrowserService.UnregisterBrowser();
        RefreshDefaultBrowserStatus();
    }

    private void RefreshVersionAndUpdateInfo()
    {
        var wv2Ver = AppUpdateService.GetWebView2RuntimeVersion();
        var mode = AppUpdateService.IsSlimBuild() ? "Slim (~2 MB)" : "Self-Contained";
        AppVersionText.Text = $"Search Browser v{AppUpdateService.CurrentVersion} · .NET 10 · WebView2 {wv2Ver} · {mode}";
        RebuildAppBtn.IsEnabled = AppUpdateService.FindBuildScriptPath() != null;

        var repo = AppUpdateService.GetConfiguredReleaseRepository();
        if (!AppUpdateService.IsPlaceholderReleaseRepository(repo))
            UpdateStatusText.Text = $"Manual checks only — checks GitHub Releases ({repo}) when you click Check for Updates.";
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdatesBtn.IsEnabled = false;
        InstallUpdateBtn.Visibility = Visibility.Collapsed;
        _latestReleaseResult = null;

        var rel = await AppUpdateService.CheckLatestReleaseAsync();
        if (!rel.IsPlaceholderRepo)
        {
            UpdateStatusText.Text = rel.Summary;
            if (rel.Success && rel.UpdateAvailable &&
                (AppUpdateService.FindInstalledSetupPath() != null || !string.IsNullOrWhiteSpace(rel.ReleasePageUrl)))
            {
                _latestReleaseResult = rel;
                InstallUpdateBtn.Content = AppUpdateService.FindInstalledSetupPath() != null
                    ? $"Install {rel.LatestVersion}"
                    : "Open Release";
                InstallUpdateBtn.Visibility = Visibility.Visible;
            }

            CheckUpdatesBtn.IsEnabled = true;
            return;
        }

        UpdateStatusText.Text = "Checking upstream driceroland/Search repository (release repo placeholder active)...";
        var upstream = await AppUpdateService.CheckUpstreamSearchRepoAsync();
        UpdateStatusText.Text = $"{upstream.Summary} ({rel.Summary})";
        CheckUpdatesBtn.IsEnabled = true;
    }

    private void InstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        var setupPath = AppUpdateService.FindInstalledSetupPath();
        if (!string.IsNullOrEmpty(setupPath))
        {
            var versionLabel = _latestReleaseResult?.LatestVersion ?? "latest release";
            if (!SearchDialogWindow.Confirm(
                    this,
                    "Install Update",
                    $"Search Browser needs to close before installing {versionLabel}. Close and run SearchBrowserSetup now?",
                    confirmLabel: "Close & Update",
                    cancelLabel: "Cancel",
                    eyebrow: "UPDATE"))
                return;

            _app.Storage.SaveSession(_app.Session);
            _app.Storage.SaveSettings(_app.Settings);
            Process.Start(new ProcessStartInfo(setupPath, "--update") { UseShellExecute = true });
            Application.Current.Shutdown();
            return;
        }

        var releaseUrl = _latestReleaseResult?.ReleasePageUrl;
        if (!string.IsNullOrWhiteSpace(releaseUrl) &&
            Uri.TryCreate(releaseUrl, UriKind.Absolute, out var uri) &&
            string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            Process.Start(new ProcessStartInfo(uri.ToString()) { UseShellExecute = true });
        }
    }

    private void RebuildApp_Click(object sender, RoutedEventArgs e)
    {
        var scriptPath = AppUpdateService.FindBuildScriptPath();
        if (string.IsNullOrEmpty(scriptPath))
            return;

        var runningInDist = AppContext.BaseDirectory.Contains("\\dist", StringComparison.OrdinalIgnoreCase);
        if (runningInDist)
        {
            if (!SearchDialogWindow.Confirm(
                    this,
                    "Rebuild Search Browser",
                    "Search Browser needs to close before overwriting the dist\\ executable during rebuild. Close and rebuild now?",
                    confirmLabel: "Close & Rebuild",
                    cancelLabel: "Cancel",
                    eyebrow: "REBUILD"))
                return;

            _app.Storage.SaveSession(_app.Session);
            _app.Storage.SaveSettings(_app.Settings);
            var escapedPath = scriptPath.Replace("'", "''");
            Process.Start(new ProcessStartInfo("powershell.exe",
                $"-NoExit -ExecutionPolicy Bypass -Command \"Start-Sleep -Seconds 2; & '{escapedPath}'\"")
            { UseShellExecute = true });
            Application.Current.Shutdown();
        }
        else
        {
            Process.Start(new ProcessStartInfo("powershell.exe",
                $"-NoExit -ExecutionPolicy Bypass -File \"{scriptPath}\"")
            { UseShellExecute = true });
        }
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_app.Storage.DataDirectory}\"") { UseShellExecute = true });
    }

    // --- Privacy & Ad Blocker ---
    private void AdBlockSettings_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _app.Settings.AdBlockEnabled = AdBlockCheck.IsChecked == true;
        _app.Settings.TrackerBlockEnabled = TrackerBlockCheck.IsChecked == true;
        _app.Settings.StripTrackingParams = StripTrackingCheck.IsChecked == true;
        _app.Settings.HttpsOnlyMode = HttpsOnlyCheck.IsChecked == true;
        _app.Settings.BlockCookieBanners = CookieBannersCheck.IsChecked == true;
        _app.Storage.SaveSettings(_app.Settings);
        SettingsUpdated?.Invoke(this, EventArgs.Empty);
    }

    private void SiteDiagnosticsSettings_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _app.Settings.SiteDiagnosticsEnabled = SiteDiagnosticsCheck.IsChecked == true;
        _app.Storage.SaveSettings(_app.Settings);
        SettingsUpdated?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshPermissionsList()
    {
        var rules = PermissionService.GetAllRules(_app.Settings);
        PermissionsListBox.ItemsSource = rules;
        PermissionsEmptyText.Visibility = rules.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void TogglePermissionRule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SitePermissionRule rule } && !rule.IsLegacy)
        {
            var next = string.Equals(rule.Decision, "Allow", StringComparison.OrdinalIgnoreCase) ? "Deny" : "Allow";
            PermissionService.SetDecision(rule.Host, rule.PermissionKind, next, _app.Settings, rule.SpaceId);
            _app.Storage.SaveSettings(_app.Settings);
            RefreshPermissionsList();
        }
    }

    private void RemovePermissionRule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SitePermissionRule rule })
        {
            PermissionService.SetDecision(rule.Host, rule.PermissionKind, null, _app.Settings, rule.SpaceId);
            _app.Storage.SaveSettings(_app.Settings);
            RefreshPermissionsList();
        }
    }

    private void ClearAllPermissions_Click(object sender, RoutedEventArgs e)
    {
        _app.Settings.SitePermissions.Clear();
        _app.Storage.SaveSettings(_app.Settings);
        RefreshPermissionsList();
    }

    private void RefreshFilterSubscriptions()
    {
        FilterListsControl.ItemsSource = null;
        FilterListsControl.ItemsSource = _app.Settings.FilterListSubscriptions.ToList();
        int totalRules = _app.FilterLists.Compiled.TotalRuleCount;
        if (totalRules > 0)
            FilterStatusText.Text = $"{totalRules:N0} filter rules active in memory.";
    }

    private async void UpdateFilters_Click(object sender, RoutedEventArgs e)
    {
        UpdateFiltersBtn.IsEnabled = false;
        var progress = new Progress<string>(msg => FilterStatusText.Text = msg);
        var (updated, errors) = await _app.FilterLists.UpdateSubscriptionsAsync(_app.Settings, progress);
        RefreshFilterSubscriptions();
        if (errors.Count > 0)
            FilterStatusText.Text = $"Updated {updated} list(s). Errors: {string.Join("; ", errors)}";
        UpdateFiltersBtn.IsEnabled = true;
    }

    private async void FilterEnabled_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _app.Storage.SaveSettings(_app.Settings);
        await _app.FilterLists.LoadCachedListsAsync(_app.Settings);
        RefreshFilterSubscriptions();
    }

    private async void AddFilterList_Click(object sender, RoutedEventArgs e)
    {
        var name = CustomFilterNameBox.Text.Trim();
        var url = CustomFilterUrlBox.Text.Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out _))
            return;

        var id = Guid.NewGuid().ToString("N")[..10];
        _app.Settings.FilterListSubscriptions.Add(new FilterListSubscription
        {
            Id = id,
            Name = string.IsNullOrWhiteSpace(name) ? "Custom Filter List" : name,
            Url = url,
            FileName = $"custom_{id}.txt",
            Enabled = true
        });
        _app.Storage.SaveSettings(_app.Settings);
        CustomFilterNameBox.Clear();
        CustomFilterUrlBox.Clear();
        RefreshFilterSubscriptions();
        await _app.FilterLists.LoadCachedListsAsync(_app.Settings);
    }

    private async void RemoveFilterList_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: FilterListSubscription sub })
        {
            _app.Settings.FilterListSubscriptions.Remove(sub);
            _app.Storage.SaveSettings(_app.Settings);
            await _app.FilterLists.LoadCachedListsAsync(_app.Settings);
            RefreshFilterSubscriptions();
        }
    }

    private void RefreshZappedHosts()
    {
        var items = _app.Settings.HiddenSelectorsByHost
            .Where(kv => kv.Value is { Count: > 0 })
            .ToList();
        ZappedHostsBox.ItemsSource = items;
        ZappedEmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ResetZappedHost_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string host })
        {
            _app.Settings.HiddenSelectorsByHost.Remove(host);
            _app.Storage.SaveSettings(_app.Settings);
            RefreshZappedHosts();
            SettingsUpdated?.Invoke(this, EventArgs.Empty);
        }
    }

    private void RefreshBlockLists()
    {
        AllowlistBox.ItemsSource = null;
        AllowlistBox.ItemsSource = _app.Settings.AdBlockAllowlist.ToList();
        CustomBlockBox.ItemsSource = null;
        CustomBlockBox.ItemsSource = _app.Settings.CustomBlockedDomains.ToList();
    }

    private void AddAllowlist_Click(object sender, RoutedEventArgs e)
    {
        var domain = AdBlockService.NormalizeHost(AllowlistInputBox.Text);
        if (string.IsNullOrWhiteSpace(domain)) return;

        if (!_app.Settings.AdBlockAllowlist.Contains(domain, StringComparer.OrdinalIgnoreCase))
        {
            _app.Settings.AdBlockAllowlist.Add(domain);
            _app.Storage.SaveSettings(_app.Settings);
            RefreshBlockLists();
            SettingsUpdated?.Invoke(this, EventArgs.Empty);
        }
        AllowlistInputBox.Clear();
    }

    private void RemoveAllowlist_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string domain })
        {
            _app.Settings.AdBlockAllowlist.RemoveAll(d => string.Equals(d, domain, StringComparison.OrdinalIgnoreCase));
            _app.Storage.SaveSettings(_app.Settings);
            RefreshBlockLists();
            SettingsUpdated?.Invoke(this, EventArgs.Empty);
        }
    }

    private void AddCustomBlock_Click(object sender, RoutedEventArgs e)
    {
        var domain = AdBlockService.NormalizeHost(CustomBlockInputBox.Text);
        if (string.IsNullOrWhiteSpace(domain)) return;

        if (!_app.Settings.CustomBlockedDomains.Contains(domain, StringComparer.OrdinalIgnoreCase))
        {
            _app.Settings.CustomBlockedDomains.Add(domain);
            _app.Storage.SaveSettings(_app.Settings);
            RefreshBlockLists();
            SettingsUpdated?.Invoke(this, EventArgs.Empty);
        }
        CustomBlockInputBox.Clear();
    }

    private void RemoveCustomBlock_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string domain })
        {
            _app.Settings.CustomBlockedDomains.RemoveAll(d => string.Equals(d, domain, StringComparison.OrdinalIgnoreCase));
            _app.Storage.SaveSettings(_app.Settings);
            RefreshBlockLists();
            SettingsUpdated?.Invoke(this, EventArgs.Empty);
        }
    }

    private async void ClearBrowsingData_Click(object sender, RoutedEventArgs e)
    {
        _app.History.Clear();
        _app.Storage.SaveHistory(_app.History);
        RefreshHistoryList(HistorySearchBox.Text);

        if (_clearSpaceBrowsingDataAsync != null)
            await _clearSpaceBrowsingDataAsync();

        await RefreshCookiesAsync();
        SearchDialogWindow.ShowNotice(this, "Browsing data cleared", "Local history and current Space cache/cookies cleared.", eyebrow: "PRIVACY & DATA");
    }

    private static void SelectComboByText(ComboBox combo, string? text, int fallbackIndex = 0)
    {
        foreach (ComboBoxItem item in combo.Items)
        {
            if (string.Equals(item.Content?.ToString(), text, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }
        combo.SelectedIndex = fallbackIndex;
    }

    private void LoadDohSelection(string? template)
    {
        var t = template?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(t))
        {
            SelectComboByText(DohPresetCombo, "System Default");
            CustomDohBox.Visibility = Visibility.Collapsed;
            CustomDohBox.Text = string.Empty;
        }
        else if (string.Equals(t, PrivacyHeaderService.Quad9DohTemplate, StringComparison.OrdinalIgnoreCase))
        {
            SelectComboByText(DohPresetCombo, "Quad9");
            CustomDohBox.Visibility = Visibility.Collapsed;
            CustomDohBox.Text = t;
        }
        else if (string.Equals(t, PrivacyHeaderService.CloudflareDohTemplate, StringComparison.OrdinalIgnoreCase))
        {
            SelectComboByText(DohPresetCombo, "Cloudflare");
            CustomDohBox.Visibility = Visibility.Collapsed;
            CustomDohBox.Text = t;
        }
        else if (string.Equals(t, PrivacyHeaderService.MullvadDohTemplate, StringComparison.OrdinalIgnoreCase))
        {
            SelectComboByText(DohPresetCombo, "Mullvad");
            CustomDohBox.Visibility = Visibility.Collapsed;
            CustomDohBox.Text = t;
        }
        else
        {
            SelectComboByText(DohPresetCombo, "Custom");
            CustomDohBox.Visibility = Visibility.Visible;
            CustomDohBox.Text = t;
        }
    }

    private void TrackingPreventionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || TrackingPreventionCombo.SelectedItem is not ComboBoxItem item)
            return;

        _app.Settings.TrackingPreventionLevel = item.Content?.ToString() ?? "Strict";
        _app.Storage.SaveSettings(_app.Settings);
        SettingsUpdated?.Invoke(this, EventArgs.Empty);
    }

    private void PrivacyHardening_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;

        _app.Settings.SendGlobalPrivacyControl = SendGpcCheck.IsChecked == true;
        _app.Settings.SendDoNotTrack = SendDntCheck.IsChecked == true;
        _app.Settings.StripCrossSiteReferer = StripRefererCheck.IsChecked == true;
        _app.Settings.WebRtcIpLeakProtection = WebRtcProtectionCheck.IsChecked == true;
        _app.Settings.HardenChromiumFlags = HardenChromiumCheck.IsChecked == true;
        _app.Settings.AutoUpdateFilterLists = AutoUpdateFiltersCheck.IsChecked == true;
        _app.Settings.ClearCookiesOnExit = ClearCookiesOnExitCheck.IsChecked == true;
        _app.Settings.ClearCacheOnExit = ClearCacheOnExitCheck.IsChecked == true;
        _app.Settings.ClearHistoryOnExit = ClearHistoryOnExitCheck.IsChecked == true;

        _app.Storage.SaveSettings(_app.Settings);
        SettingsUpdated?.Invoke(this, EventArgs.Empty);
    }

    private void DohPresetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || DohPresetCombo.SelectedItem is not ComboBoxItem item)
            return;

        var label = item.Content?.ToString() ?? "System Default";
        if (label == "Custom")
        {
            CustomDohBox.Visibility = Visibility.Visible;
            CustomDohBox.Text = _app.Settings.CustomDohTemplate;
            return;
        }

        CustomDohBox.Visibility = Visibility.Collapsed;
        _app.Settings.CustomDohTemplate = label switch
        {
            "Quad9" => PrivacyHeaderService.Quad9DohTemplate,
            "Cloudflare" => PrivacyHeaderService.CloudflareDohTemplate,
            "Mullvad" => PrivacyHeaderService.MullvadDohTemplate,
            _ => string.Empty
        };
        _app.Storage.SaveSettings(_app.Settings);
    }

    private void CustomDohBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        var sanitized = PrivacyHeaderService.SanitizeDohTemplate(CustomDohBox.Text);
        CustomDohBox.Text = sanitized;
        _app.Settings.CustomDohTemplate = sanitized;
        _app.Storage.SaveSettings(_app.Settings);
    }

    private async Task RefreshCookiesAsync()
    {
        if (_ensureActiveProfileAsync == null)
        {
            CookieStatusText.Text = "Cookie manager is disabled in InPrivate mode (isolated ephemeral session).";
            _allCookieRows = [];
            CookiesListBox.ItemsSource = null;
            return;
        }

        try
        {
            var profile = await _ensureActiveProfileAsync();
            if (profile == null)
            {
                CookieStatusText.Text = "No active WebView2 profile initialized for this Space yet.";
                _allCookieRows = [];
                CookiesListBox.ItemsSource = null;
                return;
            }

            var cookies = await profile.CookieManager.GetCookiesAsync(string.Empty);
            _allCookieRows = cookies
                .GroupBy(c => string.IsNullOrWhiteSpace(c.Domain) ? "(unknown)" : c.Domain.TrimStart('.'), StringComparer.OrdinalIgnoreCase)
                .Select(g => new CookieDomainRow
                {
                    Domain = g.Key,
                    Count = g.Count(),
                    Cookies = g.ToList()
                })
                .OrderBy(r => r.Domain, StringComparer.OrdinalIgnoreCase)
                .ToList();

            ApplyCookieFilter();
        }
        catch (Exception ex)
        {
            CookieStatusText.Text = $"Could not load cookies: {ex.Message}";
            _app.Storage.LogError("RefreshCookiesAsync", ex);
        }
    }

    private void ApplyCookieFilter()
    {
        var query = CookieSearchBox.Text.Trim();
        var filtered = string.IsNullOrEmpty(query)
            ? _allCookieRows
            : _allCookieRows.Where(r => r.Domain.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        CookiesListBox.ItemsSource = filtered;
        int totalCookies = _allCookieRows.Sum(r => r.Count);
        CookieStatusText.Text = totalCookies == 0
            ? "No cookies stored in this Space."
            : $"{totalCookies:N0} cookies across {_allCookieRows.Count:N0} domains.";
    }

    private void CookieSearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyCookieFilter();

    private async void RefreshCookies_Click(object sender, RoutedEventArgs e) => await RefreshCookiesAsync();

    private async void DeleteDomainCookies_Click(object sender, RoutedEventArgs e)
    {
        if (_ensureActiveProfileAsync == null || sender is not Button { Tag: CookieDomainRow row })
            return;

        try
        {
            var profile = await _ensureActiveProfileAsync();
            if (profile == null) return;

            foreach (var cookie in row.Cookies)
                profile.CookieManager.DeleteCookie(cookie);

            await RefreshCookiesAsync();
        }
        catch (Exception ex)
        {
            CookieStatusText.Text = $"Delete failed: {ex.Message}";
            _app.Storage.LogError("DeleteDomainCookies_Click", ex);
        }
    }

    private async void ClearAllCookies_Click(object sender, RoutedEventArgs e)
    {
        if (_ensureActiveProfileAsync == null)
            return;

        try
        {
            var profile = await _ensureActiveProfileAsync();
            if (profile == null) return;

            profile.CookieManager.DeleteAllCookies();
            await RefreshCookiesAsync();
        }
        catch (Exception ex)
        {
            CookieStatusText.Text = $"Clear failed: {ex.Message}";
            _app.Storage.LogError("ClearAllCookies_Click", ex);
        }
    }

    // --- Extensions ---
    private async Task RefreshExtensionsAsync()
    {
        if (_ensureActiveProfileAsync == null)
        {
            ExtensionStatusText.Text = "Extensions are unavailable in Private mode.";
            ExtensionsListBox.ItemsSource = null;
            ExtensionsEmptyText.Visibility = Visibility.Visible;
            return;
        }

        try
        {
            var profile = await _ensureActiveProfileAsync();
            if (profile == null)
            {
                ExtensionStatusText.Text = "Could not initialize Space profile for extensions.";
                return;
            }

            var exts = await profile.GetBrowserExtensionsAsync();
            var rows = exts.Select(x => new ExtensionRowItem
            {
                Id = x.Id,
                Name = x.Name,
                IsEnabled = x.IsEnabled,
                PermissionSummary = ExtensionService.TryReadInstalledPermissionReview(_app.Storage.ExtensionsDirectory, _activeSpace.Id, x.Id)?.Summary
                                    ?? "Permission details unavailable. Review before enabling."
            }).ToList();

            ExtensionsListBox.ItemsSource = rows;
            ExtensionsEmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            ExtensionStatusText.Text = $"Extension error: {ex.Message}";
            _app.Storage.LogError("RefreshExtensionsAsync", ex);
        }
    }

    private async void InstallStoreExtension_Click(object sender, RoutedEventArgs e)
    {
        if (_ensureActiveProfileAsync == null) return;
        var input = ExtensionStoreBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(input)) return;

        InstallStoreExtBtn.IsEnabled = false;
        ExtensionStatusText.Text = "Downloading & unpacking extension...";
        try
        {
            var dir = await ExtensionService.DownloadAndUnpackChromeStoreExtensionAsync(input, _app.Storage.ExtensionsDirectory);
            if (!ShowExtensionReview("Review extension before installing", ExtensionService.ReadPermissionReview(dir), "Install"))
            {
                ExtensionStatusText.Text = "Installation cancelled. Downloaded package remains in local extension storage.";
                return;
            }
            var profile = await _ensureActiveProfileAsync();
            if (profile != null)
            {
                var ext = await profile.AddBrowserExtensionAsync(dir);
                RememberExtensionSource(ext.Id, dir);
                ExtensionStoreBox.Clear();
                ExtensionStatusText.Text = $"Installed '{ext.Name}' into '{_activeSpace.Name}'.";
                await RefreshExtensionsAsync();
            }
        }
        catch (Exception ex)
        {
            ExtensionStatusText.Text = $"Failed to install extension: {ex.Message}";
            _app.Storage.LogError("InstallStoreExtension", ex);
        }
        finally
        {
            InstallStoreExtBtn.IsEnabled = true;
        }
    }

    private async void LoadUnpackedExtension_Click(object sender, RoutedEventArgs e)
    {
        if (_ensureActiveProfileAsync == null) return;
        var dlg = new OpenFolderDialog { Title = "Select Unpacked Extension Folder (containing manifest.json)" };
        if (dlg.ShowDialog(this) != true)
            return;

        if (!File.Exists(Path.Combine(dlg.FolderName, "manifest.json")))
        {
            ExtensionStatusText.Text = "Selected folder does not contain manifest.json.";
            return;
        }

        try
        {
            if (!ShowExtensionReview("Review unpacked extension before loading", ExtensionService.ReadPermissionReview(dlg.FolderName), "Load"))
                return;
            var profile = await _ensureActiveProfileAsync();
            if (profile != null)
            {
                var ext = await profile.AddBrowserExtensionAsync(dlg.FolderName);
                RememberExtensionSource(ext.Id, dlg.FolderName);
                ExtensionStatusText.Text = $"Loaded '{ext.Name}'.";
                await RefreshExtensionsAsync();
            }
        }
        catch (Exception ex)
        {
            ExtensionStatusText.Text = $"Failed to load extension: {ex.Message}";
            _app.Storage.LogError("LoadUnpackedExtension", ex);
        }
    }

    private async void ToggleExtension_Click(object sender, RoutedEventArgs e)
    {
        if (_ensureActiveProfileAsync == null || sender is not Button { Tag: string extId }) return;
        var profile = await _ensureActiveProfileAsync();
        if (profile == null) return;

        var exts = await profile.GetBrowserExtensionsAsync();
        var target = exts.FirstOrDefault(x => x.Id == extId);
        if (target != null)
        {
            if (!target.IsEnabled && !ShowExtensionReview($"Review {target.Name} before enabling",
                    ExtensionService.TryReadInstalledPermissionReview(_app.Storage.ExtensionsDirectory, _activeSpace.Id, target.Id), "Enable"))
                return;
            await target.EnableAsync(!target.IsEnabled);
            await RefreshExtensionsAsync();
        }
    }

    private async void RemoveExtension_Click(object sender, RoutedEventArgs e)
    {
        if (_ensureActiveProfileAsync == null || sender is not Button { Tag: string extId }) return;
        var profile = await _ensureActiveProfileAsync();
        if (profile == null) return;

        var exts = await profile.GetBrowserExtensionsAsync();
        var target = exts.FirstOrDefault(x => x.Id == extId);
        if (target != null)
        {
            await target.RemoveAsync();
            await RefreshExtensionsAsync();
        }
    }

    private void RememberExtensionSource(string extensionId, string directory)
    {
        try
        {
            ExtensionService.RememberInstalledSource(_app.Storage.ExtensionsDirectory, _activeSpace.Id, extensionId, directory);
        }
        catch (Exception ex)
        {
            _app.Storage.LogError("RememberExtensionSource", ex);
        }
    }

    private void ReviewExtension_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id })
            ShowExtensionReview("Extension permission review",
                ExtensionService.TryReadInstalledPermissionReview(_app.Storage.ExtensionsDirectory, _activeSpace.Id, id));
    }

    private bool ShowExtensionReview(string title, ExtensionPermissionReview? review, string? action = null)
    {
        var dialog = new Window
        {
            Title = title, Owner = this, Width = 600, Height = 480,
            MinWidth = 420, MinHeight = 300, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (Brush)FindResource("BgCardBrush"), Foreground = (Brush)FindResource("TextPrimaryBrush")
        };
        var layout = new DockPanel { Margin = new Thickness(20) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var cancel = new Button
        {
            Content = action == null ? "Close" : "Cancel", IsCancel = true, MinWidth = 84,
            Style = (Style)FindResource("PillButtonStyle"), Margin = new Thickness(0, 0, 8, 0)
        };
        buttons.Children.Add(cancel);
        if (action != null)
        {
            var confirm = new Button
            {
                Content = action, MinWidth = 84, Style = (Style)FindResource("PrimaryPillButtonStyle")
            };
            confirm.Click += (_, _) => dialog.DialogResult = true;
            buttons.Children.Add(confirm);
        }
        DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.Add(buttons);
        layout.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new TextBlock
            {
                Text = review?.Description ?? "Permission details are unavailable for this installed extension. WebView2 does not expose its manifest. It may access sensitive browser or page data. Only enable it if you trust its source.",
                FontSize = 13, TextWrapping = TextWrapping.Wrap
            }
        });
        dialog.Content = layout;
        dialog.Loaded += (_, _) => cancel.Focus();
        return dialog.ShowDialog() == true;
    }

    // --- Passwords & Vault ---
    private void AutofillSettings_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _app.Settings.PasswordAutosaveEnabled = PasswordAutosaveCheck.IsChecked == true;
        _app.Settings.GeneralAutofillEnabled = GeneralAutofillCheck.IsChecked == true;
        _app.Storage.SaveSettings(_app.Settings);
        SettingsUpdated?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshVaultList()
    {
        var list = _app.Vault.LoadAll();
        VaultListBox.ItemsSource = list;
        VaultEmptyText.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddVaultLogin_Click(object sender, RoutedEventArgs e)
    {
        var rawSite = VaultHostBox.Text.Trim();
        var host = PermissionService.NormalizeOrigin(rawSite.Contains("://", StringComparison.Ordinal) ? rawSite : "https://" + rawSite);
        var user = VaultUserBox.Text.Trim();
        var pass = VaultPassBox.Password;
        if (host == null || !host.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            SearchDialogWindow.ShowNotice(this, "Invalid login site", "Enter an HTTPS site, including its port if it uses a custom port.", eyebrow: "PASSWORD VAULT");
            return;
        }
        if (string.IsNullOrWhiteSpace(pass))
            return;

        _app.Vault.AddOrUpdate(new VaultCredential
        {
            SiteHost = host,
            Username = user,
            Password = pass
        });
        VaultHostBox.Clear();
        VaultUserBox.Clear();
        VaultPassBox.Clear();
        RefreshVaultList();
    }

    private void VaultAutofill_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: VaultCredential cred })
        {
            AutofillCredentialRequested?.Invoke(this, cred);
            Close();
        }
    }

    private void VaultCopyUser_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: VaultCredential cred })
            Clipboard.SetText(cred.Username);
    }

    private void VaultCopyPass_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: VaultCredential cred })
            Clipboard.SetText(cred.Password);
    }

    private void VaultDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id })
        {
            _app.Vault.Delete(id);
            RefreshVaultList();
        }
    }

    // --- Import & Backup ---
    private void RefreshDetectedBrowsers()
    {
        var detected = BrowserImportService.DetectInstalledBrowsers();
        DetectedBrowsersList.ItemsSource = detected;
        NoBrowsersDetectedText.Visibility = detected.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ImportBrowserCurrent_Click(object sender, RoutedEventArgs e) =>
        ImportFromDetectedSource(sender, createNewSpace: false);

    private void ImportBrowserNewSpace_Click(object sender, RoutedEventArgs e) =>
        ImportFromDetectedSource(sender, createNewSpace: true);

    private void ImportFromDetectedSource(object sender, bool createNewSpace)
    {
        if (sender is not Button { Tag: DetectedBrowserSource source })
            return;

        try
        {
            var parsed = BrowserImportService.ParseChromiumBookmarksJson(File.ReadAllText(source.BookmarksPath));
            ImportBookmarksRequested?.Invoke(this, (source.Name, parsed, createNewSpace));
            ImportStatusText.Text = $"Imported {parsed.TotalCount} bookmarks from {source.Name}.";
        }
        catch (Exception ex)
        {
            ImportStatusText.Text = $"Import failed: {ex.Message}";
        }
    }

    private void ImportHtmlBookmarks_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Import HTML Bookmarks",
            Filter = "HTML Bookmarks (*.html;*.htm)|*.html;*.htm|All files (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) != true)
            return;

        try
        {
            var parsed = BrowserImportService.ParseNetscapeHtmlBookmarks(File.ReadAllText(dlg.FileName));
            ImportBookmarksRequested?.Invoke(this, (Path.GetFileNameWithoutExtension(dlg.FileName), parsed, false));
            ImportStatusText.Text = $"Imported {parsed.TotalCount} bookmarks from HTML.";
        }
        catch (Exception ex)
        {
            ImportStatusText.Text = $"Import failed: {ex.Message}";
        }
    }

    private void ExportBackup_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "Export Search Browser Backup",
            Filter = "Encrypted Search Backup (*.searchbackup)|*.searchbackup",
            DefaultExt = ".searchbackup",
            FileName = $"SearchBrowser_Backup_{DateTime.Now:yyyyMMdd}.searchbackup"
        };
        if (dlg.ShowDialog(this) != true)
            return;

        var passphraseWindow = new BackupPassphraseWindow(this, confirmPassphrase: true);
        if (passphraseWindow.ShowDialog() != true)
            return;
        var passphrase = passphraseWindow.TakePassphrase();
        try
        {
            BrowserImportService.ExportBackup(dlg.FileName, _app.Settings, _app.Session, _app.Bookmarks, passphrase);
            ImportStatusText.Text = $"Exported portable encrypted backup to {Path.GetFileName(dlg.FileName)}.";
        }
        catch (Exception ex)
        {
            ImportStatusText.Text = $"Export failed: {ex.Message}";
        }
        finally
        {
            passphrase = string.Empty;
        }
    }

    private void RestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        if (_isPrivate)
            return;

        var dlg = new OpenFileDialog
        {
            Title = "Restore Search Browser Backup",
            Filter = "Search Backup (*.searchbackup;*.json)|*.searchbackup;*.json"
        };
        if (dlg.ShowDialog(this) != true)
            return;

        try
        {
            string? passphrase = null;
            if (BrowserImportService.RequiresPassphrase(dlg.FileName))
            {
                var passphraseWindow = new BackupPassphraseWindow(this, confirmPassphrase: false);
                if (passphraseWindow.ShowDialog() != true)
                    return;
                passphrase = passphraseWindow.TakePassphrase();
            }

            SearchBackupBundle bundle;
            try
            {
                bundle = BrowserImportService.ImportBackup(dlg.FileName, passphrase);
            }
            finally
            {
                passphrase = string.Empty;
            }
            var tabCount = bundle.Spaces.Sum(space => space.Tabs.Count);
            var bookmarkSummary = bundle.Bookmarks == null
                ? "Bookmarks: keep current bookmarks because this older backup has no bookmark field."
                : $"Bookmarks: replace with {bundle.Bookmarks.Count}.";
            var securityNote = bundle.WasEncrypted
                ? "The backup is encrypted."
                : "This legacy JSON backup is unencrypted. It can restore saved tab URLs. The importer clears site permissions and proxies, resets custom DNS, filter lists, and custom search, disables filter auto-updates, and turns off live suggestions and remote icons.";
            var confirmation = $"This will replace settings, {bundle.Spaces.Count} Space(s), and {tabCount} tab(s). {bookmarkSummary}\n\n{securityNote}\n\nA local recovery point will be saved before changes. Continue?";
            if (!SearchDialogWindow.Confirm(
                    this,
                    "Confirm backup restore",
                    confirmation,
                    confirmLabel: "Restore Backup",
                    cancelLabel: "Cancel",
                    eyebrow: "BACKUP & RESTORE",
                    isWarning: !bundle.WasEncrypted))
                return;

            var recoveryPoints = CaptureRequiredRecoveryPoints();

            if (RestoreBackupRequested?.Invoke(bundle, recoveryPoints) != true)
            {
                RefreshRecoverySnapshots();
                throw new IOException("The browser could not save all restored data. Recovery points remain available.");
            }
            ImportStatusText.Text = bundle.WasEncrypted
                ? $"Restored {bundle.Spaces.Count} Space(s), {tabCount} tab(s), settings, and {(bundle.Bookmarks?.Count.ToString() ?? "existing")} bookmark(s)."
                : $"Restored {bundle.Spaces.Count} Space(s) and {tabCount} tab(s). Unsafe network settings were reset.";
        }
        catch (Exception ex)
        {
            RefreshRecoverySnapshots();
            ImportStatusText.Text = $"Restore failed: {ex.Message}";
        }
    }

    private void RefreshRecoverySnapshots_Click(object sender, RoutedEventArgs e) => RefreshRecoverySnapshots();

    private IReadOnlyList<RecoverySnapshot> CaptureRequiredRecoveryPoints()
    {
        var snapshots = new List<RecoverySnapshot>();
        foreach (var kind in new[] { RecoveryDataKind.Settings, RecoveryDataKind.Session, RecoveryDataKind.Bookmarks })
        {
            var snapshot = _app.Storage.Recovery.Capture(kind, force: true)
                           ?? throw new IOException($"Could not save a recovery point for {kind}.");
            snapshots.Add(snapshot);
        }
        return snapshots;
    }

    private void RecoverySnapshotsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        RestoreRecoverySnapshotButton.IsEnabled = !_isPrivate && RecoverySnapshotsList.SelectedItem is RecoverySnapshot;
    }

    private void RefreshRecoverySnapshots()
    {
        try
        {
            var snapshots = _app.Storage.Recovery.ListSnapshots();
            RecoverySnapshotsList.ItemsSource = snapshots;
            RecoveryEmptyText.Visibility = snapshots.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            RestoreRecoverySnapshotButton.IsEnabled = false;
            RecoveryStatusText.Text = string.Empty;
        }
        catch (Exception ex)
        {
            RecoverySnapshotsList.ItemsSource = Array.Empty<RecoverySnapshot>();
            RecoveryEmptyText.Visibility = Visibility.Visible;
            RecoveryStatusText.Text = $"Could not list recovery snapshots: {ex.Message}";
        }
    }

    private void RestoreRecoverySnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (_isPrivate)
            return;
        if (RecoverySnapshotsList.SelectedItem is not RecoverySnapshot snapshot)
            return;

        var captured = snapshot.CapturedUtc.ToLocalTime().ToString("g");
        if (!SearchDialogWindow.Confirm(
                this,
                "Restore local recovery snapshot",
                $"Restore {snapshot.Kind} from {captured}? Current {snapshot.Kind} data will be saved as a recovery point first.",
                confirmLabel: "Restore",
                cancelLabel: "Cancel",
                eyebrow: "LOCAL RECOVERY",
                isWarning: true))
            return;

        try
        {
            _app.Storage.Recovery.Restore(snapshot);
            RecoverySnapshotRestoredRequested?.Invoke(this, snapshot.Kind);
            RefreshRecoverySnapshots();
            RecoveryStatusText.Text = $"Restored {snapshot.Kind} from {captured}.";
        }
        catch (Exception ex)
        {
            RecoveryStatusText.Text = $"Recovery failed: {ex.Message}";
        }
    }

    private void LoadSyncConfiguration()
    {
        try
        {
            var config = _syncService.LoadConfiguration();
            SyncFolderPathBox.Text = config.FolderPath;
            RememberSyncPassphraseCheck.IsChecked = config.RememberPassphrase;
            SyncStatusText.Text = string.IsNullOrWhiteSpace(config.FolderPath)
                ? "Sync is off. Choose a folder to set it up."
                : "Sync folder configured. Choose Sync Now to inspect changes.";
        }
        catch (Exception ex)
        {
            SyncStatusText.Text = $"Could not load sync settings: {ex.Message}";
        }
    }

    private void BrowseSyncFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose a folder managed by your cloud sync app",
            Multiselect = false
        };
        if (dialog.ShowDialog(this) == true)
            SyncFolderPathBox.Text = dialog.FolderName;
    }

    private void SaveSyncSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_isPrivate)
            return;

        var rememberPassphrase = RememberSyncPassphraseCheck.IsChecked == true;
        string? passphrase = null;
        if (rememberPassphrase)
        {
            var dialog = new BackupPassphraseWindow(this, confirmPassphrase: true);
            if (dialog.ShowDialog() != true)
                return;
            passphrase = dialog.TakePassphrase();
        }

        try
        {
            _syncService.Configure(SyncFolderPathBox.Text, rememberPassphrase, passphrase);
            LoadSyncConfiguration();
            SyncStatusText.Text = rememberPassphrase
                ? "Sync folder saved. Passphrase is protected for this Windows account."
                : "Sync folder saved. Search Browser will ask for the passphrase each time.";
        }
        catch (Exception ex)
        {
            SyncStatusText.Text = $"Could not save sync settings: {ex.Message}";
        }
        finally
        {
            passphrase = string.Empty;
        }
    }

    private void SyncNow_Click(object sender, RoutedEventArgs e)
    {
        if (_isPrivate)
            return;

        string? passphrase = null;
        try
        {
            var config = _syncService.LoadConfiguration();
            if (string.IsNullOrWhiteSpace(config.FolderPath))
            {
                SyncStatusText.Text = "Choose and save a synced folder first.";
                return;
            }
            if (!Directory.Exists(config.FolderPath))
            {
                SyncStatusText.Text = "The sync folder is unavailable. Open the provider app and wait for it to become available.";
                return;
            }

            passphrase = _syncService.GetRememberedPassphrase();
            if (passphrase == null)
            {
                bool isNewSharedFolder = !File.Exists(Path.Combine(config.FolderPath, BrowserSyncService.SharedFileName));
                var dialog = new BackupPassphraseWindow(this, confirmPassphrase: isNewSharedFolder);
                if (dialog.ShowDialog() != true)
                    return;
                passphrase = dialog.TakePassphrase();
            }

            RunSync(passphrase);
        }
        catch (Exception ex)
        {
            SyncStatusText.Text = $"Sync failed: {ex.Message}";
        }
        finally
        {
            passphrase = string.Empty;
        }
    }

    private void RunSync(string passphrase)
    {
        var local = CreateCurrentBackupBundle();
        var inspection = _syncService.Inspect(local, passphrase);
        if (inspection.Status == BrowserSyncStatus.Failed)
        {
            SyncStatusText.Text = $"Sync failed: {inspection.Error}";
            return;
        }

        switch (inspection.Status)
        {
            case BrowserSyncStatus.NoChange:
                SyncStatusText.Text = "This device and the shared snapshot are up to date.";
                break;
            case BrowserSyncStatus.PublishLocal:
                PublishLocalChanges(local, passphrase, inspection.SharedFingerprint);
                break;
            case BrowserSyncStatus.ApplyShared:
                ConfirmAndApplyShared(local, passphrase, inspection);
                break;
            case BrowserSyncStatus.FirstSyncChoiceRequired:
                ResolveFirstSyncChoice(local, passphrase, inspection);
                break;
            case BrowserSyncStatus.ConflictChoiceRequired:
                ResolveConflictChoice(local, passphrase, inspection);
                break;
            default:
                SyncStatusText.Text = "Sync returned an unknown state.";
                break;
        }
    }

    private void ResolveFirstSyncChoice(SearchBackupBundle local, string passphrase, BrowserSyncResult inspection)
    {
        if (inspection.SharedFingerprint == null)
        {
            if (!SearchDialogWindow.Confirm(
                    this,
                    "Start browser sync",
                    "No shared snapshot exists. Publish this device's settings, Spaces, tabs, and bookmarks?",
                    confirmLabel: "Publish",
                    cancelLabel: "Cancel",
                    eyebrow: "BROWSER SYNC"))
                return;
            PublishLocalChanges(local, passphrase, null);
            return;
        }

        var choice = SearchDialogWindow.ChooseThreeWay(
            this,
            "Choose first sync state",
            "A shared snapshot already exists. Keep Local replaces the shared snapshot with this device's data. Use Shared replaces this device's data with the shared snapshot.",
            primaryLabel: "Keep Local",
            secondaryLabel: "Use Shared",
            tertiaryLabel: "Cancel",
            eyebrow: "BROWSER SYNC");
        if (choice == SearchDialogOutcome.Primary)
            PublishLocalChanges(local, passphrase, inspection.SharedFingerprint);
        else if (choice == SearchDialogOutcome.Secondary)
            ConfirmAndApplyShared(local, passphrase, inspection);
    }

    private void ResolveConflictChoice(SearchBackupBundle local, string passphrase, BrowserSyncResult inspection)
    {
        var choice = SearchDialogWindow.ChooseThreeWay(
            this,
            "Resolve sync conflict",
            "Both this device and the shared snapshot changed. Keep Local replaces the shared snapshot. Apply Shared replaces this device's data.",
            primaryLabel: "Keep Local",
            secondaryLabel: "Apply Shared",
            tertiaryLabel: "Cancel",
            eyebrow: "BROWSER SYNC",
            iconGlyph: "\uE7BA");
        if (choice == SearchDialogOutcome.Primary)
            PublishLocalChanges(local, passphrase, inspection.SharedFingerprint);
        else if (choice == SearchDialogOutcome.Secondary)
            ConfirmAndApplyShared(local, passphrase, inspection);
    }

    private void PublishLocalChanges(SearchBackupBundle local, string passphrase, string? expectedFingerprint)
    {
        var result = _syncService.Resolve(BrowserSyncResolution.PublishLocal, local, passphrase, expectedFingerprint);
        SyncStatusText.Text = result.Status == BrowserSyncStatus.PublishLocal
            ? "Published encrypted snapshot. Wait until your provider shows up to date before syncing another device."
            : $"Sync failed: {result.Error}";
    }

    private void ConfirmAndApplyShared(SearchBackupBundle local, string passphrase, BrowserSyncResult inspection)
    {
        var resolved = _syncService.Resolve(BrowserSyncResolution.UseShared, local, passphrase, inspection.SharedFingerprint);
        if (resolved.Status != BrowserSyncStatus.ApplyShared || resolved.SharedBundle == null || resolved.SharedFingerprint == null)
        {
            SyncStatusText.Text = $"Sync failed: {resolved.Error ?? "Shared snapshot is unavailable."}";
            return;
        }

        var bundle = resolved.SharedBundle;
        var tabCount = bundle.Spaces.Sum(space => space.Tabs.Count);
        var bookmarkCount = bundle.Bookmarks?.Count ?? 0;
        if (!SearchDialogWindow.Confirm(
                this,
                "Apply shared browser data",
                $"Apply shared state? This replaces settings, {bundle.Spaces.Count} Space(s), {tabCount} tab(s), and {bookmarkCount} bookmark(s). A local recovery point will be saved first.",
                confirmLabel: "Apply Shared",
                cancelLabel: "Cancel",
                eyebrow: "BROWSER SYNC",
                isWarning: true))
            return;

        try
        {
            var recoveryPoints = CaptureRequiredRecoveryPoints();
            if (RestoreBackupRequested == null)
                throw new InvalidOperationException("The browser window cannot apply shared state.");

            if (RestoreBackupRequested.Invoke(bundle, recoveryPoints) != true)
            {
                RefreshRecoverySnapshots();
                throw new IOException("The browser could not save all shared data. The sync baseline was not advanced; recovery points remain available.");
            }
            _syncService.CompleteSharedApply(resolved.SharedFingerprint);
            RefreshRecoverySnapshots();
            SyncStatusText.Text = "Applied shared state. Wait until your provider shows up to date before syncing another device.";
        }
        catch (Exception ex)
        {
            RefreshRecoverySnapshots();
            SyncStatusText.Text = $"Could not apply shared state: {ex.Message}";
        }
    }

    private SearchBackupBundle CreateCurrentBackupBundle() => new()
    {
        SchemaVersion = 2,
        ExportedUtc = DateTime.UtcNow,
        AppVersion = AppUpdateService.CurrentVersion,
        Settings = _app.Settings,
        Spaces = _app.Session.Spaces.ToList(),
        ActiveSpaceId = _app.Session.ActiveSpaceId,
        Bookmarks = _app.Bookmarks.ToList()
    };

    // --- History & Downloads ---
    private void HistorySearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        RefreshHistoryList(HistorySearchBox.Text);
    }

    private void RefreshHistoryList(string query)
    {
        var q = (query ?? string.Empty).Trim();
        var filtered = string.IsNullOrEmpty(q)
            ? _app.History.Take(300).ToList()
            : _app.History.Where(h =>
                h.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                h.Url.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(300).ToList();
        HistoryListBox.ItemsSource = filtered;
    }

    private void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        _app.History.Clear();
        _app.Storage.SaveHistory(_app.History);
        RefreshHistoryList(string.Empty);
    }

    private void HistoryListBox_Open(object sender, MouseButtonEventArgs e)
    {
        for (var cur = e.OriginalSource as DependencyObject; cur != null; cur = VisualTreeHelper.GetParent(cur))
        {
            if (cur is Button)
                return;
        }

        if (HistoryListBox.SelectedItem is HistoryEntry entry && !string.IsNullOrWhiteSpace(entry.Url))
        {
            OpenUrlRequested?.Invoke(this, entry.Url);
            Close();
        }
    }

    private void DeleteHistoryItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: HistoryEntry entry })
        {
            _app.History.Remove(entry);
            _app.Storage.SaveHistory(_app.History);
            RefreshHistoryList(HistorySearchBox.Text);
            e.Handled = true;
        }
    }

    private void PauseDownload_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: DownloadItem item })
            item.Pause();
    }

    private void ResumeDownload_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: DownloadItem item })
            item.Resume();
    }

    private void CancelDownload_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: DownloadItem item })
            item.Cancel();
    }

    private void OpenDownload_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path })
            UiShellHelper.OpenDownloadedFileWithPrompt(this, path, _app.Storage.LogError, "OpenDownload_Click");
    }

    private void RevealDownload_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path } && File.Exists(path))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
    }

    // --- Interactive Shortcuts Remapper ---
    private void RefreshShortcutsList()
    {
        ShortcutsList.ItemsSource = ShortcutService.Actions.Select(a => new ShortcutRowItem
        {
            ActionId = a.ActionId,
            Label = a.Label,
            Category = a.Category,
            GestureLabel = _capturingActionId == a.ActionId
                ? "Press keys... (Esc cancel)"
                : ShortcutService.GetEffectiveGesture(a.ActionId, _app.Settings)
        }).ToList();
    }

    private void RemapShortcut_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string actionId })
        {
            _capturingActionId = actionId;
            ShortcutHintText.Text = "Press new key combination now (Esc cancels)...";
            RefreshShortcutsList();
        }
    }

    private void ResetShortcuts_Click(object sender, RoutedEventArgs e)
    {
        _capturingActionId = null;
        _app.Settings.CustomShortcuts.Clear();
        _app.Storage.SaveSettings(_app.Settings);
        ShortcutHintText.Text = "Reset all shortcuts to defaults.";
        RefreshShortcutsList();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (string.IsNullOrEmpty(_capturingActionId))
        {
            if (e.Key == Key.Escape && !string.IsNullOrEmpty(SettingsSearchBox.Text))
            {
                SettingsSearchBox.Clear();
                e.Handled = true;
            }
            return;
        }

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            _capturingActionId = null;
            ShortcutHintText.Text = "Click any shortcut badge to remap it. Press Esc to cancel.";
            RefreshShortcutsList();
            e.Handled = true;
            return;
        }

        var formatted = ShortcutService.FormatKeyEvent(key, Keyboard.Modifiers);
        if (string.IsNullOrEmpty(formatted))
        {
            e.Handled = true;
            return;
        }

        if (!ShortcutService.IsValidCustomGesture(key, Keyboard.Modifiers))
        {
            ShortcutHintText.Text = "Include Ctrl or Alt (or use F1-F12) for custom shortcuts.";
            e.Handled = true;
            return;
        }

        var conflict = ShortcutService.FindConflictingAction(formatted, _capturingActionId, _app.Settings);
        _app.Settings.CustomShortcuts[_capturingActionId] = formatted;
        _app.Storage.SaveSettings(_app.Settings);

        ShortcutHintText.Text = conflict != null
            ? $"Assigned {formatted} (note: conflicts with '{conflict}')."
            : $"Assigned {formatted}.";

        _capturingActionId = null;
        RefreshShortcutsList();
        e.Handled = true;
    }

    // --- Bookmarks Manager ---
    private void RefreshBookmarksList(string? filter = null)
    {
        var query = (filter ?? BookmarkSearchBox.Text ?? "").Trim();
        var all = _app.Bookmarks.ToList();
        var filtered = string.IsNullOrEmpty(query)
            ? all
            : all.Where(b => b.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                             b.Url.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                             b.Folder.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        foreach (var b in filtered)
        {
            if (b.FaviconImage == null)
            {
                var cached = _app.Favicons.TryGetCached(b.DisplayHost);
                if (cached != null)
                {
                    b.FaviconImage = cached;
                }
            }
        }

        BookmarksListBox.ItemsSource = filtered;
        BookmarkEmptyText.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        BookmarkStatusText.Text = $"{filtered.Count} saved bookmark{(filtered.Count == 1 ? "" : "s")}";
    }

    private void BookmarkSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        RefreshBookmarksList(BookmarkSearchBox.Text);
    }

    private void BookmarkInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            AddBookmark_Click(sender, e);
            e.Handled = true;
        }
    }

    private void AddBookmark_Click(object sender, RoutedEventArgs e)
    {
        var title = BookmarkTitleInput.Text.Trim();
        var url = BookmarkUrlInput.Text.Trim();
        var folder = BookmarkFolderInput.Text.Trim();
        if (string.IsNullOrEmpty(url)) return;

        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("search://", StringComparison.OrdinalIgnoreCase))
        {
            url = $"https://{url}";
        }

        if (!WebViewPrivacyPolicyService.IsSafeTopLevelNavigationUrl(url))
        {
            BookmarkStatusText.Text = "Invalid bookmark URL. Use a valid http(s) address without embedded credentials.";
            return;
        }

        if (Uri.TryCreate(url, UriKind.Absolute, out var parsedUri) &&
            (parsedUri.Scheme == Uri.UriSchemeHttp || parsedUri.Scheme == Uri.UriSchemeHttps))
        {
            url = parsedUri.AbsoluteUri;
        }

        if (string.IsNullOrEmpty(title))
            title = SearchEngineService.GetDisplayHost(url);
        if (string.IsNullOrEmpty(folder))
            folder = "Bookmarks Bar";

        _app.Bookmarks.Insert(0, new BookmarkItem
        {
            Title = title,
            Url = url,
            Folder = folder,
            CreatedUtc = DateTime.UtcNow
        });
        _app.SaveBookmarks();

        BookmarkTitleInput.Clear();
        BookmarkUrlInput.Clear();
        BookmarkFolderInput.Clear();
        RefreshBookmarksList();
    }

    private void DeleteBookmark_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: BookmarkItem item })
        {
            _app.Bookmarks.Remove(item);
            _app.SaveBookmarks();
            RefreshBookmarksList();
        }
    }

    private void OpenBookmark_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string url } && !string.IsNullOrWhiteSpace(url))
        {
            OpenUrlRequested?.Invoke(this, url);
            Close();
        }
    }

    private void BookmarksListBox_Open(object sender, MouseButtonEventArgs e)
    {
        if (BookmarksListBox.SelectedItem is BookmarkItem item && !string.IsNullOrWhiteSpace(item.Url))
        {
            OpenUrlRequested?.Invoke(this, item.Url);
            Close();
        }
    }

    private void ExportBookmarksHtml_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "Export Bookmarks as HTML",
            FileName = "bookmarks.html",
            Filter = "HTML Files (*.html)|*.html|All Files (*.*)|*.*"
        };
        if (dlg.ShowDialog() == true)
        {
            try
            {
                _app.Storage.ExportBookmarksHtml(dlg.FileName, _app.Bookmarks);
                BookmarkStatusText.Text = $"Exported {_app.Bookmarks.Count} bookmarks to {Path.GetFileName(dlg.FileName)}.";
            }
            catch (Exception ex)
            {
                BookmarkStatusText.Text = $"Export failed: {ex.Message}";
            }
        }
    }

    private void ImportBookmarksHtml_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Import Bookmarks HTML File",
            Filter = "HTML Bookmarks (*.html;*.htm)|*.html;*.htm|All Files (*.*)|*.*"
        };
        if (dlg.ShowDialog() == true)
        {
            try
            {
                var html = File.ReadAllText(dlg.FileName);
                var parsed = BrowserImportService.ParseNetscapeHtmlBookmarks(html);
                int added = 0;
                foreach (var b in parsed.TopLevelBookmarks)
                {
                    if (WebViewPrivacyPolicyService.IsSafeTopLevelNavigationUrl(b.Url) &&
                        !_app.Bookmarks.Any(existing => string.Equals(existing.Url, b.Url, StringComparison.OrdinalIgnoreCase)))
                    {
                        _app.Bookmarks.Add(new BookmarkItem { Title = b.Title, Url = b.Url, Folder = "Bookmarks Bar" });
                        added++;
                    }
                }
                foreach (var folder in parsed.Folders)
                {
                    foreach (var b in folder.Bookmarks)
                    {
                        if (WebViewPrivacyPolicyService.IsSafeTopLevelNavigationUrl(b.Url) &&
                            !_app.Bookmarks.Any(existing => string.Equals(existing.Url, b.Url, StringComparison.OrdinalIgnoreCase)))
                        {
                            _app.Bookmarks.Add(new BookmarkItem { Title = b.Title, Url = b.Url, Folder = folder.Name });
                            added++;
                        }
                    }
                }
                _app.SaveBookmarks();
                RefreshBookmarksList();
                BookmarkStatusText.Text = $"Imported {added} new bookmark{(added == 1 ? "" : "s")}.";
            }
            catch (Exception ex)
            {
                BookmarkStatusText.Text = $"Import failed: {ex.Message}";
            }
        }
    }

    // --- History Range Deletion ---
    private void ClearHistoryHour_Click(object sender, RoutedEventArgs e)
    {
        _app.ClearHistoryRange(TimeSpan.FromHours(1));
        RefreshHistoryList(HistorySearchBox.Text);
    }

    private void ClearHistory24Hours_Click(object sender, RoutedEventArgs e)
    {
        _app.ClearHistoryRange(TimeSpan.FromHours(24));
        RefreshHistoryList(HistorySearchBox.Text);
    }

    private void ClearHistory7Days_Click(object sender, RoutedEventArgs e)
    {
        _app.ClearHistoryRange(TimeSpan.FromDays(7));
        RefreshHistoryList(HistorySearchBox.Text);
    }

    private void ClearHistoryAllTime_Click(object sender, RoutedEventArgs e)
    {
        _app.ClearHistoryRange(null);
        HistorySearchBox.Clear();
        RefreshHistoryList(string.Empty);
    }

    // --- Downloads Status & Clear Completed ---
    private void RefreshDownloadsStatus()
    {
        var completedCount = _app.Downloads.Count(d => d.IsCompleted || d.State == DownloadState.Cancelled);
        ClearCompletedDownloadsBtn.IsEnabled = completedCount > 0;
        DownloadsStatusText.Text = $"{_app.Downloads.Count} total download{(_app.Downloads.Count == 1 ? "" : "s")} ({completedCount} completed/cancelled)";
        DownloadsEmptyText.Visibility = _app.Downloads.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DownloadsListBox.ItemsSource = _app.Downloads;
    }

    private void ClearCompletedDownloads_Click(object sender, RoutedEventArgs e)
    {
        var toRemove = _app.Downloads.Where(d => d.IsCompleted || d.State == DownloadState.Cancelled).ToList();
        foreach (var item in toRemove)
        {
            _app.Downloads.Remove(item);
        }
        _app.SaveDownloads();
        RefreshDownloadsStatus();
    }
}
