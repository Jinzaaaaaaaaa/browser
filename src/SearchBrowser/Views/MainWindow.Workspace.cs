using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using SearchBrowser.Controls;
using SearchBrowser.Helpers;
using SearchBrowser.Models;
using SearchBrowser.Services;

namespace SearchBrowser.Views;

public partial class MainWindow : Window
{
    private void InitializeWorkspace(string? initialUrl = null)
    {
        if (_isPrivate)
        {
            PrivateBadgeBorder.Visibility = Visibility.Visible;
            TopSpaceBadgeBtn.Visibility = Visibility.Collapsed;
            SpaceDockBorder.Visibility = Visibility.Collapsed;

            var privateSpace = new Space
            {
                Id = $"private_{Guid.NewGuid():N}",
                Name = "Private",
                Icon = "🕶",
                AccentHex = "#A78BFA",
                ProxyServer = _initialSpace?.ProxyServer ?? string.Empty
            };
            var tab = new BrowserTab { SpaceId = privateSpace.Id };
            tab.PropertyChanged += Tab_PropertyChanged;
            privateSpace.Tabs.Add(tab);
            privateSpace.ActiveTabId = tab.Id;
            privateSpace.RefreshViews();
            SwitchToSpace(privateSpace, focusContent: false);
            if (!string.IsNullOrWhiteSpace(initialUrl))
                OpenNewTab(initialUrl, switchToTab: true);
            return;
        }

        foreach (var space in _app.Session.Spaces)
        {
            space.RefreshViews();
            foreach (var tab in space.Tabs)
            {
                tab.PropertyChanged += Tab_PropertyChanged;
                if (!tab.IsNewTabPage)
                {
                    tab.FaviconImage = _app.Favicons.TryGetCached(tab.DisplayHost);
                }
            }
        }

        SpaceDockList.ItemsSource = _app.Session.Spaces;

        var active = (_initialSpace != null && _app.Session.Spaces.Contains(_initialSpace) ? _initialSpace : null)
                     ?? _app.Session.Spaces.FirstOrDefault(s => s.Id == _app.Session.ActiveSpaceId)
                     ?? _app.Session.Spaces[0];
        SwitchToSpace(active, focusContent: false);

        if (!string.IsNullOrWhiteSpace(initialUrl))
        {
            OpenNewTab(initialUrl, switchToTab: true);
        }
    }

    private BrowserPaneHost GetOrCreatePane(Space space, BrowserTab tab)
    {
        if (_panesByTabId.TryGetValue(tab.Id, out var existing))
        {
            existing.UpdateSpace(space);
            return existing;
        }

        var pane = new BrowserPaneHost(_app, space, tab, _isPrivate);
        pane.Visibility = Visibility.Collapsed;
        pane.PermissionPromptHandler = PromptPermissionAsync;
        pane.SpacesProvider = () => _app.Session.Spaces;
        pane.OpenNewTabRequested += (_, uri) => Dispatcher.BeginInvoke(() => OpenNewTab(uri, switchToTab: true));
        pane.CreatePopupPaneHandler = () =>
        {
            if (!IsVisible || !space.Tabs.Contains(tab)) return null;
            if (_activeSpace != space) SwitchToSpace(space, focusContent: false);
            return GetOrCreatePane(space, OpenNewTab());
        };
        pane.CloseRequested += (_, _) => Dispatcher.BeginInvoke(() => CloseTab(tab, animate: false));
        pane.OpenLinkInSplitRequested += (_, uri) => Dispatcher.BeginInvoke(() =>
        {
            var t = OpenNewTab(uri, switchToTab: false);
            OpenTabInSplitView(t);
        });
        pane.SendToSpaceRequested += (_, data) => Dispatcher.BeginInvoke(() => HandleSendToSpace(tab, data.TargetSpaceId, data.Url));
        pane.NavigateInputRequested += (_, raw) => Dispatcher.BeginInvoke(() => NavigateTab(tab, raw));
        pane.FullScreenElementChanged += (_, fs) => Dispatcher.BeginInvoke(() => SetFullscreen(fs));
        pane.ShortcutKeyPressed += (_, args) => HandleShortcut(args);
        pane.PaneFocused += (_, _) => Dispatcher.BeginInvoke(() => FocusPaneTab(tab));
        pane.CloseSplitPaneRequested += (_, _) => Dispatcher.BeginInvoke(() => RemoveFromSplitView(tab.Id));
        pane.LinkPeekRequested += (_, data) => Dispatcher.BeginInvoke(() => OpenLinkPeek(data.Url, data.Title));
        pane.ElementZapped += (_, data) => Dispatcher.BeginInvoke(() => SaveZappedElement(data.Host, data.Selector));
        pane.ZapperStateChanged += (_, _) => Dispatcher.BeginInvoke(UpdateActiveTabChrome);
        pane.ToggleReadingModeRequested += (_, _) => Dispatcher.BeginInvoke(() => _ = ToggleReadingModeAsync());
        pane.TogglePiPRequested += (_, _) => Dispatcher.BeginInvoke(() => _ = TriggerPiPAsync());
        pane.ToggleZapperRequested += (_, _) => Dispatcher.BeginInvoke(() => _ = ToggleZapperAsync());
        pane.PasswordSavePromptRequested += (_, data) => Dispatcher.BeginInvoke(() => PromptSavePassword(data.Host, data.Username, data.Password));
        pane.UpdateRequested += (_, rel) => Dispatcher.BeginInvoke(new Action(async () =>
            await AppUpdateService.LaunchReleaseUpdateAsync(this, _app, rel, pane.SetUpdateActionStatus)));
        pane.ZoomChanged += (_, factor) => Dispatcher.BeginInvoke(() => OnPaneZoomChanged(tab, factor));
        pane.AdBlocked += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (!_isPrivate)
                _app.Session.TotalAdsBlocked++;
            if (_activeTab?.Id == tab.Id)
                UpdateActiveTabChrome();
        });
        string? recordedVisitId = null;
        pane.DocumentTitleUpdated += (_, _) =>
        {
            if (!_isPrivate) _app.UpdateHistoryTitle(recordedVisitId, tab.Url, tab.Title);
        };
        pane.NavigationSucceeded += (_, _) =>
        {
            if (!_isPrivate)
            {
                recordedVisitId = _app.RecordHistory(tab.Url, tab.Title, space.Id);
                SaveSessionQuietly();
            }
        };

        _panesByTabId[tab.Id] = pane;
        TabStageGrid.Children.Add(pane);
        return pane;
    }

    private void SwitchToSpace(Space space, bool focusContent = true)
    {
        var prevSpace = _activeSpace;
        _openingTabIds.Clear();
        _activeSpace = space;
        if (!_isPrivate)
        {
            _app.Session.ActiveSpaceId = space.Id;
            foreach (var s in _app.Session.Spaces)
                s.IsActive = s.Id == space.Id;
        }
        else
        {
            space.IsActive = true;
        }

        if (space.Tabs.Count == 0)
        {
            var tab = new BrowserTab { SpaceId = space.Id };
            tab.PropertyChanged += Tab_PropertyChanged;
            space.Tabs.Add(tab);
            space.ActiveTabId = tab.Id;
        }

        var targetTab = space.Tabs.FirstOrDefault(t => t.Id == space.ActiveTabId) ?? space.Tabs[0];
        space.ActiveTabId = targetTab.Id;
        space.RefreshViews();

        DataContext = space;
        PinnedTabsList.ItemsSource = space.PinnedTabs;
        FoldersList.ItemsSource = space.Folders;
        RegularTabsList.ItemsSource = space.RegularTabs;
        TopBarTabsList.ItemsSource = space.Tabs;

        UpdateTopSpaceBadge(space);

        ActivateTab(targetTab, focusContent);
        if (prevSpace != null && prevSpace.Id != space.Id)
            AnimationHelper.PopElement(TopSpaceBadgeBtn, 1.14, 0, 190);
        UpdateTopTabWidth(animate: false);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            UpdateTopBarPill(animate: false);
            UpdateSidebarPill(animate: false);
        });
        SaveSessionQuietly();
    }

    private void ActivateTab(BrowserTab tab, bool focusContent = true, bool animatePill = true)
    {
        if (_activeSpace == null)
            _activeSpace = _app.Session.Spaces.FirstOrDefault(s => s.Id == tab.SpaceId) ?? _app.Session.Spaces[0];

        var prevTab = _activeTab;
        bool tabChanged = prevTab?.Id != tab.Id;
        var now = DateTime.UtcNow;
        bool isRapidSwitch = (now - _lastTabSwitchUtc).TotalMilliseconds < 350;
        _lastTabSwitchUtc = now;

        if (prevTab != null &&
            tabChanged &&
            !isRapidSwitch &&
            !prevTab.IsNewTabPage &&
            _panesByTabId.TryGetValue(prevTab.Id, out var prevPane))
        {
            _ = prevPane.CaptureTabPreviewAsync();
        }

        _activeTab = tab;
        _activeSpace.ActiveTabId = tab.Id;
        tab.LastActiveUtc = now;
        _sessionDirty = true;

        if (tabChanged)
        {
            CloseTransientStageOverlays();
            if (TopOmniboxPopup.IsOpen)
                TopOmniboxPopup.IsOpen = false;
            CancelOmniboxSuggestions();
            if (TopOmniboxSuggestionsList.ItemsSource != null)
                TopOmniboxSuggestionsList.ItemsSource = null;

            var targetOmniboxText = tab.IsNewTabPage ? string.Empty : tab.Url;
            if (!string.Equals(TopOmniboxInput.Text, targetOmniboxText, StringComparison.Ordinal))
            {
                _isUpdatingOmniboxFromTab = true;
                try
                {
                    TopOmniboxInput.Text = targetOmniboxText;
                }
                finally
                {
                    _isUpdatingOmniboxFromTab = false;
                }
            }
        }

        if (_activeSpace.SplitTabIds.Count > 1 && !_activeSpace.SplitTabIds.Contains(tab.Id))
        {
            // Keep split layout active when switching between panes in split view;
            // clicking a non-split tab switches cleanly to single-pane view of that tab.
            _activeSpace.SplitTabIds.Clear();
        }

        _activeSpace.UpdateActiveFlags();
        UpdateStageLayout();
        UpdateActiveTabChrome();
        UpdateTopBarPill(animate: animatePill);
        UpdateSidebarPill(animate: animatePill);

        if (_panesByTabId.TryGetValue(tab.Id, out var pane))
        {
            pane.WakeIfSleeping();
            if (focusContent)
            {
                if (tab.IsNewTabPage)
                {
                    bool isTopBarMode = _app.Settings.LayoutMode == BrowserLayoutMode.TopBar;
                    if (isTopBarMode)
                    {
                        FocusTopOmnibox();
                    }
                    else
                    {
                        Win32WindowHelper.ReclaimWin32Focus(this);
                        pane.FocusContent();
                    }
                }
                else
                {
                    pane.FocusContent();
                }
            }
        }
    }

    private void FocusPaneTab(BrowserTab tab)
    {
        if (_activeSpace.Id != tab.SpaceId)
            return;

        if (_activeTab?.Id == tab.Id)
            return;

        if (_activeSpace.SplitTabIds.Count <= 1 || !_activeSpace.SplitTabIds.Contains(tab.Id))
            return;

        if (!_panesByTabId.TryGetValue(tab.Id, out var pane) || pane.Visibility != Visibility.Visible)
            return;

        _activeTab = tab;
        _activeSpace.ActiveTabId = tab.Id;
        tab.LastActiveUtc = DateTime.UtcNow;
        _activeSpace.UpdateActiveFlags();
        UpdateSplitHeaders();
        UpdateActiveTabChrome();
        UpdateTopBarPill(animate: true);
        UpdateSidebarPill(animate: true);
    }

    private void UpdateStageLayout()
    {
        // Determine visible pane IDs (1..4)
        var validSplits = _activeSpace.SplitTabIds
            .Where(id => _activeSpace.Tabs.Any(t => t.Id == id))
            .Distinct()
            .Take(4)
            .ToList();

        List<BrowserTab> visibleTabs;
        if (validSplits.Count > 1)
        {
            visibleTabs = validSplits.Select(id => _activeSpace.Tabs.First(t => t.Id == id)).ToList();
        }
        else if (_activeTab != null && _activeSpace.Tabs.Contains(_activeTab))
        {
            visibleTabs = [_activeTab];
        }
        else if (_activeSpace.Tabs.Count > 0)
        {
            visibleTabs = [_activeSpace.Tabs[0]];
            _activeTab = visibleTabs[0];
            _activeSpace.ActiveTabId = _activeTab.Id;
        }
        else
        {
            visibleTabs = [];
        }

        var visiblePanes = visibleTabs.Select(t => GetOrCreatePane(_activeSpace, t)).ToList();
        foreach (var vp in visiblePanes)
            vp.WakeIfSleeping();
        bool showSplitHeaders = visiblePanes.Count > 1;

        if (visiblePanes.Count == 1 && _activeSplitters.Count == 0 && TabStageGrid.ColumnDefinitions.Count == 1 && TabStageGrid.RowDefinitions.Count == 1)
        {
            var p = visiblePanes[0];
            foreach (var kvp in _panesByTabId)
            {
                if (kvp.Value == p)
                {
                    Grid.SetRow(p, 0);
                    Grid.SetColumn(p, 0);
                    Grid.SetRowSpan(p, 1);
                    Grid.SetColumnSpan(p, 1);
                    p.Visibility = Visibility.Visible;
                    p.SetMemoryUsageTarget(lowMemory: false);
                    p.SetSplitChrome(false, false);
                }
                else
                {
                    kvp.Value.Visibility = Visibility.Collapsed;
                    kvp.Value.SetMemoryUsageTarget(lowMemory: !kvp.Value.Tab.IsPlayingAudio);
                }
            }
            return;
        }

        // Remove only GridSplitters, NEVER remove BrowserPaneHosts (keeps WebView2 HWNDs alive!)
        foreach (var splitter in _activeSplitters)
            TabStageGrid.Children.Remove(splitter);
        _activeSplitters.Clear();

        TabStageGrid.RowDefinitions.Clear();
        TabStageGrid.ColumnDefinitions.Clear();

        foreach (var pane in _panesByTabId.Values)
            pane.Visibility = Visibility.Collapsed;

        if (visiblePanes.Count == 1)
        {
            TabStageGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            TabStageGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var p = visiblePanes[0];
            Grid.SetRow(p, 0);
            Grid.SetColumn(p, 0);
            Grid.SetRowSpan(p, 1);
            Grid.SetColumnSpan(p, 1);
            p.Visibility = Visibility.Visible;
            p.SetSplitChrome(false, false);
        }
        else if (visiblePanes.Count == 2)
        {
            TabStageGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 220 });
            TabStageGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
            TabStageGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 220 });
            TabStageGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            PlacePane(visiblePanes[0], 0, 0);
            AddSplitter(row: 0, col: 1, rowSpan: 1, colSpan: 1, vertical: true);
            PlacePane(visiblePanes[1], 0, 2);
        }
        else if (visiblePanes.Count == 3)
        {
            TabStageGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 180 });
            TabStageGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
            TabStageGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 180 });
            TabStageGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
            TabStageGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 180 });
            TabStageGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            PlacePane(visiblePanes[0], 0, 0);
            AddSplitter(row: 0, col: 1, rowSpan: 1, colSpan: 1, vertical: true);
            PlacePane(visiblePanes[1], 0, 2);
            AddSplitter(row: 0, col: 3, rowSpan: 1, colSpan: 1, vertical: true);
            PlacePane(visiblePanes[2], 0, 4);
        }
        else if (visiblePanes.Count >= 4)
        {
            TabStageGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 200 });
            TabStageGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
            TabStageGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 200 });

            TabStageGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 160 });
            TabStageGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(4) });
            TabStageGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 160 });

            PlacePane(visiblePanes[0], 0, 0);
            PlacePane(visiblePanes[1], 0, 2);
            PlacePane(visiblePanes[2], 2, 0);
            PlacePane(visiblePanes[3], 2, 2);

            AddSplitter(row: 0, col: 1, rowSpan: 3, colSpan: 1, vertical: true);
            AddSplitter(row: 1, col: 0, rowSpan: 1, colSpan: 3, vertical: false);
        }

        UpdateSplitHeaders();
        foreach (var pane in _panesByTabId.Values)
            pane.SetMemoryUsageTarget(lowMemory: pane.Visibility != Visibility.Visible && !pane.Tab.IsPlayingAudio);
        SplitCountText.Text = showSplitHeaders ? visiblePanes.Count.ToString() : string.Empty;
    }

    private void UpdateSplitHeaders()
    {
        bool show = _activeSpace.SplitTabIds.Count > 1;
        foreach (var kv in _panesByTabId)
        {
            kv.Value.SetSplitChrome(show, kv.Key == _activeTab?.Id);
        }
    }

    private static void PlacePane(BrowserPaneHost pane, int row, int col)
    {
        Grid.SetRow(pane, row);
        Grid.SetColumn(pane, col);
        Grid.SetRowSpan(pane, 1);
        Grid.SetColumnSpan(pane, 1);
        pane.Visibility = Visibility.Visible;
    }

    private void AddSplitter(int row, int col, int rowSpan, int colSpan, bool vertical)
    {
        var splitter = new GridSplitter
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            ResizeDirection = vertical ? GridResizeDirection.Columns : GridResizeDirection.Rows,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            ShowsPreview = false
        };
        splitter.SetResourceReference(BackgroundProperty, "BorderHairlineBrush");
        Grid.SetRow(splitter, row);
        Grid.SetColumn(splitter, col);
        Grid.SetRowSpan(splitter, rowSpan);
        Grid.SetColumnSpan(splitter, colSpan);
        _activeSplitters.Add(splitter);
        TabStageGrid.Children.Add(splitter);
    }

    private void Tab_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is BrowserTab tab && tab.Id == _activeTab?.Id)
        {
            _sessionDirty = true;
            Dispatcher.BeginInvoke(UpdateActiveTabChrome);
        }
    }

    private void UpdateTopSpaceBadge(Space space)
    {
        TopSpaceIconText.Text = space.Icon;
        TopSpaceBadgeBtn.ToolTip = $"Space: {space.Name} (click to switch, right-click to edit)";
        try
        {
            if (!string.IsNullOrWhiteSpace(space.AccentHex))
            {
                var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(space.AccentHex));
                brush.Freeze();
                TopSpaceBadgeBtn.BorderBrush = brush;
                return;
            }
        }
        catch
        {
            // Fallback to default theme border brush
        }
        TopSpaceBadgeBtn.SetResourceReference(BorderBrushProperty, "BorderStrongBrush");
    }

    private void UpdateActiveTabChrome()
    {
        if (_activeTab == null)
            return;

        bool isTopBarMode = _app.Settings.LayoutMode == BrowserLayoutMode.TopBar;

        _isUpdatingOmniboxFromTab = true;
        try
        {
            if (TopSecurityBtn.IsHitTestVisible == _activeTab.IsNewTabPage)
                TopSecurityBtn.IsHitTestVisible = !_activeTab.IsNewTabPage;

            if (_activeTab.IsNewTabPage)
            {
                var engineDisplay = SearchEngineService.GetDisplayName(_app.Settings.SearchEngine);
                var expectedPlaceholder = $"Search {engineDisplay} or type a URL";
                if (TopOmniboxPlaceholder.Text != expectedPlaceholder)
                    TopOmniboxPlaceholder.Text = expectedPlaceholder;

                if (!TopOmniboxInput.IsKeyboardFocused)
                {
                    if (!string.IsNullOrEmpty(TopOmniboxInput.Text))
                        TopOmniboxInput.Text = string.Empty;
                    if (TopOmniboxPlaceholder.Visibility != Visibility.Visible)
                        TopOmniboxPlaceholder.Visibility = Visibility.Visible;
                    if (TopOmniboxClearBtn.Visibility != Visibility.Collapsed)
                        TopOmniboxClearBtn.Visibility = Visibility.Collapsed;
                }

                if (TopSecurityIcon.Text != "\uE721")
                    TopSecurityIcon.Text = "\uE721";
                TopSecurityIcon.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                if (BookmarkStarBtn.Visibility != Visibility.Collapsed)
                    BookmarkStarBtn.Visibility = Visibility.Collapsed;

                var targetBorderVis = !isTopBarMode ? Visibility.Collapsed : Visibility.Visible;
                if (TopOmniboxBorder.Visibility != targetBorderVis)
                    TopOmniboxBorder.Visibility = targetBorderVis;
            }
            else
            {
                if (TopOmniboxBorder.Visibility != Visibility.Visible)
                    TopOmniboxBorder.Visibility = Visibility.Visible;
                if (!TopOmniboxInput.IsKeyboardFocused)
                {
                    if (TopOmniboxInput.Text != _activeTab.Url)
                        TopOmniboxInput.Text = _activeTab.Url;
                    if (TopOmniboxPlaceholder.Visibility != Visibility.Collapsed)
                        TopOmniboxPlaceholder.Visibility = Visibility.Collapsed;
                    if (TopOmniboxClearBtn.Visibility != Visibility.Collapsed)
                        TopOmniboxClearBtn.Visibility = Visibility.Collapsed;
                }

                var (secKind, secGlyph, secBrushKey) = GetUrlSecurityVisual(_activeTab.Url);
                if (TopSecurityIcon.Text != secGlyph)
                    TopSecurityIcon.Text = secGlyph;
                TopSecurityIcon.SetResourceReference(TextBlock.ForegroundProperty, secBrushKey);
                if (BookmarkStarBtn.Visibility != Visibility.Visible)
                    BookmarkStarBtn.Visibility = Visibility.Visible;
                bool isBookmarked = _app.Bookmarks.Any(b => string.Equals(b.Url, _activeTab.Url, StringComparison.OrdinalIgnoreCase));
                string starGlyph = isBookmarked ? "\uE735" : "\uE734";
                if (BookmarkStarGlyph.Text != starGlyph)
                    BookmarkStarGlyph.Text = starGlyph;
                BookmarkStarGlyph.SetResourceReference(TextBlock.ForegroundProperty, isBookmarked ? "FocusRingBrush" : "TextSecondaryBrush");
            }
        }
        finally
        {
            _isUpdatingOmniboxFromTab = false;
        }

        Title = _activeTab.IsNewTabPage ? "Xer" : $"{_activeTab.Title} — Xer";

        int zoomPct = (int)Math.Round(_activeTab.ZoomFactor * 100);
        TopZoomText.Text = $"{zoomPct}%";
        TopZoomBtn.Visibility = !_activeTab.IsNewTabPage && zoomPct != 100
            ? Visibility.Visible
            : Visibility.Collapsed;

        var loadingVis = (_activeTab.IsLoading && !TopOmniboxInput.IsKeyboardFocused)
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (LoadingDot.Visibility != loadingVis)
            LoadingDot.Visibility = loadingVis;
        UpdateStageLoadingAnimation(_activeTab.IsLoading);

        SideBackBtn.IsEnabled = _activeTab.CanGoBack;
        TopBackBtn.IsEnabled = _activeTab.CanGoBack;
        SideForwardBtn.IsEnabled = _activeTab.CanGoForward;
        TopForwardBtn.IsEnabled = _activeTab.CanGoForward;

        var reloadGlyph = _activeTab.IsLoading ? "\uE711" : "\uE72C";
        SideReloadBtn.Content = reloadGlyph;
        TopReloadBtn.Content = reloadGlyph;

        TopReloadBtn.IsEnabled = !_activeTab.IsNewTabPage || _activeTab.IsLoading;
        TopReloadBtn.Visibility = Visibility.Visible;
        ReaderBtn.IsEnabled = !_activeTab.IsNewTabPage;
        ReaderBtn.Visibility = Visibility.Visible;

        ShieldCountText.Text = _activeTab.BlockedCount > 0 ? _activeTab.BlockedCount.ToString() : string.Empty;
        var shieldMode = _activeTab.IsNewTabPage
            ? _app.Settings.DefaultShieldMode
            : SiteShieldModeStore.GetMode(_app.Settings, _activeTab.DisplayHost);
        _activeTab.ActiveShieldMode = shieldMode;
        bool shieldActive = (_app.Settings.AdBlockEnabled || _app.Settings.TrackerBlockEnabled) &&
                            (_activeTab.IsNewTabPage || shieldMode != SiteShieldMode.Off);
        ShieldFillPath.Visibility = shieldActive ? Visibility.Visible : Visibility.Collapsed;
        ShieldBtn.Opacity = shieldActive ? 1.0 : 0.5;
        ShieldBtn.SetResourceReference(
            ForegroundProperty,
            _activeTab.SuggestedRecoveryMode.HasValue
                ? "FocusRingBrush"
                : (shieldActive ? "TextPrimaryBrush" : "TextSecondaryBrush"));
        ShieldBtn.ToolTip = _activeTab.SuggestedRecoveryMode.HasValue
            ? $"Adaptive Shield ({shieldMode}): Page issue detected — Click to switch to Compatible"
            : shieldActive
                ? $"Adaptive Shield: {shieldMode} ({_activeTab.AdsBlockedCount} ads, {_activeTab.TrackersBlockedCount} trackers) — Click for options"
                : "Adaptive Shield: Off for this site — Click for options";

        ReaderBtn.Opacity = _activeTab.IsReadingMode ? 1.0 : 0.78;
        if (_activeTab.IsReadingMode)
            ReaderBtn.SetResourceReference(ForegroundProperty, "FocusRingBrush");
        else
            ReaderBtn.SetResourceReference(ForegroundProperty, "TextSecondaryBrush");

        bool zapActive = ActivePane()?.IsZapperActive == true;
        ZapperActiveDot.Visibility = zapActive ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyLayoutChrome(bool animate = false)
    {
        bool isSidebarMode = _app.Settings.LayoutMode == BrowserLayoutMode.Sidebar;
        bool showSidebar = isSidebarMode && !_app.Settings.SidebarCollapsed && !_isFullscreen;
        bool showTopBarChrome = !isSidebarMode && !_isFullscreen;

        SidebarCol.BeginAnimation(ColumnDefinition.WidthProperty, null);

        if (showSidebar)
        {
            var targetWidth = Math.Clamp(_app.Settings.SidebarWidth, 190, 420);
            SidebarPanel.Visibility = Visibility.Visible;
            SidebarSplitter.Visibility = Visibility.Visible;
            SplitterCol.Width = new GridLength(4);

            if (animate && SidebarCol.ActualWidth < 10)
            {
                SidebarCol.MinWidth = 0;
                SidebarCol.MaxWidth = 420;
                var anim = new GridLengthAnimation
                {
                    From = new GridLength(0),
                    To = new GridLength(targetWidth),
                    Duration = TimeSpan.FromMilliseconds(200),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                anim.Completed += (_, _) =>
                {
                    SidebarCol.MinWidth = 190;
                    SidebarCol.Width = new GridLength(targetWidth);
                };
                SidebarCol.BeginAnimation(ColumnDefinition.WidthProperty, anim);
            }
            else
            {
                SidebarCol.MinWidth = 190;
                SidebarCol.MaxWidth = 420;
                SidebarCol.Width = new GridLength(targetWidth);
            }
        }
        else
        {
            if (animate && SidebarPanel.Visibility == Visibility.Visible && SidebarCol.ActualWidth > 10)
            {
                SidebarCol.MinWidth = 0;
                var currentWidth = SidebarCol.ActualWidth;
                var anim = new GridLengthAnimation
                {
                    From = new GridLength(currentWidth),
                    To = new GridLength(0),
                    Duration = TimeSpan.FromMilliseconds(180),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                anim.Completed += (_, _) =>
                {
                    SidebarPanel.Visibility = Visibility.Collapsed;
                    SidebarSplitter.Visibility = Visibility.Collapsed;
                    SidebarCol.Width = new GridLength(0);
                    SplitterCol.Width = new GridLength(0);
                    TopExpandSidebarBtn.Visibility = (isSidebarMode && _app.Settings.SidebarCollapsed && !_isFullscreen)
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                };
                SidebarCol.BeginAnimation(ColumnDefinition.WidthProperty, anim);
            }
            else
            {
                SidebarPanel.Visibility = Visibility.Collapsed;
                SidebarSplitter.Visibility = Visibility.Collapsed;
                SidebarCol.MinWidth = 0;
                SidebarCol.Width = new GridLength(0);
                SplitterCol.Width = new GridLength(0);
            }
        }

        bool wasTopStripVisible = TopBarModeStrip.Visibility == Visibility.Visible;
        if (animate && wasTopStripVisible != showTopBarChrome)
            AnimationHelper.AnimateHeightToggle(TopBarModeStrip, 38, showTopBarChrome, showTopBarChrome ? 210 : 180);
        else
            TopBarModeStrip.Visibility = showTopBarChrome ? Visibility.Visible : Visibility.Collapsed;

        TopToolbarBorder.Visibility = _isFullscreen ? Visibility.Collapsed : Visibility.Visible;
        TopToolbarBorder.Height = 42;
        TopToolbarBorder.Padding = new Thickness(10, 5, 10, 5);
        ToolbarCaptionButtons.Visibility = (!showTopBarChrome && !_isFullscreen) ? Visibility.Visible : Visibility.Collapsed;
        TopSpaceBadgeBtn.Visibility = _isPrivate ? Visibility.Collapsed : Visibility.Visible;
        TopExpandSidebarBtn.Visibility = (isSidebarMode && _app.Settings.SidebarCollapsed && !_isFullscreen)
            ? Visibility.Visible
            : Visibility.Collapsed;
        TopNavButtons.Visibility = (!showSidebar) ? Visibility.Visible : Visibility.Collapsed;

        bool showBookmarks = !_isFullscreen && _app.Settings.ShowBookmarksBar;
        if (animate)
        {
            if ((BookmarksBar.Visibility == Visibility.Visible) != showBookmarks)
                AnimationHelper.AnimateHeightToggle(BookmarksBar, 32, showBookmarks, 220);
        }
        else
        {
            BookmarksBar.Visibility = showBookmarks ? Visibility.Visible : Visibility.Collapsed;
        }

        UpdateToolbarBalance(animate);

        if (_isFullscreen)
        {
            StageFrameBorder.BeginAnimation(MarginProperty, null);
            StageFrameBorder.Margin = new Thickness(0);
            StageFrameBorder.CornerRadius = new CornerRadius(0);
            StageFrameBorder.BorderThickness = new Thickness(0);
            StageFrameBorder.Padding = new Thickness(0);
        }
        else if (_app.Settings.RoundedContentFrame)
        {
            var targetMargin = showTopBarChrome ? new Thickness(8, 0, 8, 8) : new Thickness(0, 0, 8, 8);
            if (animate)
                AnimationHelper.AnimateMargin(StageFrameBorder, targetMargin, 200);
            else
                StageFrameBorder.Margin = targetMargin;
            StageFrameBorder.CornerRadius = new CornerRadius(8);
            StageFrameBorder.BorderThickness = new Thickness(1);
            StageFrameBorder.Padding = new Thickness(1);
        }
        else
        {
            BookmarksBar.BorderThickness = new Thickness(0);
            if (animate)
                AnimationHelper.AnimateMargin(StageFrameBorder, new Thickness(0), 200);
            else
                StageFrameBorder.Margin = new Thickness(0);
            StageFrameBorder.CornerRadius = new CornerRadius(0);
            StageFrameBorder.BorderThickness = new Thickness(0, 1, 0, 0);
            StageFrameBorder.Padding = new Thickness(0);
        }

        if (showTopBarChrome)
        {
            UpdateTopTabWidth(animate: false);
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => UpdateTopBarPill(animate: false));
        }
        else if (showSidebar)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => UpdateSidebarPill(animate: false));
        }

        foreach (var pane in _panesByTabId.Values)
        {
            pane.RefreshNewTabData();
        }

        UpdateActiveTabChrome();
    }

    private void UpdateToolbarBalance(bool animate = false)
    {
        if (TopToolbarLeftCol == null || TopToolbarRightCol == null || TopLeftCluster == null || TopRightCluster == null || TopOmniboxBorder == null)
            return;

        bool wasCentered = TopOmniboxBorder.HorizontalAlignment == HorizontalAlignment.Center;
        bool centerChanged = wasCentered != _app.Settings.CenterAddressBar;

        if (_app.Settings.CenterAddressBar)
        {
            TopOmniboxBorder.HorizontalAlignment = HorizontalAlignment.Center;
            TopOmniboxBorder.Width = double.NaN;
            TopOmniboxBorder.MinWidth = 240;
            TopOmniboxBorder.MaxWidth = 660;

            double leftW = TopLeftCluster.ActualWidth;
            double rightW = TopRightCluster.ActualWidth;
            double maxSide = Math.Max(leftW, rightW);
            double totalW = TopToolbarBorder.ActualWidth;

            if (totalW > 0 && maxSide > 0)
            {
                double minCenterW = TopOmniboxBorder.MinWidth + 20; // 260
                if (totalW >= 2 * maxSide + minCenterW)
                {
                    TopToolbarLeftCol.Width = new GridLength(maxSide);
                    TopToolbarRightCol.Width = new GridLength(maxSide);
                }
                else
                {
                    double availableForLeft = Math.Max(leftW, totalW - rightW - minCenterW);
                    TopToolbarLeftCol.Width = new GridLength(availableForLeft);
                    TopToolbarRightCol.Width = new GridLength(rightW);
                }
            }
            else
            {
                TopToolbarLeftCol.Width = GridLength.Auto;
                TopToolbarRightCol.Width = GridLength.Auto;
            }
        }
        else
        {
            if (TopOmniboxBorder.HorizontalAlignment != HorizontalAlignment.Stretch)
                TopOmniboxBorder.HorizontalAlignment = HorizontalAlignment.Stretch;
            if (!double.IsNaN(TopOmniboxBorder.Width))
                TopOmniboxBorder.Width = double.NaN;
            if (TopOmniboxBorder.MinWidth != 240)
                TopOmniboxBorder.MinWidth = 240;
            if (!double.IsPositiveInfinity(TopOmniboxBorder.MaxWidth))
                TopOmniboxBorder.MaxWidth = double.PositiveInfinity;
            if (TopToolbarLeftCol.Width != GridLength.Auto)
                TopToolbarLeftCol.Width = GridLength.Auto;
            if (TopToolbarRightCol.Width != GridLength.Auto)
                TopToolbarRightCol.Width = GridLength.Auto;
        }

        if (animate && centerChanged && MotionSettings.IsMotionEnabled())
            AnimationHelper.PopElement(TopOmniboxBorder, 1.018, 0, 220);
    }

    private BrowserTab OpenNewTab(string rawUrlOrInput = "search://newtab", bool switchToTab = true, bool inFolder = false, string? folderId = null)
    {
        if (TryRouteInternalSearchPage(rawUrlOrInput))
        {
            if (_activeTab != null) return _activeTab;
        }

        var resolved = SearchEngineService.ResolveInput(rawUrlOrInput, _app.Settings);
        var tab = new BrowserTab
        {
            SpaceId = _activeSpace.Id,
            IsPinned = inFolder,
            FolderId = folderId
        };
        tab.PropertyChanged += Tab_PropertyChanged;
        _openingTabIds.Add(tab.Id);
        _activeSpace.Tabs.Add(tab);

        if (!resolved.Equals("search://newtab", StringComparison.OrdinalIgnoreCase))
        {
            tab.Url = resolved;
            tab.DisplayHost = SearchEngineService.GetDisplayHost(resolved);
            tab.Title = tab.DisplayHost;
            tab.Monogram = SearchEngineService.GetMonogram(tab.Title, resolved);
        }

        _activeSpace.RefreshViews();
        var pane = GetOrCreatePane(_activeSpace, tab);
        if (!resolved.Equals("search://newtab", StringComparison.OrdinalIgnoreCase))
        {
            _ = pane.NavigateAsync(resolved);
        }

        if (switchToTab)
        {
            ActivateTab(tab, focusContent: true, animatePill: false);
        }

        UpdateTopTabWidth(animate: true);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            UpdateTopBarPill(animate: false);
            UpdateSidebarPill(animate: false);
        });
        SaveSessionQuietly();
        return tab;
    }

    private void NavigateTab(BrowserTab tab, string rawInput)
    {
        if (TryRouteInternalSearchPage(rawInput))
        {
            return;
        }

        var resolved = SearchEngineService.ResolveInput(rawInput, _app.Settings);
        var space = _app.Session.Spaces.FirstOrDefault(s => s.Id == tab.SpaceId) ?? _activeSpace;
        var pane = GetOrCreatePane(space, tab);
        _ = pane.NavigateAsync(resolved);
        SaveSessionQuietly();
    }

    private void CloseTab(BrowserTab tab, bool animate = true)
    {
        var space = _app.Session.Spaces.FirstOrDefault(s => s.Id == tab.SpaceId) ?? _activeSpace;
        int idx = space.Tabs.IndexOf(tab);
        if (idx < 0) return;

        if (_closingTabIds.Contains(tab.Id))
            return;

        int remainingLiveCount = space.Tabs.Count(t => !_closingTabIds.Contains(t.Id) && t.Id != tab.Id);
        if (!animate || remainingLiveCount == 0)
        {
            FinishCloseTab(tab, space, idx);
            return;
        }

        FrameworkElement? container = null;
        bool isTopBar = _app.Settings.LayoutMode == BrowserLayoutMode.TopBar;
        if (isTopBar && TopBarTabsList != null)
        {
            container = TopBarTabsList.ItemContainerGenerator.ContainerFromItem(tab) as FrameworkElement;
        }
        else if (RegularTabsList != null)
        {
            container = RegularTabsList.ItemContainerGenerator.ContainerFromItem(tab) as FrameworkElement;
        }

        if (container == null)
        {
            FinishCloseTab(tab, space, idx);
            return;
        }

        _closingTabIds.Add(tab.Id);

        if (space.ActiveTabId == tab.Id)
        {
            BrowserTab? nextTab = null;
            for (int i = idx + 1; i < space.Tabs.Count; i++)
            {
                if (!_closingTabIds.Contains(space.Tabs[i].Id))
                {
                    nextTab = space.Tabs[i];
                    break;
                }
            }
            if (nextTab == null)
            {
                for (int i = idx - 1; i >= 0; i--)
                {
                    if (!_closingTabIds.Contains(space.Tabs[i].Id))
                    {
                        nextTab = space.Tabs[i];
                        break;
                    }
                }
            }

            if (nextTab != null)
            {
                space.ActiveTabId = nextTab.Id;
                if (space.Id == _activeSpace.Id)
                {
                    ActivateTab(nextTab, focusContent: true, animatePill: false);
                }
            }
        }

        void OnClosingSizeChanged(object s, SizeChangedEventArgs e)
        {
            if (space.Id != _activeSpace.Id) return;
            if (isTopBar)
                UpdateTopBarPill(animate: false);
            else
                UpdateSidebarPill(animate: false);
        }

        container.SizeChanged += OnClosingSizeChanged;

        var fadeAnim = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(300))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

        // Spec: collapse + fade over 0.3s, remove the tab after 250ms.
        void FinishAfter250(EventHandler onCompleted)
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            t.Tick += (_, _) => { t.Stop(); onCompleted(null, EventArgs.Empty); };
            t.Start();
        }

        if (isTopBar)
        {
            double startW = container.ActualWidth > 0 ? container.ActualWidth : TopTabWidth;
            var widthAnim = new DoubleAnimation(startW, 0.0, TimeSpan.FromMilliseconds(300))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };

            int completedCount = 0;
            void OnCompleted(object? s, EventArgs e)
            {
                completedCount++;
                if (completedCount == 1)
                {
                    container.SizeChanged -= OnClosingSizeChanged;
                    container.BeginAnimation(FrameworkElement.WidthProperty, null);
                    container.BeginAnimation(UIElement.OpacityProperty, null);
                    FinishCloseTab(tab, space, idx);
                }
            }

            widthAnim.Completed += OnCompleted;
            container.BeginAnimation(FrameworkElement.WidthProperty, widthAnim);
            container.BeginAnimation(UIElement.OpacityProperty, fadeAnim);
            FinishAfter250(OnCompleted);
        }
        else
        {
            double startH = container.ActualHeight > 0 ? container.ActualHeight : 32.0;
            var heightAnim = new DoubleAnimation(startH, 0.0, TimeSpan.FromMilliseconds(300))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };

            int completedCount = 0;
            void OnCompleted(object? s, EventArgs e)
            {
                completedCount++;
                if (completedCount == 1)
                {
                    container.SizeChanged -= OnClosingSizeChanged;
                    container.BeginAnimation(FrameworkElement.HeightProperty, null);
                    container.BeginAnimation(UIElement.OpacityProperty, null);
                    FinishCloseTab(tab, space, idx);
                }
            }

            heightAnim.Completed += OnCompleted;
            container.BeginAnimation(FrameworkElement.HeightProperty, heightAnim);
            container.BeginAnimation(UIElement.OpacityProperty, fadeAnim);
            FinishAfter250(OnCompleted);
        }
    }

    private void FinishCloseTab(BrowserTab tab, Space space, int idx)
    {
        _closingTabIds.Remove(tab.Id);
        _openingTabIds.Remove(tab.Id);

        int currentIdx = space.Tabs.IndexOf(tab);
        if (currentIdx < 0)
            return;

        if (!tab.IsNewTabPage)
        {
            _closedTabStack.AddFirst(new ClosedTabRecord(space.Id, tab.Url, tab.Title, tab.IsPinned, tab.FolderId));
            while (_closedTabStack.Count > MaxClosedTabHistory)
                _closedTabStack.RemoveLast();
        }

        space.SplitTabIds.Remove(tab.Id);
        space.Tabs.RemoveAt(currentIdx);
        tab.PropertyChanged -= Tab_PropertyChanged;

        if (_panesByTabId.Remove(tab.Id, out var pane))
        {
            TabStageGrid.Children.Remove(pane);
            pane.Dispose();
        }

        bool noLiveTabs = space.Tabs.All(t => _closingTabIds.Contains(t.Id));
        if (noLiveTabs)
        {
            var replacement = new BrowserTab { SpaceId = space.Id };
            replacement.PropertyChanged += Tab_PropertyChanged;
            _openingTabIds.Add(replacement.Id);
            space.Tabs.Add(replacement);
            space.ActiveTabId = replacement.Id;
            space.RefreshViews();
            if (space.Id == _activeSpace.Id)
            {
                ActivateTab(replacement, focusContent: true, animatePill: false);
            }
        }
        else
        {
            if (space.ActiveTabId == tab.Id)
            {
                int nextIdx = Math.Clamp(currentIdx - 1, 0, space.Tabs.Count - 1);
                var next = space.Tabs.Skip(nextIdx).FirstOrDefault(t => !_closingTabIds.Contains(t.Id))
                           ?? space.Tabs.LastOrDefault(t => !_closingTabIds.Contains(t.Id))
                           ?? space.Tabs[nextIdx];
                space.ActiveTabId = next.Id;
                if (space.Id == _activeSpace.Id)
                {
                    ActivateTab(next, focusContent: true, animatePill: false);
                }
            }
            space.RefreshViews();
        }

        UpdateTopTabWidth(animate: true);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            UpdateTopBarPill(animate: false);
            UpdateSidebarPill(animate: false);
        });
        SaveSessionQuietly();
    }

    private double CalculateTargetTopTabWidth()
    {
        if (_activeSpace == null || TopBarScrollViewer == null)
            return TopTabWidth;

        int count = _activeSpace.Tabs.Count(t => !_closingTabIds.Contains(t.Id));
        if (count <= 0)
            count = _activeSpace.Tabs.Count;
        if (count <= 0)
            return 220.0;

        double avail = TopBarScrollViewer.ActualWidth - 34.0;
        if (avail <= 60)
            return TopTabWidth;

        return Math.Clamp((avail - (count * 3.0)) / count, 38.0, 220.0);
    }

    public void UpdateTopTabWidth(bool animate = false)
    {
        if (_activeSpace == null || TopBarScrollViewer == null) return;
        int count = _activeSpace.Tabs.Count;
        if (count == 0) return;

        double avail = TopBarScrollViewer.ActualWidth;
        if (avail <= 60) return;

        double targetWidth = CalculateTargetTopTabWidth();
        if (animate)
        {
            var anim = new DoubleAnimation(targetWidth, TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            anim.Completed += (_, _) =>
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => UpdateTopBarPill(animate: false));
            BeginAnimation(TopTabWidthProperty, anim);
        }
        else
        {
            BeginAnimation(TopTabWidthProperty, null);
            TopTabWidth = targetWidth;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => UpdateTopBarPill(animate: false));
    }

    public void UpdateTopBarPill(bool animate = true) => UpdateTopBarPill(animate, isRetry: false);

    private void UpdateTopBarPill(bool animate, bool isRetry)
    {
        if (_isClosing || _activeTab == null || TopBarTabsList == null || TopBarGlidingPill == null || TopBarTabsContainer == null)
            return;

        if (!isRetry)
            _topBarPillRetryCount = 0;

        bool isTopBar = _app.Settings.LayoutMode == BrowserLayoutMode.TopBar && !_isFullscreen;
        if (!isTopBar)
        {
            TopBarGlidingPill.Visibility = Visibility.Collapsed;
            return;
        }

        if (_activeSpace == null || !_activeSpace.Tabs.Contains(_activeTab))
        {
            TopBarGlidingPill.Visibility = Visibility.Collapsed;
            return;
        }

        if (!IsVisible || WindowState == WindowState.Minimized || TopBarModeStrip.Visibility != Visibility.Visible)
            return;

        var activeAtCall = _activeTab;
        var cp = TopBarTabsList.ItemContainerGenerator.ContainerFromItem(activeAtCall) as FrameworkElement;
        if (cp == null || !cp.IsLoaded || cp.ActualWidth <= 0)
        {
            if (_topBarPillRetryCount < MaxPillLayoutRetries && !_topBarPillRetryPending)
            {
                _topBarPillRetryCount++;
                _topBarPillRetryPending = true;
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
                {
                    _topBarPillRetryPending = false;
                    if (!_isClosing && _activeTab?.Id == activeAtCall.Id)
                        UpdateTopBarPill(animate: false, isRetry: true);
                });
            }
            return;
        }

        _topBarPillRetryCount = 0;

        FrameworkElement sizeElement = cp;
        Thickness childMargin = default;
        if (VisualTreeHelper.GetChildrenCount(cp) > 0 && VisualTreeHelper.GetChild(cp, 0) is FrameworkElement childRow)
        {
            sizeElement = childRow;
            childMargin = childRow.Margin;
        }

        try
        {
            // Measure ContentPresenter layout slot so FLIP TranslateTransform animations on childRow don't offset the pill.
            var transform = cp.TransformToAncestor(TopBarTabsContainer);
            var pos = transform.Transform(new Point(0, 0));
            double targetX = pos.X + childMargin.Left;
            double targetWidth = !double.IsNaN(sizeElement.Width) && sizeElement.Width > 0
                ? Math.Min(sizeElement.ActualWidth, sizeElement.Width)
                : sizeElement.ActualWidth;
            if (targetWidth <= 0) targetWidth = TopTabWidth;

            void SnapTopPill()
            {
                TopBarPillTranslate.BeginAnimation(TranslateTransform.XProperty, null);
                TopBarGlidingPill.BeginAnimation(WidthProperty, null);
                TopBarPillScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                TopBarPillTranslate.X = targetX;
                TopBarGlidingPill.Width = targetWidth;
                TopBarPillScale.ScaleX = 1.0;
            }

            if (TopBarGlidingPill.Visibility != Visibility.Visible)
            {
                _topBarPillAnimVersion++;
                SnapTopPill();
                TopBarGlidingPill.Visibility = Visibility.Visible;
                return;
            }

            animate = animate && MotionSettings.IsMotionEnabled();
            if (animate)
            {
                double currentX = TopBarPillTranslate.X;
                double currentW = TopBarGlidingPill.ActualWidth > 0 ? TopBarGlidingPill.ActualWidth : TopBarGlidingPill.Width;
                if (double.IsNaN(currentW) || currentW <= 0) currentW = targetWidth;

                if (Math.Abs(currentX - targetX) < 0.5 && Math.Abs(currentW - targetWidth) < 0.5)
                {
                    _topBarPillAnimVersion++;
                    SnapTopPill();
                    return;
                }

                int version = ++_topBarPillAnimVersion;
                TopBarPillScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                TopBarPillScale.ScaleX = 1.0;

                TopBarPillTranslate.X = targetX;
                TopBarGlidingPill.Width = targetWidth;

                var slideAnim = new DoubleAnimation(currentX, targetX, TimeSpan.FromMilliseconds(165))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                var widthAnim = new DoubleAnimation(currentW, targetWidth, TimeSpan.FromMilliseconds(165))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                slideAnim.Completed += (_, _) =>
                {
                    if (version == _topBarPillAnimVersion)
                        UpdateTopBarPill(animate: false);
                };

                TopBarPillTranslate.BeginAnimation(TranslateTransform.XProperty, slideAnim, HandoffBehavior.SnapshotAndReplace);
                TopBarGlidingPill.BeginAnimation(WidthProperty, widthAnim, HandoffBehavior.SnapshotAndReplace);

                double deltaX = Math.Abs(currentX - targetX);
                if (deltaX > 8)
                {
                    double stretch = Math.Min(1.09, 1.02 + deltaX / 1800.0);
                    var stretchAnim = new DoubleAnimationUsingKeyFrames
                    {
                        Duration = TimeSpan.FromMilliseconds(165),
                        FillBehavior = FillBehavior.Stop
                    };
                    stretchAnim.KeyFrames.Add(new DiscreteDoubleKeyFrame(1.0, KeyTime.FromPercent(0)));
                    stretchAnim.KeyFrames.Add(new SplineDoubleKeyFrame(stretch, KeyTime.FromPercent(0.42), new KeySpline(0.2, 0.9, 0.3, 1.0)));
                    stretchAnim.KeyFrames.Add(new SplineDoubleKeyFrame(1.0, KeyTime.FromPercent(1.0), new KeySpline(0.25, 0.85, 0.35, 1.0)));
                    TopBarPillScale.BeginAnimation(ScaleTransform.ScaleXProperty, stretchAnim, HandoffBehavior.SnapshotAndReplace);
                }
            }
            else
            {
                _topBarPillAnimVersion++;
                SnapTopPill();
            }
        }
        catch
        {
            // Visual tree might be in transition
        }
    }

    public void UpdateSidebarPill(bool animate = true) => UpdateSidebarPill(animate, isRetry: false);

    private void UpdateSidebarPill(bool animate, bool isRetry)
    {
        if (_isClosing || _activeTab == null || RegularTabsList == null || SidebarGlidingPill == null || SidebarTabsContainer == null)
            return;

        if (!isRetry)
            _sidebarPillRetryCount = 0;

        bool isSidebar = _app.Settings.LayoutMode == BrowserLayoutMode.Sidebar && !_isFullscreen && !_app.Settings.SidebarCollapsed;
        if (!isSidebar)
        {
            SidebarGlidingPill.Visibility = Visibility.Collapsed;
            return;
        }

        if (_activeTab.IsPinned || !string.IsNullOrEmpty(_activeTab.FolderId) || _activeSpace == null || !_activeSpace.RegularTabs.Contains(_activeTab))
        {
            SidebarGlidingPill.Visibility = Visibility.Collapsed;
            return;
        }

        if (!IsVisible || WindowState == WindowState.Minimized || SidebarPanel.Visibility != Visibility.Visible)
            return;

        var activeAtCall = _activeTab;
        var cp = RegularTabsList.ItemContainerGenerator.ContainerFromItem(activeAtCall) as FrameworkElement;
        if (cp == null || !cp.IsLoaded || cp.ActualHeight <= 0)
        {
            if (_sidebarPillRetryCount < MaxPillLayoutRetries && !_sidebarPillRetryPending)
            {
                _sidebarPillRetryCount++;
                _sidebarPillRetryPending = true;
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
                {
                    _sidebarPillRetryPending = false;
                    if (!_isClosing && _activeTab?.Id == activeAtCall.Id)
                        UpdateSidebarPill(animate: false, isRetry: true);
                });
            }
            return;
        }

        _sidebarPillRetryCount = 0;

        FrameworkElement sizeElement = cp;
        Thickness childMargin = default;
        if (VisualTreeHelper.GetChildrenCount(cp) > 0 && VisualTreeHelper.GetChild(cp, 0) is FrameworkElement childRow)
        {
            sizeElement = childRow;
            childMargin = childRow.Margin;
        }

        try
        {
            // Measure ContentPresenter layout slot so FLIP/load TranslateTransform animations on childRow don't offset the pill.
            var transform = cp.TransformToAncestor(SidebarTabsContainer);
            var pos = transform.Transform(new Point(0, 0));
            double targetX = pos.X + childMargin.Left;
            double targetY = pos.Y + childMargin.Top;
            double targetWidth = sizeElement.ActualWidth;
            double targetHeight = !double.IsNaN(sizeElement.Height) && sizeElement.Height > 0
                ? Math.Min(sizeElement.ActualHeight, sizeElement.Height)
                : sizeElement.ActualHeight;

            void SnapSidePill()
            {
                SidebarPillTranslate.BeginAnimation(TranslateTransform.YProperty, null);
                SidebarPillTranslate.BeginAnimation(TranslateTransform.XProperty, null);
                SidebarGlidingPill.BeginAnimation(HeightProperty, null);
                SidebarGlidingPill.BeginAnimation(WidthProperty, null);
                SidebarPillScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                SidebarPillTranslate.X = targetX;
                SidebarPillTranslate.Y = targetY;
                SidebarGlidingPill.Width = targetWidth;
                SidebarGlidingPill.Height = targetHeight;
                SidebarPillScale.ScaleY = 1.0;
            }

            if (SidebarGlidingPill.Visibility != Visibility.Visible)
            {
                _sidebarPillAnimVersion++;
                SnapSidePill();
                SidebarGlidingPill.Visibility = Visibility.Visible;
                return;
            }

            animate = animate && MotionSettings.IsMotionEnabled();
            if (animate)
            {
                double currentY = SidebarPillTranslate.Y;
                double currentH = SidebarGlidingPill.ActualHeight > 0 ? SidebarGlidingPill.ActualHeight : SidebarGlidingPill.Height;
                if (double.IsNaN(currentH) || currentH <= 0) currentH = targetHeight;

                if (Math.Abs(currentY - targetY) < 0.5 && Math.Abs(currentH - targetHeight) < 0.5)
                {
                    _sidebarPillAnimVersion++;
                    SnapSidePill();
                    return;
                }

                int version = ++_sidebarPillAnimVersion;
                SidebarPillScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                SidebarPillScale.ScaleY = 1.0;

                SidebarPillTranslate.X = targetX;
                SidebarPillTranslate.Y = targetY;
                SidebarGlidingPill.Width = targetWidth;
                SidebarGlidingPill.Height = targetHeight;

                var slideAnim = new DoubleAnimation(currentY, targetY, TimeSpan.FromMilliseconds(165))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                var heightAnim = new DoubleAnimation(currentH, targetHeight, TimeSpan.FromMilliseconds(165))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                slideAnim.Completed += (_, _) =>
                {
                    if (version == _sidebarPillAnimVersion)
                        UpdateSidebarPill(animate: false);
                };

                SidebarPillTranslate.BeginAnimation(TranslateTransform.YProperty, slideAnim, HandoffBehavior.SnapshotAndReplace);
                SidebarGlidingPill.BeginAnimation(HeightProperty, heightAnim, HandoffBehavior.SnapshotAndReplace);

                double deltaY = Math.Abs(currentY - targetY);
                if (deltaY > 8)
                {
                    double stretch = Math.Min(1.09, 1.02 + deltaY / 1100.0);
                    var stretchAnim = new DoubleAnimationUsingKeyFrames
                    {
                        Duration = TimeSpan.FromMilliseconds(165),
                        FillBehavior = FillBehavior.Stop
                    };
                    stretchAnim.KeyFrames.Add(new DiscreteDoubleKeyFrame(1.0, KeyTime.FromPercent(0)));
                    stretchAnim.KeyFrames.Add(new SplineDoubleKeyFrame(stretch, KeyTime.FromPercent(0.42), new KeySpline(0.2, 0.9, 0.3, 1.0)));
                    stretchAnim.KeyFrames.Add(new SplineDoubleKeyFrame(1.0, KeyTime.FromPercent(1.0), new KeySpline(0.25, 0.85, 0.35, 1.0)));
                    SidebarPillScale.BeginAnimation(ScaleTransform.ScaleYProperty, stretchAnim, HandoffBehavior.SnapshotAndReplace);
                }
            }
            else
            {
                _sidebarPillAnimVersion++;
                SnapSidePill();
            }
        }
        catch
        {
            // Visual tree might be in transition
        }
    }

    private void UpdateStageLoadingAnimation(bool isLoading)
    {
        if (!MotionSettings.IsMotionEnabled())
        {
            _isLoadingAnimating = false;
            StageLoadingThumb.BeginAnimation(WidthProperty, null);
            StageLoadingThumb.Width = 0;
            StageLoadingBar.BeginAnimation(OpacityProperty, null);
            LoadingDot.BeginAnimation(OpacityProperty, null);
            LoadingDot.Opacity = 1.0;
            StageLoadingBar.Visibility = Visibility.Collapsed;
            return;
        }

        double trackW = StageFrameBorder.ActualWidth > 40 ? StageFrameBorder.ActualWidth : 900;

        if (isLoading)
        {
            if (_isLoadingAnimating)
                return;
            _isLoadingAnimating = true;

            StageLoadingTranslate.BeginAnimation(TranslateTransform.XProperty, null);
            StageLoadingTranslate.X = 0;
            StageLoadingBar.BeginAnimation(OpacityProperty, null);
            StageLoadingBar.Opacity = 1.0;
            StageLoadingBar.Visibility = Visibility.Visible;

            // Spec: grow 0 -> 70% over 0.4s ease-out
            StageLoadingThumb.BeginAnimation(WidthProperty, new DoubleAnimation(0, trackW * 0.7, TimeSpan.FromMilliseconds(400))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });

            LoadingDot.BeginAnimation(OpacityProperty, new DoubleAnimation(0.35, 1.0, TimeSpan.FromMilliseconds(550))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever
            });
            return;
        }

        if (!_isLoadingAnimating)
            return;
        _isLoadingAnimating = false;
        LoadingDot.BeginAnimation(OpacityProperty, null);
        LoadingDot.Opacity = 1.0;

        // Spec: jump to 100% on load, then fade over 0.3s after a 300ms delay
        StageLoadingThumb.BeginAnimation(WidthProperty, new DoubleAnimation(trackW, TimeSpan.FromMilliseconds(100)));
        var fade = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(300))
        {
            BeginTime = TimeSpan.FromMilliseconds(300)
        };
        fade.Completed += (_, _) =>
        {
            if (_isLoadingAnimating) return;
            StageLoadingBar.Visibility = Visibility.Collapsed;
            StageLoadingBar.BeginAnimation(OpacityProperty, null);
            StageLoadingBar.Opacity = 1.0;
            StageLoadingThumb.BeginAnimation(WidthProperty, null);
            StageLoadingThumb.Width = 0;
        };
        StageLoadingBar.BeginAnimation(OpacityProperty, fade);
    }

    private void MoveTabWithFlip(BrowserTab source, BrowserTab target)
    {
        if (_activeSpace == null || source.Id == target.Id)
            return;

        int oldIdx = _activeSpace.Tabs.IndexOf(source);
        int newIdx = _activeSpace.Tabs.IndexOf(target);
        if (oldIdx < 0 || newIdx < 0 || oldIdx == newIdx)
            return;

        bool isTopBar = _app.Settings.LayoutMode == BrowserLayoutMode.TopBar;
        ItemsControl? activeList = isTopBar
            ? TopBarTabsList
            : (source.IsPinned && string.IsNullOrEmpty(source.FolderId) ? PinnedTabsList : RegularTabsList);

        var beforePositions = new Dictionary<string, Point>(StringComparer.Ordinal);
        if (MotionSettings.IsMotionEnabled() && activeList != null)
        {
            foreach (var item in _activeSpace.Tabs)
            {
                if (activeList.ItemContainerGenerator.ContainerFromItem(item) is FrameworkElement container &&
                    VisualTreeHelper.GetChildrenCount(container) > 0 &&
                    VisualTreeHelper.GetChild(container, 0) is FrameworkElement row &&
                    row.IsLoaded)
                {
                    try
                    {
                        beforePositions[item.Id] = row.TransformToAncestor(activeList).Transform(new Point(0, 0));
                    }
                    catch { }
                }
            }
        }

        _activeSpace.Tabs.Move(oldIdx, newIdx);
        _activeSpace.RefreshViews();

        if (MotionSettings.IsMotionEnabled() && activeList != null && beforePositions.Count > 0)
        {
            activeList.UpdateLayout();
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(175);

            foreach (var item in _activeSpace.Tabs)
            {
                if (!beforePositions.TryGetValue(item.Id, out var prevPos))
                    continue;

                if (activeList.ItemContainerGenerator.ContainerFromItem(item) is FrameworkElement container &&
                    VisualTreeHelper.GetChildrenCount(container) > 0 &&
                    VisualTreeHelper.GetChild(container, 0) is FrameworkElement row)
                {
                    try
                    {
                        var nextPos = row.TransformToAncestor(activeList).Transform(new Point(0, 0));
                        double dx = prevPos.X - nextPos.X;
                        double dy = prevPos.Y - nextPos.Y;
                        if (Math.Abs(dx) > 0.5 || Math.Abs(dy) > 0.5)
                        {
                            var tt = AnimationHelper.EnsureMutableTranslateTransform(row);
                            tt.X = 0;
                            tt.Y = 0;
                            if (Math.Abs(dx) > 0.5)
                                tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(dx, 0, dur) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
                            if (Math.Abs(dy) > 0.5)
                                tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(dy, 0, dur) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
                        }
                    }
                    catch { }
                }
            }
        }

        UpdateTopBarPill(animate: true);
        UpdateSidebarPill(animate: true);
    }

    private void TopBarScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateTopTabWidth(animate: false);
        UpdateTopBarPill(animate: false);
    }

    private void TopTabRow_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement el)
            return;

        if (el.Tag is BrowserTab tab && _openingTabIds.Remove(tab.Id))
        {
            if (!MotionSettings.IsMotionEnabled())
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => UpdateTopBarPill(animate: false));
                return;
            }

            double targetW = CalculateTargetTopTabWidth();
            if (targetW <= 0)
                targetW = el.ActualWidth > 0 ? el.ActualWidth : TopTabWidth;

            double origMinWidth = el.MinWidth;
            el.MinWidth = 0;

            void OnOpeningSizeChanged(object s, SizeChangedEventArgs _) => UpdateTopBarPill(animate: false);
            el.SizeChanged += OnOpeningSizeChanged;

            var fadeAnim = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(350))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            var widthAnim = new DoubleAnimation(1.0, targetW, TimeSpan.FromMilliseconds(350))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            widthAnim.Completed += (_, _) =>
            {
                el.SizeChanged -= OnOpeningSizeChanged;
                el.MinWidth = origMinWidth;
                if (!_closingTabIds.Contains(tab.Id))
                    el.BeginAnimation(WidthProperty, null);
                UpdateTopBarPill(animate: false);
            };

            el.BeginAnimation(WidthProperty, widthAnim);
            el.BeginAnimation(OpacityProperty, fadeAnim);
            var tt = AnimationHelper.EnsureMutableTranslateTransform(el);
            tt.Y = 0;
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6, 0, TimeSpan.FromMilliseconds(350))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            });
        }
        else
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => UpdateTopBarPill(animate: false));
        }
    }

    private void TabRow_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement el)
            return;

        if (el.Tag is BrowserTab tab && _openingTabIds.Remove(tab.Id))
        {
            if (!MotionSettings.IsMotionEnabled())
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => UpdateSidebarPill(animate: false));
                return;
            }

            double targetH = el.ActualHeight > 0 ? el.ActualHeight : 32.0;
            bool origClip = el.ClipToBounds;
            el.ClipToBounds = true;

            void OnOpeningSizeChanged(object s, SizeChangedEventArgs _) => UpdateSidebarPill(animate: false);
            el.SizeChanged += OnOpeningSizeChanged;

            var fadeAnim = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(350))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            var heightAnim = new DoubleAnimation(1.0, targetH, TimeSpan.FromMilliseconds(350))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            heightAnim.Completed += (_, _) =>
            {
                el.SizeChanged -= OnOpeningSizeChanged;
                el.ClipToBounds = origClip;
                if (!_closingTabIds.Contains(tab.Id))
                    el.BeginAnimation(HeightProperty, null);
                UpdateSidebarPill(animate: false);
            };

            el.BeginAnimation(HeightProperty, heightAnim);
            el.BeginAnimation(OpacityProperty, fadeAnim);
            var tt = AnimationHelper.EnsureMutableTranslateTransform(el);
            tt.Y = 0;
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6, 0, TimeSpan.FromMilliseconds(350))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            });
        }
        else
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => UpdateSidebarPill(animate: false));
        }
    }

    private void TabRow_MouseEnter(object sender, MouseEventArgs e) => AnimateTabFavicon(sender as FrameworkElement, hovered: true);
    private void TabRow_MouseLeave(object sender, MouseEventArgs e) => AnimateTabFavicon(sender as FrameworkElement, hovered: false);

    private static void AnimateTabFavicon(FrameworkElement? tabRow, bool hovered)
    {
        if (tabRow == null)
            return;

        UIElement? host = tabRow.FindName("TopFaviconHost") as UIElement
                          ?? tabRow.FindName("SideFaviconHost") as UIElement
                          ?? tabRow.FindName("FolderFaviconHost") as UIElement;
        if (host == null)
            return;

        AnimationHelper.EnsureTransformGroup(host, out var scale, out _, out var rotate);
        double targetScale = hovered ? 1.1 : 1.0;
        double targetAngle = hovered ? -12.0 : 0.0;

        if (!MotionSettings.IsMotionEnabled())
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            rotate.BeginAnimation(RotateTransform.AngleProperty, null);
            scale.ScaleX = targetScale;
            scale.ScaleY = targetScale;
            rotate.Angle = targetAngle;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(400);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(targetScale, dur) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(targetScale, dur) { EasingFunction = ease });
        rotate.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(targetAngle, dur) { EasingFunction = ease });
    }

    private void ReopenLastClosedTab()
    {
        if (_closedTabStack.Count == 0 || _closedTabStack.First is not { Value: var rec })
            return;

        _closedTabStack.RemoveFirst();
        var space = _app.Session.Spaces.FirstOrDefault(s => s.Id == rec.SpaceId) ?? _activeSpace;
        if (space.Id != _activeSpace.Id)
            SwitchToSpace(space, focusContent: false);

        OpenNewTab(rec.Url, switchToTab: true, inFolder: rec.IsPinned, folderId: rec.FolderId);
    }

    // --- Split View ---
    private void AddOrSplitPane()
    {
        if (_activeTab == null) return;

        if (_activeSpace.SplitTabIds.Count == 0)
        {
            _activeSpace.SplitTabIds.Add(_activeTab.Id);
        }

        if (_activeSpace.SplitTabIds.Count >= 4)
        {
            SearchDialogWindow.ShowNotice(this, "Split View limit", "Split View supports up to 4 panes.", eyebrow: "SPLIT VIEW");
            return;
        }

        var candidate = _activeSpace.Tabs.FirstOrDefault(t => !_activeSpace.SplitTabIds.Contains(t.Id));
        if (candidate == null)
        {
            candidate = OpenNewTab("search://newtab", switchToTab: false);
        }

        _activeSpace.SplitTabIds.Add(candidate.Id);
        _activeTab = candidate;
        _activeSpace.ActiveTabId = candidate.Id;
        _activeSpace.RefreshViews();
        UpdateStageLayout();
        UpdateActiveTabChrome();
        GetOrCreatePane(_activeSpace, candidate).FocusContent();
        SaveSessionQuietly();
    }

    private void OpenTabInSplitView(BrowserTab tab)
    {
        if (_activeTab != null && _activeSpace.SplitTabIds.Count == 0)
            _activeSpace.SplitTabIds.Add(_activeTab.Id);

        if (!_activeSpace.SplitTabIds.Contains(tab.Id))
        {
            if (_activeSpace.SplitTabIds.Count >= 4)
                _activeSpace.SplitTabIds.RemoveAt(_activeSpace.SplitTabIds.Count - 1);
            _activeSpace.SplitTabIds.Add(tab.Id);
        }

        _activeTab = tab;
        _activeSpace.ActiveTabId = tab.Id;
        _activeSpace.RefreshViews();
        UpdateStageLayout();
        UpdateActiveTabChrome();
        SaveSessionQuietly();
    }

    private void RemoveFromSplitView(string tabId)
    {
        _activeSpace.SplitTabIds.Remove(tabId);
        if (_activeSpace.SplitTabIds.Count <= 1)
        {
            var remainingId = _activeSpace.SplitTabIds.FirstOrDefault() ?? _activeTab?.Id;
            _activeSpace.SplitTabIds.Clear();
            var next = _activeSpace.Tabs.FirstOrDefault(t => t.Id == remainingId) ?? _activeSpace.Tabs.FirstOrDefault();
            if (next != null)
                ActivateTab(next, focusContent: true);
        }
        else
        {
            if (_activeTab?.Id == tabId)
            {
                var next = _activeSpace.Tabs.FirstOrDefault(t => t.Id == _activeSpace.SplitTabIds[0]);
                if (next != null)
                {
                    _activeTab = next;
                    _activeSpace.ActiveTabId = next.Id;
                }
            }
            _activeSpace.RefreshViews();
            UpdateStageLayout();
            UpdateActiveTabChrome();
        }
        SaveSessionQuietly();
    }

    private void SetSplitPaneCount(int targetCount)
    {
        if (targetCount <= 1)
        {
            _activeSpace.SplitTabIds.Clear();
            _activeSpace.RefreshViews();
            UpdateStageLayout();
            SaveSessionQuietly();
            return;
        }

        if (_activeTab != null && !_activeSpace.SplitTabIds.Contains(_activeTab.Id))
            _activeSpace.SplitTabIds.Insert(0, _activeTab.Id);

        while (_activeSpace.SplitTabIds.Count < targetCount && _activeSpace.SplitTabIds.Count < 4)
        {
            var next = _activeSpace.Tabs.FirstOrDefault(t => !_activeSpace.SplitTabIds.Contains(t.Id))
                       ?? OpenNewTab("search://newtab", switchToTab: false);
            _activeSpace.SplitTabIds.Add(next.Id);
        }

        if (_activeSpace.SplitTabIds.Count > targetCount)
            _activeSpace.SplitTabIds = _activeSpace.SplitTabIds.Take(targetCount).ToList();

        _activeSpace.RefreshViews();
        UpdateStageLayout();
        SaveSessionQuietly();
    }

    // --- Command Palette & Auxiliary Windows ---
    private void OpenCommandPalette(string? initialText)
    {
        var existing = OwnedWindows.OfType<CommandPaletteWindow>().FirstOrDefault();
        if (existing != null)
        {
            existing.Activate();
            return;
        }

        var palette = new CommandPaletteWindow(_app, this, initialText, _isPrivate ? _activeSpace : null);
        palette.ItemSelected += (_, item) =>
        {
            switch (item.Kind)
            {
                case PaletteItemKind.Navigate:
                case PaletteItemKind.History:
                case PaletteItemKind.Suggestion:
                    if (!string.IsNullOrWhiteSpace(item.Url))
                    {
                        if (_activeTab != null)
                            NavigateTab(_activeTab, item.Url);
                        else
                            OpenNewTab(item.Url);
                    }
                    break;
                case PaletteItemKind.Tab:
                    var targetSpace = _isPrivate
                        ? _activeSpace
                        : _app.Session.Spaces.FirstOrDefault(s => s.Id == item.SpaceId);
                    if (targetSpace != null)
                    {
                        if (!_isPrivate && targetSpace.Id != _activeSpace.Id)
                            SwitchToSpace(targetSpace, focusContent: false);
                        var targetTab = targetSpace.Tabs.FirstOrDefault(t => t.Id == item.TabId);
                        if (targetTab != null)
                            ActivateTab(targetTab);
                    }
                    break;
                case PaletteItemKind.Command:
                    ExecutePaletteCommand(item.CommandId);
                    break;
            }
        };
        palette.Show();
    }

    private void ExecutePaletteCommand(string? commandId)
    {
        switch (commandId)
        {
            case "reader": _ = ToggleReadingModeAsync(); break;
            case "pip": _ = TriggerPiPAsync(); break;
            case "zapper": _ = ToggleZapperAsync(); break;
            case "split": AddOrSplitPane(); break;
            case "print": ActivePane()?.PrintPage(); break;
            case "save-as": _ = ActivePane()?.SavePageAsAsync(); break;
            case "view-source": ViewActivePageSource(); break;
            case "task-manager": OpenTaskManager(); break;
            case "sleep-tabs": _ = SleepAllBackgroundTabsAsync(); break;
            case "sidebar": ToggleSidebar(); break;
            case "layout": ToggleLayoutMode(); break;
            case "new-window": _app.OpenNewWindow(isPrivate: false); break;
            case "new-private": _app.OpenNewWindow(isPrivate: true, initialSpace: _activeSpace); break;
            case "autofill": TriggerVaultAutofill(); break;
            case "theme": _app.ApplyTheme(_app.IsDarkTheme ? "Light" : "Dark"); break;
            case "new-space": if (!_isPrivate) CreateNewSpace(); break;
            case "new-folder": CreateNewFolder(); break;
            case "extensions": OpenSettings("Extensions"); break;
            case "passwords": OpenSettings("Passwords"); break;
            case "import": OpenSettings("Import"); break;
            case "history": OpenSettings("History"); break;
            case "downloads": OpenSettings("Downloads"); break;
            case "settings": OpenSettings("General"); break;
            case "devtools": ActivePane()?.OpenDevTools(); break;
        }
    }

    private void OpenSettings(string section)
    {
        if (section is "History" or "Downloads") { OpenManagementView(section); return; }
        var win = new SettingsHistoryWindow(
            _app,
            this,
            _activeSpace,
            section,
            ClearActiveSpaceBrowsingDataAsync,
            _isPrivate ? null : EnsureActiveSpaceProfileAsync,
            _isPrivate);

        win.OpenUrlRequested += (_, url) => OpenNewTab(url, switchToTab: true);
        win.ManagementViewRequested += (_, requested) =>
        {
            win.Close();
            Dispatcher.BeginInvoke(() => OpenSettings(requested));
        };
        win.CustomizeToolbarRequested += (_, _) =>
        {
            win.Close();
            Dispatcher.BeginInvoke(OpenToolbarCustomization);
        };
        win.OpenTaskManagerRequested += (_, _) => OpenTaskManager();
        win.AutofillCredentialRequested += (_, cred) =>
        {
            _ = ActivePane()?.AutofillCredentialsAsync(cred.SiteHost, cred.Username, cred.Password);
        };
        win.ImportBookmarksRequested += (_, data) =>
        {
            if (_isPrivate) return;
            var targetSpace = _activeSpace;
            if (data.CreateNewSpace)
            {
                targetSpace = new Space
                {
                    Name = data.Title,
                    Icon = "★",
                    AccentHex = "#60A5FA"
                };
                targetSpace.ProfileFolderName = Space.SanitizeProfileFolder(targetSpace.Name, targetSpace.Id);
                _app.Session.Spaces.Add(targetSpace);
            }

            BrowserImportService.ApplyImportedBookmarksToSpace(data.Data, targetSpace);
            foreach (var t in targetSpace.Tabs)
            {
                t.PropertyChanged -= Tab_PropertyChanged;
                t.PropertyChanged += Tab_PropertyChanged;
            }
            if (targetSpace.Id == _activeSpace.Id)
                SwitchToSpace(targetSpace, focusContent: false);
            SaveSessionQuietly();
        };
        win.RestoreBackupRequested += (bundle, recoveryPoints) =>
        {
            if (_isPrivate) return false;
            try
            {
                var settingsSaved = _app.ReplaceSettings(bundle.Settings);
                _app.ApplyTheme(_app.Settings.Theme, persist: false);

                DisposeWorkspacePanes();
                _app.Session.Spaces.Clear();
                IEnumerable<Space> restoredSpaces = bundle.Spaces.Count > 0
                    ? bundle.Spaces
                    : StorageService.CreateDefaultSession().Spaces;
                foreach (var space in restoredSpaces)
                    _app.Session.Spaces.Add(space);
                _app.Session.ActiveSpaceId = bundle.ActiveSpaceId != null &&
                                             _app.Session.Spaces.Any(space => space.Id == bundle.ActiveSpaceId)
                    ? bundle.ActiveSpaceId
                    : _app.Session.Spaces[0].Id;
                InitializeWorkspace();

                var bookmarksSaved = true;
                if (bundle.Bookmarks != null)
                {
                    _app.Bookmarks.Clear();
                    foreach (var bookmark in bundle.Bookmarks)
                    {
                        var cached = _app.Favicons.TryGetCached(bookmark.DisplayHost);
                        if (cached != null)
                            bookmark.FaviconImage = cached;
                        _app.Bookmarks.Add(bookmark);
                    }
                    bookmarksSaved = _app.SaveBookmarks();
                }

                ApplyLayoutChrome();
                var sessionSaved = _app.Storage.SaveSession(_app.Session);
                if (settingsSaved && bookmarksSaved && sessionSaved)
                    return true;

                RollBackFailedBackupApply(recoveryPoints);
                return false;
            }
            catch (Exception ex)
            {
                _app.Storage.LogError("RestoreBackupRequested", ex);
                RollBackFailedBackupApply(recoveryPoints);
                return false;
            }
        };
        win.RecoverySnapshotRestoredRequested += (_, kind) =>
        {
            if (_isPrivate) return;
            _app.ReloadRecoveryData(kind);
            switch (kind)
            {
                case RecoveryDataKind.Settings:
                    _app.ApplyTheme(_app.Settings.Theme, persist: false);
                    ApplyLayoutChrome(animate: true);
                    foreach (var pane in _panesByTabId.Values)
                    {
                        pane.ApplyTheme(_app.IsDarkTheme);
                        pane.RefreshCosmeticAdBlock();
                        pane.ApplySettingsUpdate();
                        _ = pane.RefreshZappedStylesAsync();
                    }
                    UpdateActiveTabChrome();
                    break;
                case RecoveryDataKind.Session:
                    DisposeWorkspacePanes();
                    InitializeWorkspace();
                    break;
            }
        };
        win.SettingsUpdated += (_, _) =>
        {
            ApplyLayoutChrome(animate: true);
            foreach (var pane in _panesByTabId.Values)
            {
                pane.ApplyTheme(_app.IsDarkTheme);
                pane.RefreshCosmeticAdBlock();
                pane.ApplySettingsUpdate();
                _ = pane.RefreshZappedStylesAsync();
            }
            UpdateActiveTabChrome();
        };
        win.ShowDialog();
    }

    private void RollBackFailedBackupApply(IReadOnlyList<RecoverySnapshot> recoveryPoints)
    {
        try
        {
            if (!_app.Storage.Recovery.TryRestoreAll(recoveryPoints))
            {
                _app.Storage.LogError("RestoreBackupRollback", new IOException("Could not restore every pre-apply recovery point."));
                return;
            }

            foreach (var kind in new[] { RecoveryDataKind.Settings, RecoveryDataKind.Session, RecoveryDataKind.Bookmarks })
                _app.ReloadRecoveryData(kind);
            _app.ApplyTheme(_app.Settings.Theme, persist: false);
            DisposeWorkspacePanes();
            InitializeWorkspace();
            ApplyLayoutChrome();
        }
        catch (Exception ex)
        {
            _app.Storage.LogError("RestoreBackupRollback", ex);
        }
    }

    private void DisposeWorkspacePanes()
    {
        foreach (var pane in _panesByTabId.Values)
        {
            TabStageGrid.Children.Remove(pane);
            pane.Dispose();
        }
        _panesByTabId.Clear();
    }

    private async Task<CoreWebView2Profile?> EnsureActiveSpaceProfileAsync()
    {
        var pane = ActivePane();
        if (pane == null && _activeTab != null)
            pane = GetOrCreatePane(_activeSpace, _activeTab);
        if (pane == null)
            return null;
        return await pane.EnsureProfileReadyAsync();
    }

    private void OpenLinkPeek(string url, string title)
    {
        var peek = new LinkPeekWindow(_app, this, _activeSpace, url, title, _isPrivate);
        peek.PromoteToTabRequested += (_, targetUrl) => Dispatcher.BeginInvoke(() => OpenNewTab(targetUrl, switchToTab: true));
        peek.PromoteToSplitRequested += (_, targetUrl) => Dispatcher.BeginInvoke(() =>
        {
            var t = OpenNewTab(targetUrl, switchToTab: false);
            OpenTabInSplitView(t);
        });
        peek.Show();
    }

    private void SaveZappedElement(string host, string selector)
    {
        if (_isPrivate || string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(selector))
            return;

        if (!_app.Settings.HiddenSelectorsByHost.TryGetValue(host, out var list))
        {
            list = [];
            _app.Settings.HiddenSelectorsByHost[host] = list;
        }
        if (!list.Contains(selector, StringComparer.Ordinal))
        {
            list.Add(selector);
            _app.Storage.SaveSettings(_app.Settings);
        }
    }

    private async Task ToggleZapperAsync()
    {
        var pane = ActivePane();
        if (pane == null) return;
        await pane.ToggleElementZapperAsync();
        UpdateActiveTabChrome();
    }

    private void TriggerVaultAutofill()
    {
        var pane = ActivePane();
        if (pane == null || _activeTab == null || _activeTab.IsNewTabPage)
        {
            OpenSettings("Passwords");
            return;
        }

        // Prevent autofill over insecure plain HTTP to protect against cleartext credential exposure
        if (!Uri.TryCreate(_activeTab.Url, UriKind.Absolute, out var activeUri) ||
            !string.Equals(activeUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var matches = _app.Vault.FindMatchingForOrigin(activeUri.AbsoluteUri);
        if (matches.Count == 0)
        {
            OpenSettings("Passwords");
            return;
        }

        if (matches.Count == 1)
        {
            _ = pane.AutofillCredentialsAsync(matches[0].SiteHost, matches[0].Username, matches[0].Password);
            return;
        }

        var menu = new ContextMenu();
        foreach (var cred in matches)
        {
            var label = string.IsNullOrWhiteSpace(cred.Username) ? cred.SiteHost : $"{cred.Username} ({cred.SiteHost})";
            var item = new MenuItem { Header = $"Fill {label}" };
            item.Click += (_, _) => _ = pane.AutofillCredentialsAsync(cred.SiteHost, cred.Username, cred.Password);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var manage = new MenuItem { Header = "Manage Passwords..." };
        manage.Click += (_, _) => OpenSettings("Passwords");
        menu.Items.Add(manage);
        menu.PlacementTarget = MoreMenuBtn;
        menu.IsOpen = true;
    }

    private void CycleSpace(bool forward)
    {
        if (_isPrivate || _app.Session.Spaces.Count <= 1)
            return;

        int cur = _app.Session.Spaces.IndexOf(_activeSpace);
        if (cur < 0) return;

        int next = forward
            ? (cur + 1) % _app.Session.Spaces.Count
            : (cur - 1 + _app.Session.Spaces.Count) % _app.Session.Spaces.Count;
        SwitchToSpace(_app.Session.Spaces[next]);
    }

    private void ViewActivePageSource()
    {
        if (_activeTab == null || _activeTab.IsNewTabPage) return;
        if (_activeTab.Url.StartsWith("view-source:", StringComparison.OrdinalIgnoreCase)) return;
        OpenNewTab("view-source:" + _activeTab.Url, switchToTab: true);
    }

    private void OpenTaskManager()
    {
        var win = new TaskManagerWindow(
            _app,
            this,
            _activeSpace,
            () => _panesByTabId,
            SleepAllBackgroundTabsAsync,
            tabId =>
            {
                var tab = _activeSpace.Tabs.FirstOrDefault(t => t.Id == tabId);
                if (tab != null) CloseTab(tab);
            },
            tabId =>
            {
                var tab = _activeSpace.Tabs.FirstOrDefault(t => t.Id == tabId);
                if (tab != null) ActivateTab(tab, focusContent: true);
            });
        win.Show();
    }

    private async Task SleepInactiveTabsIfDueAsync()
    {
        if (_isClosing || !_app.Settings.MemorySaverEnabled)
            return;

        int sleepMinutes = Math.Max(1, _app.Settings.TabSleepMinutes);
        var suspendCutoff = DateTime.UtcNow.AddMinutes(-sleepMinutes);
        var discardCutoff = DateTime.UtcNow.AddMinutes(-(sleepMinutes * 2));
        foreach (var pane in _panesByTabId.Values.ToList())
        {
            if (pane.Visibility == Visibility.Visible ||
                pane.Tab.IsNewTabPage ||
                pane.Tab.IsPlayingAudio)
            {
                continue;
            }

            if (pane.IsSuspended && pane.Tab.LastActiveUtc <= discardCutoff)
            {
                await pane.TryDiscardAsync();
            }
            else if (!pane.IsSuspended && !pane.Tab.IsSleeping && pane.Tab.LastActiveUtc <= suspendCutoff)
            {
                await pane.TrySleepAsync();
            }
        }
    }

    public async Task<int> SleepAllBackgroundTabsAsync()
    {
        int slept = 0;
        foreach (var pane in _panesByTabId.Values.ToList())
        {
            if (await pane.TrySleepAsync())
                slept++;
        }
        return slept;
    }

}
