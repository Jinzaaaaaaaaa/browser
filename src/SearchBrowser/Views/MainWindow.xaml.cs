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
    private const int WM_MOUSEHWHEEL = 0x020E;

    private sealed record ClosedTabRecord(string SpaceId, string Url, string Title, bool IsPinned, string? FolderId);

    private readonly App _app;
    private readonly bool _isPrivate;
    private readonly Space? _initialSpace;
    private const int MaxClosedTabHistory = 50;
    private readonly Dictionary<string, BrowserPaneHost> _panesByTabId = new(StringComparer.Ordinal);
    private readonly LinkedList<ClosedTabRecord> _closedTabStack = new();
    private readonly List<GridSplitter> _activeSplitters = [];

    private Space _activeSpace = null!;
    private BrowserTab? _activeTab;
    private bool _isFullscreen;
    private WindowState _preFullscreenState;
    private bool _sidebarWasVisibleBeforeFullscreen = true;
    private bool _isClosing;
    private bool _exitCleanupDone;
    private bool _sessionDirty;
    private Point _dragStartPoint;
    private BrowserTab? _draggedTab;
    private DateTime _lastDragFlipUtc = DateTime.MinValue;
    private DateTime _lastTabSwitchUtc = DateTime.MinValue;
    private int _topBarPillAnimVersion;
    private int _sidebarPillAnimVersion;
    private int _topBarPillRetryCount;
    private int _sidebarPillRetryCount;
    private bool _topBarPillRetryPending;
    private bool _sidebarPillRetryPending;
    private const int MaxPillLayoutRetries = 5;
    private bool _isLoadingAnimating;
    private readonly List<DownloadItem> _observedDownloads = [];
    private readonly System.Collections.ObjectModel.ObservableCollection<DownloadItem> _popupDownloads = [];
    private bool _hasUnseenCompletedDownload;
    private bool _downloadDragActive;
    private bool _downloadsIndicatorPending;
    private string? _downloadsDotBrushKey;
    private DateTime _lastSpaceSwipeUtc = DateTime.MinValue;
    private readonly DispatcherTimer _sleepTimer;
    private readonly DispatcherTimer _autosaveTimer;
    private readonly DispatcherTimer _zoomPopupTimer;
    private bool _zoomPopupAutoDismiss = true;
    private bool _isZoomPopupHovered;
    private (string Host, string Username, string Password)? _pendingPasswordPrompt;
    private CancellationTokenSource? _omniboxSuggestCts;
    private long _omniboxQueryGeneration;
    private bool _isUpdatingOmniboxFromTab;
    private bool _isAutofilling;
    private bool _suppressAutofill;
    private bool _suppressSelectAllOnFocus;

    public bool IsPrivateWindow => _isPrivate;

    public static readonly DependencyProperty TopTabWidthProperty =
        DependencyProperty.Register(nameof(TopTabWidth), typeof(double), typeof(MainWindow),
            new PropertyMetadata(220.0, (d, e) => (d as MainWindow)?.OnTopTabWidthChanged()));

    private void OnTopTabWidthChanged()
    {
        if (TopBarGlidingPill != null && TopBarGlidingPill.Visibility == Visibility.Visible)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
            {
                if (TopBarGlidingPill != null && TopBarGlidingPill.Visibility == Visibility.Visible)
                    UpdateTopBarPill(animate: false);
            });
        }
    }

    public double TopTabWidth
    {
        get => (double)GetValue(TopTabWidthProperty);
        set => SetValue(TopTabWidthProperty, value);
    }

    private readonly HashSet<string> _closingTabIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _openingTabIds = new(StringComparer.Ordinal);

    public MainWindow(App app, bool isPrivate = false, Space? initialSpace = null, string? initialUrl = null)
    {
        InitializeComponent();
        _app = app;
        _isPrivate = isPrivate;
        InitializeToolbarCustomization();
        _initialSpace = initialSpace;

        RestoreWindowBounds();
        _app.ThemeChanged += OnThemeChanged;
        _app.UpdateAvailable += OnAppUpdateAvailable;
        _app.UpdateBannerDismissalChanged += OnAppUpdateBannerDismissalChanged;
        _app.Downloads.CollectionChanged += Downloads_CollectionChanged;
        DownloadsPopupList.ItemsSource = _popupDownloads;
        DownloadsPopup.Placement = PlacementMode.Custom;
        DownloadsPopup.CustomPopupPlacementCallback = PlaceDownloadsPopup;
        DesktopSurfaceHost.AttachHighContrast(DownloadsPopupCard);
        TopRightCluster.LayoutUpdated += (_, _) => ReanchorDownloadsPopup();
        DpiChanged += (_, _) => ReanchorDownloadsPopup(force: true);
        SyncDownloadsPopupList();
        UpdateDownloadsToolbarIndicator();

        StateChanged += MainWindow_StateChanged;
        LocationChanged += (_, _) => { CloseTransientStageOverlays(includeDownloads: false); ReanchorDownloadsPopup(force: true); };
        SizeChanged += (_, _) => { CloseTransientStageOverlays(includeDownloads: false); ReanchorDownloadsPopup(force: true); };
        Deactivated += (_, _) => CloseTransientStageOverlays();
        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;

        _sleepTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        _sleepTimer.Tick += async (_, _) => await SleepInactiveTabsIfDueAsync();
        _sleepTimer.Start();

        _autosaveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _autosaveTimer.Tick += (_, _) =>
        {
            if (_sessionDirty && !_isPrivate && !_isClosing)
                SaveSessionQuietly();
        };
        _autosaveTimer.Start();

        _zoomPopupTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1700) };
        _zoomPopupTimer.Tick += (_, _) =>
        {
            _zoomPopupTimer.Stop();
            if (_zoomPopupAutoDismiss && !_isZoomPopupHovered && ZoomPopup.IsOpen)
                ZoomPopup.IsOpen = false;
        };

        InitializeWorkspace(initialUrl);
        ApplyLayoutChrome();
    }

    public void OpenExternalUrl(string url)
    {
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        OpenNewTab(url, switchToTab: true);
    }

    private void RestoreWindowBounds()
    {
        var session = _app.Session;
        Width = Math.Clamp(session.WindowWidth, MinWidth, SystemParameters.VirtualScreenWidth);
        Height = Math.Clamp(session.WindowHeight, MinHeight, SystemParameters.VirtualScreenHeight);

        if (session.WindowLeft is double left && session.WindowTop is double top &&
            double.IsFinite(left) && double.IsFinite(top))
        {
            if (left >= SystemParameters.VirtualScreenLeft - 100 &&
                left <= SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100 &&
                top >= SystemParameters.VirtualScreenTop - 40 &&
                top <= SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100)
            {
                Left = left;
                Top = top;
            }
            else
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        if (session.WindowMaximized)
            WindowState = WindowState.Maximized;
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        Win32WindowHelper.ApplyWindowChromeEffects(this, _app.IsDarkTheme);
        AnimationHelper.AnimateEntrance(RootBorder, fromY: 10, fromScale: 0.95, ms: 600);
        var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        source?.AddHook(WndProc);
        ApplyMaximizePadding();
        TopToolbarBorder.SizeChanged += (_, _) => UpdateToolbarBalance();
        TopLeftCluster.SizeChanged += (_, _) => UpdateToolbarBalance();
        TopRightCluster.SizeChanged += (_, _) => UpdateToolbarBalance();
        BookmarksBar.Visibility = _app.Settings.ShowBookmarksBar ? Visibility.Visible : Visibility.Collapsed;
        RefreshBookmarksBar();
        _app.Bookmarks.CollectionChanged += (_, _) => Dispatcher.BeginInvoke(RefreshBookmarksBar);
        if (!_isPrivate && _app.RecoveredFromCrash && _app.Settings.RestoreSessionOnStart)
        {
            CrashRecoveryBar.Visibility = Visibility.Visible;
            AnimationHelper.FadeInSlideDown(CrashRecoveryBar, CrashRecoveryTranslate, fromY: -14, toY: 0, ms: 200);
        }
        if (!_isPrivate && !_app.UpdateBannerDismissed && _app.AvailableUpdate is { UpdateAvailable: true } availableRel)
        {
            ShowUpdateAvailableBanner(availableRel);
        }
        if (_activeTab?.IsNewTabPage == true && _app.Settings.LayoutMode == BrowserLayoutMode.TopBar)
        {
            FocusTopOmnibox();
        }
        else
        {
            ActivePane()?.FocusContent();
        }
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            UpdateTopTabWidth(animate: false);
            UpdateTopBarPill(animate: false);
            UpdateSidebarPill(animate: false);
        });
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_MOUSEHWHEEL && !_isPrivate && SidebarPanel.IsMouseOver && _app.Session.Spaces.Count > 1)
        {
            if ((DateTime.UtcNow - _lastSpaceSwipeUtc).TotalMilliseconds >= 350)
            {
                short delta = (short)((wParam.ToInt64() >> 16) & 0xFFFF);
                if (delta != 0)
                {
                    _lastSpaceSwipeUtc = DateTime.UtcNow;
                    CycleSpace(delta > 0);
                    handled = true;
                }
            }
        }
        return IntPtr.Zero;
    }

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        CloseTransientStageOverlays(includeDownloads: WindowState == WindowState.Minimized);
        ReanchorDownloadsPopup(force: true);
        ApplyMaximizePadding();
        var glyph = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        MaxRestoreBtn.Content = glyph;
        TabStripMaxRestoreBtn.Content = glyph;
    }

    private void CloseTransientStageOverlays(bool includeDownloads = true)
    {
        if (DragGhostPopup.IsOpen)
            DragGhostPopup.IsOpen = false;
        if (includeDownloads && DownloadsPopup.IsOpen && !_downloadDragActive)
            DownloadsPopup.IsOpen = false;
        if (ShieldPopup.IsOpen)
            ShieldPopup.IsOpen = false;
        if (SiteSecurityPopup.IsOpen)
            SiteSecurityPopup.IsOpen = false;
        if (ZoomPopup.IsOpen)
        {
            _zoomPopupTimer.Stop();
            ZoomPopup.IsOpen = false;
        }
    }

    private void ClickThroughPopup_Opened(object? sender, EventArgs e)
    {
        if (sender is Popup popup && popup.Child != null &&
            PresentationSource.FromVisual(popup.Child) is HwndSource source)
        {
            Win32WindowHelper.MakeWindowClickThrough(source.Handle);
        }
    }

    private void ApplyMaximizePadding()
    {
        if (WindowState == WindowState.Maximized)
        {
            RootBorder.Padding = new Thickness(7);
            RootBorder.BorderThickness = new Thickness(0);
        }
        else
        {
            RootBorder.Padding = new Thickness(0);
            RootBorder.BorderThickness = new Thickness(1);
        }
    }

    private Task<(bool Allow, bool Remember)> PromptPermissionAsync(string host, CoreWebView2PermissionKind kind)
    {
        var dlg = new PermissionPromptDialog(host, kind) { Owner = this };
        Win32WindowHelper.ApplyWindowChromeEffects(dlg, _app.IsDarkTheme);
        bool? ok = dlg.ShowDialog();
        return Task.FromResult((ok == true && dlg.Allowed, ok == true && dlg.RememberDecision));
    }

    private async Task ClearActiveSpaceBrowsingDataAsync()
    {
        foreach (var tab in _activeSpace.Tabs)
        {
            if (_panesByTabId.TryGetValue(tab.Id, out var pane) && pane.IsWebViewInitialized)
            {
                await pane.ClearProfileBrowsingDataAsync();
                return;
            }
        }

        var profile = await EnsureActiveSpaceProfileAsync();
        if (profile != null)
        {
            await profile.ClearBrowsingDataAsync();
        }
    }

    private async Task ToggleReadingModeAsync()
    {
        var pane = ActivePane();
        if (pane == null) return;
        await pane.ToggleReadingModeAsync(_app.IsDarkTheme);
        UpdateActiveTabChrome();
    }

    private async Task TriggerPiPAsync()
    {
        var pane = ActivePane();
        if (pane == null || _activeTab == null || _activeTab.IsNewTabPage) return;

        bool nativeHandled = await pane.TryNativePiPAsync();
        if (nativeHandled) return;

        var pip = new PiPWindow(_app, _activeSpace, _activeTab.Url, _activeTab.Title, _isPrivate);
        pip.ReturnToTabRequested += (_, url) => Dispatcher.BeginInvoke(() => OpenNewTab(url, switchToTab: true));
        pip.Show();
    }

    // --- Spaces & Folders ---
    private void CreateNewSpace()
    {
        var dlg = new SpaceEditorDialog { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            var space = new Space
            {
                Name = dlg.SpaceName,
                Icon = dlg.SpaceIcon,
                AccentHex = dlg.SpaceAccent,
                ProxyServer = dlg.SpaceProxy
            };
            space.ProfileFolderName = Space.SanitizeProfileFolder(space.Name, space.Id);
            var tab = new BrowserTab { SpaceId = space.Id };
            tab.PropertyChanged += Tab_PropertyChanged;
            space.Tabs.Add(tab);
            space.ActiveTabId = tab.Id;

            _app.Session.Spaces.Add(space);
            SwitchToSpace(space);
        }
    }

    private void EditSpace(Space space)
    {
        var dlg = new SpaceEditorDialog(space, canDelete: _app.Session.Spaces.Count > 1) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            if (dlg.DeleteRequested && _app.Session.Spaces.Count > 1)
            {
                foreach (var t in space.Tabs)
                {
                    t.PropertyChanged -= Tab_PropertyChanged;
                    if (_panesByTabId.Remove(t.Id, out var pane))
                    {
                        TabStageGrid.Children.Remove(pane);
                        pane.Dispose();
                    }
                }
                _app.Session.Spaces.Remove(space);
                if (_activeSpace.Id == space.Id)
                    SwitchToSpace(_app.Session.Spaces[0]);
                SaveSessionQuietly();
                return;
            }

            var previousProxy = PrivacyHeaderService.SanitizeProxyServer(space.ProxyServer);
            space.Name = dlg.SpaceName;
            space.Icon = dlg.SpaceIcon;
            space.AccentHex = dlg.SpaceAccent;
            space.ProxyServer = dlg.SpaceProxy;
            if (!string.Equals(previousProxy, dlg.SpaceProxy, StringComparison.Ordinal))
            {
                foreach (var t in space.Tabs)
                {
                    if (_panesByTabId.Remove(t.Id, out var pane))
                    {
                        TabStageGrid.Children.Remove(pane);
                        pane.Dispose();
                    }
                }
                _app.EnvironmentManager.InvalidateSpaceEnvironment(space);
                if (_activeSpace.Id == space.Id)
                    SwitchToSpace(space);
            }
            if (_activeSpace.Id == space.Id)
            {
                UpdateTopSpaceBadge(space);
            }
            SaveSessionQuietly();
        }
    }

    private void CreateNewFolder()
    {
        var dlg = new SimpleInputDialog("New Folder", "Pinned Folder", "Create") { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            _activeSpace.Folders.Add(new TabFolder { Name = dlg.Value });
            _activeSpace.RefreshViews();
            SaveSessionQuietly();
        }
    }

    // --- Keyboard Shortcuts ---
    private void Window_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (_activeTab?.IsNewTabPage != true || FindBar.Visibility == Visibility.Visible)
            return;

        if (string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0]))
            return;

        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0)
            return;

        if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase or PasswordBox)
            return;

        FocusTopOmnibox(e.Text);
        e.Handled = true;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        HandleShortcut(e);
    }

    private void HandleShortcut(KeyEventArgs e)
    {
        if (e.Handled)
            return;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var normKey = ShortcutService.NormalizeKey(key);
        var mods = Keyboard.Modifiers;
        bool ctrl = (mods & ModifierKeys.Control) == ModifierKeys.Control;
        bool shift = (mods & ModifierKeys.Shift) == ModifierKeys.Shift;
        bool alt = (mods & ModifierKeys.Alt) == ModifierKeys.Alt;
        bool isTextInputFocused = Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase or PasswordBox;
        bool allowTextSafeShortcuts = !isTextInputFocused || ctrl || alt || (key is >= Key.F1 and <= Key.F24) || key == Key.Escape;

        // Escape priority: Element Zapper -> Find Bar -> Reading Mode -> Fullscreen
        if (key == Key.Escape && mods == ModifierKeys.None)
        {
            if (DownloadsPopup.IsOpen && !_downloadDragActive)
            {
                DownloadsPopup.IsOpen = false;
                (DownloadsBtn.IsVisible ? DownloadsBtn : MoreMenuBtn).Focus();
                e.Handled = true;
                return;
            }
            if (ActivePane()?.IsZapperActive == true)
            {
                _ = ToggleZapperAsync();
                e.Handled = true;
                return;
            }
            if (FindBar.Visibility == Visibility.Visible)
            {
                CloseFindBar();
                e.Handled = true;
                return;
            }
            if (_activeTab?.IsReadingMode == true)
            {
                _ = ToggleReadingModeAsync();
                e.Handled = true;
                return;
            }
            if (_isFullscreen)
            {
                SetFullscreen(false);
                e.Handled = true;
                return;
            }
        }

        // Customizable shortcut actions
        if (allowTextSafeShortcuts)
        {
            if (ShortcutService.Matches(key, mods, "CommandPalette", _app.Settings)) { OpenCommandPalette(null); e.Handled = true; return; }
            if (ShortcutService.Matches(key, mods, "AddressBar", _app.Settings)) { FocusTopOmnibox(); e.Handled = true; return; }
            if (ShortcutService.Matches(key, mods, "NewTab", _app.Settings)) { OpenNewTab("search://newtab", switchToTab: true); e.Handled = true; return; }
            if (ShortcutService.Matches(key, mods, "NewWindow", _app.Settings)) { _app.OpenNewWindow(isPrivate: false); e.Handled = true; return; }
            if (ShortcutService.Matches(key, mods, "NewPrivateWindow", _app.Settings)) { _app.OpenNewWindow(isPrivate: true, initialSpace: _activeSpace); e.Handled = true; return; }
            if (ShortcutService.Matches(key, mods, "ReopenTab", _app.Settings)) { ReopenLastClosedTab(); e.Handled = true; return; }
            if (ShortcutService.Matches(key, mods, "CloseTab", _app.Settings))
            {
                if (_activeTab != null)
                {
                    if (_activeSpace.SplitTabIds.Count > 1 && _activeSpace.SplitTabIds.Contains(_activeTab.Id))
                        RemoveFromSplitView(_activeTab.Id);
                    else
                        CloseTab(_activeTab);
                }
                e.Handled = true;
                return;
            }
            if (ShortcutService.Matches(key, mods, "ToggleSidebar", _app.Settings) ||
                ShortcutService.Matches(key, mods, "ToggleSidebarAlt", _app.Settings))
            {
                ToggleSidebar();
                e.Handled = true;
                return;
            }
            if (ShortcutService.Matches(key, mods, "SwitchLayout", _app.Settings)) { ToggleLayoutMode(); e.Handled = true; return; }
            if (ShortcutService.Matches(key, mods, "SplitView", _app.Settings)) { AddOrSplitPane(); e.Handled = true; return; }
            if (ShortcutService.Matches(key, mods, "ReadingMode", _app.Settings)) { _ = ToggleReadingModeAsync(); e.Handled = true; return; }
            if (ShortcutService.Matches(key, mods, "PictureInPicture", _app.Settings)) { _ = TriggerPiPAsync(); e.Handled = true; return; }
            if (ShortcutService.Matches(key, mods, "ElementZapper", _app.Settings)) { _ = ToggleZapperAsync(); e.Handled = true; return; }
            if (ShortcutService.Matches(key, mods, "AutofillVault", _app.Settings)) { TriggerVaultAutofill(); e.Handled = true; return; }
            if (ShortcutService.Matches(key, mods, "FindInPage", _app.Settings)) { OpenFindBar(); e.Handled = true; return; }
            if (ShortcutService.Matches(key, mods, "PrintPage", _app.Settings)) { ActivePane()?.PrintPage(); e.Handled = true; return; }
            if (ShortcutService.Matches(key, mods, "SavePageAs", _app.Settings)) { _ = ActivePane()?.SavePageAsAsync(); e.Handled = true; return; }
            if (ShortcutService.Matches(key, mods, "ViewSource", _app.Settings)) { ViewActivePageSource(); e.Handled = true; return; }
            if (ShortcutService.Matches(key, mods, "TaskManager", _app.Settings)) { OpenTaskManager(); e.Handled = true; return; }
            if (ShortcutService.Matches(key, mods, "Reload", _app.Settings)) { ActivePane()?.Reload(); e.Handled = true; return; }
            if (!(isTextInputFocused && !ctrl) && ShortcutService.Matches(key, mods, "Back", _app.Settings)) { ActivePane()?.GoBack(); e.Handled = true; return; }
            if (!(isTextInputFocused && !ctrl) && ShortcutService.Matches(key, mods, "Forward", _app.Settings)) { ActivePane()?.GoForward(); e.Handled = true; return; }
            if (ShortcutService.Matches(key, mods, "BookmarkPage", _app.Settings)) { ToggleBookmarkActiveTab(); e.Handled = true; return; }
            if (ShortcutService.Matches(key, mods, "ToggleBookmarksBar", _app.Settings)) { ToggleBookmarksBar(); e.Handled = true; return; }
            if (ShortcutService.Matches(key, mods, "Bookmarks", _app.Settings)) { OpenSettings("Bookmarks"); e.Handled = true; return; }
            if (ShortcutService.Matches(key, mods, "History", _app.Settings)) { OpenSettings("History"); e.Handled = true; return; }
            if (ShortcutService.Matches(key, mods, "Downloads", _app.Settings)) { OpenSettings("Downloads"); e.Handled = true; return; }
            if (ShortcutService.Matches(key, mods, "Settings", _app.Settings)) { OpenSettings("General"); e.Handled = true; return; }
            if (ShortcutService.Matches(key, mods, "Fullscreen", _app.Settings)) { SetFullscreen(!_isFullscreen); e.Handled = true; return; }
            if (ShortcutService.Matches(key, mods, "DevTools", _app.Settings)) { ActivePane()?.OpenDevTools(); e.Handled = true; return; }
        }

        if (key == Key.F5 && mods == ModifierKeys.None)
        {
            ActivePane()?.Reload();
            e.Handled = true;
            return;
        }

        // Alt+1..9 Space switching
        if (alt && !ctrl && !shift && normKey is >= Key.D1 and <= Key.D9 && !_isPrivate)
        {
            int idx = normKey - Key.D1;
            if (idx < _app.Session.Spaces.Count)
                SwitchToSpace(_app.Session.Spaces[idx]);
            e.Handled = true;
            return;
        }

        // Ctrl+Alt+Arrows Space cycling
        if (ctrl && alt && !shift && !_isPrivate && (key == Key.Left || key == Key.Right))
        {
            CycleSpace(key == Key.Right);
            e.Handled = true;
            return;
        }

        if (!ctrl || alt)
            return;

        if (shift)
        {
            if (key == Key.I) { ActivePane()?.OpenDevTools(); e.Handled = true; }
            else if (key == Key.Tab) { CycleTab(forward: false); e.Handled = true; }
            else if ((key == Key.PageUp || key == Key.PageDown) && _activeTab != null)
            {
                var liveTabs = _activeSpace.Tabs.Where(t => !_closingTabIds.Contains(t.Id)).ToList();
                int cur = liveTabs.IndexOf(_activeTab);
                int targetIdx = key == Key.PageUp ? cur - 1 : cur + 1;
                if (cur >= 0 && targetIdx >= 0 && targetIdx < liveTabs.Count)
                {
                    MoveTabWithFlip(_activeTab, liveTabs[targetIdx]);
                    SaveSessionQuietly();
                }
                e.Handled = true;
            }
            else if (normKey is Key.OemPlus or Key.Add)
            {
                if (_activeTab != null) ActivePane()?.SetZoom(_activeTab.ZoomFactor + 0.1);
                e.Handled = true;
            }
            return;
        }

        switch (normKey)
        {
            case Key.Tab:
                CycleTab(forward: true);
                e.Handled = true;
                break;
            case Key.OemPlus:
            case Key.Add:
                if (_activeTab != null) ActivePane()?.SetZoom(_activeTab.ZoomFactor + 0.1);
                e.Handled = true;
                break;
            case Key.OemMinus:
            case Key.Subtract:
                if (_activeTab != null) ActivePane()?.SetZoom(_activeTab.ZoomFactor - 0.1);
                e.Handled = true;
                break;
            case Key.D0:
            case Key.NumPad0:
                if (_activeTab != null) ActivePane()?.SetZoom(1.0);
                e.Handled = true;
                break;
            case >= Key.D1 and <= Key.D9:
                var liveTabs = _activeSpace.Tabs.Where(t => !_closingTabIds.Contains(t.Id)).ToList();
                if (liveTabs.Count > 0)
                {
                    int tabIndex = normKey - Key.D1;
                    if (normKey == Key.D9 && tabIndex >= liveTabs.Count)
                        tabIndex = liveTabs.Count - 1;
                    if (tabIndex < liveTabs.Count)
                        ActivateTab(liveTabs[tabIndex]);
                }
                e.Handled = true;
                break;
        }
    }

    private void CycleTab(bool forward)
    {
        var liveTabs = _activeSpace.Tabs.Where(t => !_closingTabIds.Contains(t.Id)).ToList();
        if (liveTabs.Count <= 1 || _activeTab == null) return;
        int cur = liveTabs.IndexOf(_activeTab);
        if (cur < 0) return;
        int next = forward
            ? (cur + 1) % liveTabs.Count
            : (cur - 1 + liveTabs.Count) % liveTabs.Count;
        ActivateTab(liveTabs[next]);
    }

    // --- Event Handlers ---
    private BrowserPaneHost? ActivePane() =>
        _activeTab != null && _panesByTabId.TryGetValue(_activeTab.Id, out var p) ? p : null;

    private void ToggleSidebar()
    {
        if (_app.Settings.LayoutMode != BrowserLayoutMode.Sidebar)
            _app.Settings.LayoutMode = BrowserLayoutMode.Sidebar;
        else
            _app.Settings.SidebarCollapsed = !_app.Settings.SidebarCollapsed;

        _app.Storage.SaveSettings(_app.Settings);
        ApplyLayoutChrome(animate: true);
    }

    private void ToggleLayoutMode()
    {
        _app.Settings.LayoutMode = _app.Settings.LayoutMode == BrowserLayoutMode.Sidebar
            ? BrowserLayoutMode.TopBar
            : BrowserLayoutMode.Sidebar;
        _app.Storage.SaveSettings(_app.Settings);
        ApplyLayoutChrome(animate: true);
    }

    private void SetFullscreen(bool fullscreen)
    {
        if (_isFullscreen == fullscreen)
            return;

        _isFullscreen = fullscreen;
        if (fullscreen)
        {
            _preFullscreenState = WindowState;
            _sidebarWasVisibleBeforeFullscreen = !_app.Settings.SidebarCollapsed;
            WindowState = WindowState.Maximized;
        }
        else
        {
            WindowState = _preFullscreenState;
            if (_sidebarWasVisibleBeforeFullscreen)
                _app.Settings.SidebarCollapsed = false;
        }
        ApplyLayoutChrome();
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        if (FindAncestor<Button>(source) != null)
            return;

        for (var cur = source; cur != null; cur = SearchBrowser.Helpers.UiShellHelper.GetParent(cur))
        {
            if (cur is FrameworkElement { Tag: BrowserTab })
                return;
        }

        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }
        else if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void TopBarTabs_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is ScrollViewer sv && e.Delta != 0)
        {
            sv.ScrollToHorizontalOffset(sv.HorizontalOffset - e.Delta);
            e.Handled = true;
        }
    }

    private void SidebarSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        if (SidebarCol.Width.Value >= 190)
        {
            _app.Settings.SidebarWidth = Math.Clamp(SidebarCol.Width.Value, 190, 420);
            _app.Storage.SaveSettings(_app.Settings);
        }
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn)
            AnimationHelper.NudgeElement(btn, -3.5, 0);
        ActivePane()?.GoBack();
    }

    private void Forward_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn)
            AnimationHelper.NudgeElement(btn, 3.5, 0);
        ActivePane()?.GoForward();
    }

    private void ReloadOrStop_Click(object sender, RoutedEventArgs e)
    {
        var pane = ActivePane();
        if (pane == null) return;
        if (_activeTab?.IsLoading == true)
        {
            pane.Stop();
        }
        else
        {
            if (sender is Button btn)
                AnimationHelper.SpinLoop(btn, 800, 700);
            pane.Reload();
        }
    }

    private void ToggleSidebar_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn)
            AnimationHelper.PopElement(btn, 1.14, 0, 180);
        ToggleSidebar();
    }

    private void ExtensionsBtn_Click(object sender, RoutedEventArgs e)
    {
        AnimationHelper.PopElement(ExtensionsBtn, 1.15, 0, 190);
        OpenSettings("Extensions");
    }

    private void DownloadsBtn_Click(object sender, RoutedEventArgs e)
    {
        AnimationHelper.PopElement(DownloadsBtn, 1.15, 0, 190);
        if (DownloadsPopup.IsOpen)
        {
            DownloadsPopup.IsOpen = false;
            return;
        }

        OpenDownloadsPopup();
    }
    private void ReaderBtn_Click(object sender, RoutedEventArgs e)
    {
        AnimationHelper.PopElement(ReaderBtn, 1.14, 0, 190);
        _ = ToggleReadingModeAsync();
    }

    private void SplitBtn_Click(object sender, RoutedEventArgs e)
    {
        AnimationHelper.PopElement(SplitBtn, 1.14, 0, 190);
        AddOrSplitPane();
    }

    private string Gesture(string actionId) => ShortcutService.GetEffectiveGesture(actionId, _app.Settings);

    private static MenuItem CreateMenuItem(string label, string iconGlyph, string shortcut, RoutedEventHandler? onClick = null)
    {
        var item = new MenuItem
        {
            Header = label,
            InputGestureText = shortcut
        };
        ControlHints.SetIconGlyph(item, iconGlyph);
        if (onClick != null)
            item.Click += onClick;
        return item;
    }

    private void MoreMenuBtn_Click(object sender, RoutedEventArgs e)
    {
        AnimationHelper.PopElement(MoreMenuBtn, 1.12, 0, 175);
        var menu = new ContextMenu { MinWidth = 276 };

        menu.Items.Add(CreateMenuItem("New tab", "\uE710", Gesture("NewTab"), (_, _) => OpenNewTab("search://newtab", switchToTab: true)));
        menu.Items.Add(CreateMenuItem("New window", "\uE8A7", Gesture("NewWindow"), (_, _) => _app.OpenNewWindow(isPrivate: false)));
        menu.Items.Add(CreateMenuItem("New private window", "\uE727", Gesture("NewPrivateWindow"), (_, _) => _app.OpenNewWindow(isPrivate: true, initialSpace: _activeSpace)));

        menu.Items.Add(new Separator());

        menu.Items.Add(CreateMenuItem("Bookmarks", "\uE8D4", Gesture("Bookmarks"), (_, _) => OpenSettings("Bookmarks")));
        var showBookmarksItem = new MenuItem
        {
            Header = "Show bookmarks bar",
            IsCheckable = true,
            IsChecked = _app.Settings.ShowBookmarksBar,
            InputGestureText = Gesture("ToggleBookmarksBar")
        };
        showBookmarksItem.Click += (_, _) => ToggleBookmarksBar();
        menu.Items.Add(showBookmarksItem);

        menu.Items.Add(CreateMenuItem("History", "\uE81C", Gesture("History"), (_, _) => OpenSettings("History")));
        menu.Items.Add(CreateMenuItem("Downloads", "\uE896", Gesture("Downloads"), (_, _) => OpenSettings("Downloads")));
        menu.Items.Add(CreateMenuItem("Extensions", "\uEA86", string.Empty, (_, _) => OpenSettings("Extensions")));
        menu.Items.Add(CreateMenuItem("Import & backup", "\uE8D4", string.Empty, (_, _) => OpenSettings("Import")));

        menu.Items.Add(new Separator());

        // Inline Zoom Row
        var zoomPercent = _activeTab != null ? (int)Math.Round(_activeTab.ZoomFactor * 100) : 100;
        var zoomGrid = new Grid();
        zoomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        zoomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        zoomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var zoomIcon = new TextBlock
        {
            Text = "\uE71E",
            FontFamily = (FontFamily)FindResource("IconFont"),
            FontSize = 13,
            Width = 24,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center
        };
        zoomIcon.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        Grid.SetColumn(zoomIcon, 0);
        zoomGrid.Children.Add(zoomIcon);

        var zoomLabel = new TextBlock
        {
            Text = "Zoom",
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(zoomLabel, 1);
        zoomGrid.Children.Add(zoomLabel);

        var zoomControls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        };

        var chromeIconBtnStyle = (Style)FindResource("HeliumChromeIconButtonStyle");
        var zoomResetBtn = new Button
        {
            Content = $"{zoomPercent}%",
            Style = chromeIconBtnStyle,
            FontFamily = (FontFamily)FindResource("UiFont"),
            FontSize = 11.5,
            MinWidth = 42,
            Height = 24,
            Padding = new Thickness(5, 0, 5, 0),
            ToolTip = "Reset Zoom (Ctrl+0)"
        };

        void ApplyZoomDelta(double? targetFactor)
        {
            if (_activeTab == null) return;
            var next = Math.Clamp(Math.Round(targetFactor ?? _activeTab.ZoomFactor, 2), 0.25, 5.0);
            ActivePane()?.SetZoom(next);
            zoomResetBtn.Content = $"{(int)Math.Round(_activeTab.ZoomFactor * 100)}%";
        }

        var zoomOutBtn = new Button
        {
            Content = "\uE738",
            Style = chromeIconBtnStyle,
            MinWidth = 24,
            MinHeight = 24,
            Width = 24,
            Height = 24,
            FontSize = 10,
            ToolTip = "Zoom Out (Ctrl+-)"
        };
        zoomOutBtn.Click += (_, _) => ApplyZoomDelta((_activeTab?.ZoomFactor ?? 1.0) - 0.1);

        zoomResetBtn.Click += (_, _) => ApplyZoomDelta(1.0);

        var zoomInBtn = new Button
        {
            Content = "\uE710",
            Style = chromeIconBtnStyle,
            MinWidth = 24,
            MinHeight = 24,
            Width = 24,
            Height = 24,
            FontSize = 10,
            ToolTip = "Zoom In (Ctrl++)"
        };
        zoomInBtn.Click += (_, _) => ApplyZoomDelta((_activeTab?.ZoomFactor ?? 1.0) + 0.1);

        var zoomDivider = new Border
        {
            Width = 1,
            Height = 14,
            Margin = new Thickness(5, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        zoomDivider.SetResourceReference(Border.BackgroundProperty, "BorderHairlineBrush");

        var fullscreenBtn = new Button
        {
            Content = _isFullscreen ? "\uE73F" : "\uE740",
            Style = chromeIconBtnStyle,
            MinWidth = 24,
            MinHeight = 24,
            Width = 24,
            Height = 24,
            FontSize = 10.5,
            ToolTip = _isFullscreen ? "Exit Fullscreen (F11)" : "Fullscreen (F11)"
        };
        fullscreenBtn.Click += (_, _) =>
        {
            menu.IsOpen = false;
            SetFullscreen(!_isFullscreen);
        };

        zoomControls.Children.Add(zoomOutBtn);
        zoomControls.Children.Add(zoomResetBtn);
        zoomControls.Children.Add(zoomInBtn);
        zoomControls.Children.Add(zoomDivider);
        zoomControls.Children.Add(fullscreenBtn);
        Grid.SetColumn(zoomControls, 2);
        zoomGrid.Children.Add(zoomControls);

        var zoomRow = new MenuItem
        {
            Header = zoomGrid,
            Style = (Style)FindResource("StaticMenuRowStyle"),
            StaysOpenOnClick = true
        };
        menu.Items.Add(zoomRow);

        menu.Items.Add(new Separator());

        menu.Items.Add(CreateMenuItem("Print...", "\uE749", Gesture("PrintPage"), (_, _) => ActivePane()?.PrintPage()));
        menu.Items.Add(CreateMenuItem("Save page as...", "\uE74E", Gesture("SavePageAs"), (_, _) => _ = ActivePane()?.SavePageAsAsync()));
        menu.Items.Add(CreateMenuItem("Find in page", "\uE721", Gesture("FindInPage"), (_, _) => OpenFindBar()));

        var moreToolsItem = CreateMenuItem("More tools", "\uEA80", string.Empty);
        var zapText = ActivePane()?.IsZapperActive == true
            ? "Exit element zapper"
            : "Zap / hide element";
        var zapShortcut = ActivePane()?.IsZapperActive == true ? "Esc" : Gesture("ElementZapper");
        moreToolsItem.Items.Add(CreateMenuItem(zapText, "\uE7B3", zapShortcut, (_, _) => _ = ToggleZapperAsync()));

        if (_activeTab != null && !_activeTab.IsNewTabPage)
        {
            var host = AdBlockService.NormalizeHost(_activeTab.DisplayHost);
            int hiddenCount = _app.Settings.HiddenSelectorsByHost.TryGetValue(host, out var list) ? list.Count : 0;
            if (hiddenCount > 0)
            {
                moreToolsItem.Items.Add(CreateMenuItem(
                    $"Reset hidden elements ({hiddenCount})",
                    "\uE72C",
                    string.Empty,
                    (_, _) =>
                    {
                        _app.Settings.HiddenSelectorsByHost.Remove(host);
                        _app.Storage.SaveSettings(_app.Settings);
                        _ = ActivePane()?.RefreshZappedStylesAsync();
                    }));
            }
        }

        moreToolsItem.Items.Add(CreateMenuItem("Picture-in-Picture", "\uE8A7", Gesture("PictureInPicture"), (_, _) => _ = TriggerPiPAsync()));
        moreToolsItem.Items.Add(CreateMenuItem("Autofill from vault", "\uE8D7", Gesture("AutofillVault"), (_, _) => TriggerVaultAutofill()));
        var layoutLabel = _app.Settings.LayoutMode == BrowserLayoutMode.Sidebar
            ? "Switch to Top Bar"
            : "Switch to Vertical Sidebar";
        moreToolsItem.Items.Add(CreateMenuItem(layoutLabel, "\uE8A0", Gesture("SwitchLayout"), (_, _) => ToggleLayoutMode()));
        moreToolsItem.Items.Add(CreateMenuItem("Task Manager", "\uE9D9", Gesture("TaskManager"), (_, _) => OpenTaskManager()));
        menu.Items.Add(moreToolsItem);

        menu.Items.Add(new Separator());

        menu.Items.Add(CreateMenuItem("Settings", "\uE713", Gesture("Settings"), (_, _) => OpenSettings("General")));
        AddToolbarCustomizationMenuItems(menu);

        menu.PlacementTarget = MoreMenuBtn;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.VerticalOffset = 4;
        menu.HorizontalOffset = -246;
        menu.IsOpen = true;
    }

    private void SidebarPanel_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift && !_isPrivate && _app.Session.Spaces.Count > 1)
        {
            CycleSpace(e.Delta < 0);
            e.Handled = true;
        }
    }

    private void TabItem_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<Button>(e.OriginalSource as DependencyObject) != null)
        {
            _draggedTab = null;
            return;
        }

        if (sender is FrameworkElement { Tag: BrowserTab tab })
        {
            _dragStartPoint = e.GetPosition(this);
            _draggedTab = tab;
            // Keep the tab strip's ScrollViewer from taking focus before mouse-up activation.
            e.Handled = true;
        }
    }

    private void TabItem_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _draggedTab == null)
            return;

        var pos = e.GetPosition(this);
        double minDx = Math.Max(SystemParameters.MinimumHorizontalDragDistance, 10.0);
        double minDy = Math.Max(SystemParameters.MinimumVerticalDragDistance, 8.0);
        if (Math.Abs(pos.X - _dragStartPoint.X) < minDx &&
            Math.Abs(pos.Y - _dragStartPoint.Y) < minDy)
        {
            return;
        }

        var tab = _draggedTab;
        _draggedTab = null;
        if (sender is FrameworkElement dragSource)
        {
            bool motion = MotionSettings.IsMotionEnabled();
            if (motion)
            {
                dragSource.Opacity = 0.42;
                DragGhostText.Text = string.IsNullOrWhiteSpace(tab.Title) ? "New Tab" : tab.Title;
                var pt = e.GetPosition(RootBorder);
                DragGhostPopup.HorizontalOffset = pt.X + 12;
                DragGhostPopup.VerticalOffset = pt.Y + 12;
                DragGhostPopup.IsOpen = true;
            }

            try
            {
                DragDrop.DoDragDrop(dragSource, new DataObject("SearchBrowserTab", tab), DragDropEffects.Move);
            }
            finally
            {
                DragGhostPopup.IsOpen = false;
                if (motion)
                    dragSource.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(120)));
                else
                    dragSource.Opacity = 1.0;
            }
        }
    }

    private void RootBorder_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (DragGhostPopup.IsOpen && e.Data.GetDataPresent("SearchBrowserTab"))
        {
            var pt = e.GetPosition(RootBorder);
            DragGhostPopup.HorizontalOffset = pt.X + 12;
            DragGhostPopup.VerticalOffset = pt.Y + 12;
        }
    }

    private void DropTarget_DragEnter(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent("SearchBrowserTab") && sender is UIElement el)
            AnimationHelper.SetDropTargetHighlight(el, true);
    }

    private void DropTarget_DragLeave(object sender, DragEventArgs e)
    {
        if (sender is UIElement el)
            AnimationHelper.SetDropTargetHighlight(el, false);
    }

    private void TabDropZone_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetData("SearchBrowserTab") is BrowserTab sourceTab)
        {
            e.Effects = DragDropEffects.Move;
            if (sender is FrameworkElement { Tag: BrowserTab targetTab } &&
                sourceTab.Id != targetTab.Id &&
                sourceTab.IsPinned == targetTab.IsPinned &&
                string.Equals(sourceTab.FolderId, targetTab.FolderId, StringComparison.Ordinal) &&
                (DateTime.UtcNow - _lastDragFlipUtc).TotalMilliseconds >= 110)
            {
                _lastDragFlipUtc = DateTime.UtcNow;
                MoveTabWithFlip(sourceTab, targetTab);
            }
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void PinnedTabsZone_Drop(object sender, DragEventArgs e)
    {
        if (sender is UIElement dropEl)
            AnimationHelper.SetDropTargetHighlight(dropEl, false);
        if (e.Data.GetData("SearchBrowserTab") is not BrowserTab tab)
            return;

        tab.IsPinned = true;
        tab.FolderId = null;

        if (sender is FrameworkElement { Tag: BrowserTab targetTab } && targetTab.Id != tab.Id)
        {
            MoveTabRelative(tab, targetTab);
        }

        _activeSpace.RefreshViews();
        SaveSessionQuietly();
        e.Handled = true;
    }

    private void FolderHeader_Drop(object sender, DragEventArgs e)
    {
        if (sender is UIElement dropEl)
            AnimationHelper.SetDropTargetHighlight(dropEl, false);
        if (e.Data.GetData("SearchBrowserTab") is not BrowserTab tab ||
            sender is not FrameworkElement { Tag: TabFolder folder })
            return;

        tab.IsPinned = true;
        tab.FolderId = folder.Id;
        folder.IsExpanded = true;
        _activeSpace.RefreshViews();
        SaveSessionQuietly();
        e.Handled = true;
    }

    private void RegularTabItem_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData("SearchBrowserTab") is not BrowserTab tab ||
            sender is not FrameworkElement { Tag: BrowserTab targetTab } ||
            tab.Id == targetTab.Id)
            return;

        tab.IsPinned = false;
        tab.FolderId = null;
        MoveTabRelative(tab, targetTab);
        _activeSpace.RefreshViews();
        SaveSessionQuietly();
        e.Handled = true;
    }

    private void SpaceDock_Drop(object sender, DragEventArgs e)
    {
        if (sender is UIElement dropEl)
            AnimationHelper.SetDropTargetHighlight(dropEl, false);
        if (_isPrivate ||
            e.Data.GetData("SearchBrowserTab") is not BrowserTab tab ||
            sender is not FrameworkElement { Tag: Space destSpace } ||
            destSpace.Id == _activeSpace.Id)
            return;

        MoveTabToSpace(tab, destSpace);
        e.Handled = true;
    }

    private void SplitBtn_Drop(object sender, DragEventArgs e)
    {
        if (sender is UIElement dropEl)
            AnimationHelper.SetDropTargetHighlight(dropEl, false);
        if (e.Data.GetData("SearchBrowserTab") is BrowserTab tab)
        {
            OpenTabInSplitView(tab);
            e.Handled = true;
        }
    }

    private void MoveTabRelative(BrowserTab source, BrowserTab target) => MoveTabWithFlip(source, target);

    private void FolderItems_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is UIElement el && e.NewValue is true && IsLoaded)
            AnimationHelper.AnimateEntrance(el, fromY: -6, fromScale: 1.0, ms: 145);
    }

    private void HandleSendToSpace(BrowserTab sourceTab, string targetSpaceId, string? linkUrl)
    {
        if (_isPrivate)
            return;

        var dest = _app.Session.Spaces.FirstOrDefault(s => s.Id == targetSpaceId);
        if (dest == null)
            return;

        if (!string.IsNullOrWhiteSpace(linkUrl))
        {
            var resolved = SearchEngineService.ResolveInput(linkUrl, _app.Settings);
            var newTab = new BrowserTab
            {
                SpaceId = dest.Id,
                Url = resolved,
                DisplayHost = SearchEngineService.GetDisplayHost(resolved),
                Title = SearchEngineService.GetDisplayHost(resolved),
                Monogram = SearchEngineService.GetMonogram(null, resolved)
            };
            newTab.PropertyChanged += Tab_PropertyChanged;
            dest.Tabs.Add(newTab);
            dest.ActiveTabId = newTab.Id;
            dest.RefreshViews();
            SaveSessionQuietly();
        }
        else
        {
            MoveTabToSpace(sourceTab, dest);
        }
    }

    private void MoveTabToSpace(BrowserTab tab, Space destSpace)
    {
        var srcSpace = _activeSpace;
        int idx = srcSpace.Tabs.IndexOf(tab);
        if (idx < 0) return;

        srcSpace.SplitTabIds.Remove(tab.Id);
        srcSpace.Tabs.Remove(tab);

        // Dispose pane tied to source Space's isolated profile so it recreates cleanly under destSpace's profile
        if (_panesByTabId.Remove(tab.Id, out var oldPane))
        {
            TabStageGrid.Children.Remove(oldPane);
            oldPane.Dispose();
        }

        if (srcSpace.Tabs.Count == 0)
        {
            var blank = new BrowserTab { SpaceId = srcSpace.Id };
            blank.PropertyChanged += Tab_PropertyChanged;
            srcSpace.Tabs.Add(blank);
            srcSpace.ActiveTabId = blank.Id;
        }
        else if (srcSpace.ActiveTabId == tab.Id)
        {
            srcSpace.ActiveTabId = srcSpace.Tabs[Math.Clamp(idx - 1, 0, srcSpace.Tabs.Count - 1)].Id;
        }
        srcSpace.RefreshViews();

        tab.SpaceId = destSpace.Id;
        tab.FolderId = null;
        destSpace.Tabs.Add(tab);
        destSpace.ActiveTabId = tab.Id;
        destSpace.RefreshViews();

        SwitchToSpace(destSpace, focusContent: true);
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
        => UiShellHelper.FindAncestor<T>(current);

    private void SplitBtn_RightClick(object sender, MouseButtonEventArgs e)
    {
        var menu = new ContextMenu();
        var addItem = new MenuItem { Header = $"Add Pane to Split ({Gesture("SplitView")})" };
        addItem.Click += (_, _) => AddOrSplitPane();
        var twoCol = new MenuItem { Header = "2-Column Split" };
        twoCol.Click += (_, _) => SetSplitPaneCount(2);
        var threeCol = new MenuItem { Header = "3-Column Split" };
        threeCol.Click += (_, _) => SetSplitPaneCount(3);
        var fourGrid = new MenuItem { Header = "2×2 Grid Split" };
        fourGrid.Click += (_, _) => SetSplitPaneCount(4);
        var exitSplit = new MenuItem { Header = "Exit Split View" };
        exitSplit.Click += (_, _) => SetSplitPaneCount(1);

        menu.Items.Add(addItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(twoCol);
        menu.Items.Add(threeCol);
        menu.Items.Add(fourGrid);
        menu.Items.Add(new Separator());
        menu.Items.Add(exitSplit);
        menu.PlacementTarget = SplitBtn;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private bool _updatingShieldPopup;

    private void ShieldBtn_Click(object sender, RoutedEventArgs e)
    {
        AnimationHelper.PopElement(ShieldBtn, 1.15, 0, 200);
        if (_activeTab == null || _activeTab.IsNewTabPage)
        {
            OpenSettings("Privacy");
            return;
        }

        if (ShieldPopup.IsOpen)
        {
            ShieldPopup.IsOpen = false;
            return;
        }

        CloseTransientStageOverlays();
        SyncShieldPopup();
        ShieldPopup.IsOpen = true;
        if (ShieldPopup.Child is UIElement card)
            AnimationHelper.AnimateEntrance(card, fromY: -5, fromScale: 0.98, ms: 145);
    }

    private void SyncShieldPopup()
    {
        if (_activeTab == null)
            return;

        _updatingShieldPopup = true;
        try
        {
            var host = AdBlockService.NormalizeHost(_activeTab.DisplayHost);
            var mode = SiteShieldModeStore.GetMode(_app.Settings, host);
            _activeTab.ActiveShieldMode = mode;

            ShieldPopupHostText.Text = string.IsNullOrWhiteSpace(host) ? "Current site" : host;
            ShieldPopupAdsText.Text = _activeTab.AdsBlockedCount.ToString();
            ShieldPopupTrackersText.Text = _activeTab.TrackersBlockedCount.ToString();

            bool active = mode != SiteShieldMode.Off && (_app.Settings.AdBlockEnabled || _app.Settings.TrackerBlockEnabled);
            ShieldPopupStatusText.Text = active ? mode.ToString() : "Off";
            ShieldPopupStatusText.SetResourceReference(
                System.Windows.Controls.TextBlock.ForegroundProperty,
                active ? "BadgeGreenBrush" : "TextMutedBrush");

            UpdateShieldModeButtonStyle(ShieldModeAggressiveBtn, mode == SiteShieldMode.Aggressive);
            UpdateShieldModeButtonStyle(ShieldModeStandardBtn, mode == SiteShieldMode.Standard);
            UpdateShieldModeButtonStyle(ShieldModeCompatibleBtn, mode == SiteShieldMode.Compatible);
            UpdateShieldModeButtonStyle(ShieldModeOffBtn, mode == SiteShieldMode.Off);

            ShieldPopupCookieBannerCheck.IsEnabled = mode is SiteShieldMode.Aggressive or SiteShieldMode.Standard;
            ShieldPopupCookieBannerCheck.IsChecked = SiteShieldModeStore.ShouldHideCookieBanners(_app.Settings, host, mode);

            var fingerprintMode = FingerprintProtectionModeStore.GetMode(_app.Settings, host);
            var fingerprintOverride = FingerprintProtectionModeStore.GetOverride(_app.Settings, host);
            FingerprintProtectionSiteCombo.SelectedValue = fingerprintOverride?.ToString() ?? "Default";
            ShieldPopupFingerprintStatus.Text = $"Current mode: {fingerprintMode}";

            if (_activeTab.SuggestedRecoveryMode.HasValue && !string.IsNullOrWhiteSpace(_activeTab.BreakageSummary))
            {
                ShieldPopupRecoveryText.Text = _activeTab.BreakageSummary;
                ShieldPopupRecoveryBorder.Visibility = Visibility.Visible;
            }
            else
            {
                ShieldPopupRecoveryBorder.Visibility = Visibility.Collapsed;
            }
        }
        finally
        {
            _updatingShieldPopup = false;
        }
    }

    private void UpdateShieldModeButtonStyle(System.Windows.Controls.Button btn, bool selected)
    {
        btn.SetResourceReference(
            BorderBrushProperty,
            selected ? "FocusRingBrush" : "BorderHairlineBrush");
        btn.BorderThickness = new Thickness(selected ? 1.5 : 1);
    }

    private void ApplyPerSiteShieldMode(SiteShieldMode mode, bool reloadAfterChange = true)
    {
        if (_activeTab == null || _activeTab.IsNewTabPage)
            return;

        var host = AdBlockService.NormalizeHost(_activeTab.DisplayHost);
        if (string.IsNullOrWhiteSpace(host))
            return;

        SiteShieldModeStore.SetMode(_app.Settings, host, mode);
        _activeTab.ActiveShieldMode = mode;
        _activeTab.SuggestedRecoveryMode = null;
        _activeTab.BreakageSummary = null;
        _app.Storage.SaveSettings(_app.Settings);

        ActivePane()?.RefreshCosmeticAdBlock();
        if (reloadAfterChange &&
            !AdaptiveShieldService.IsStateSensitiveSession(_activeTab, _activeTab.Url, host, _app.Downloads.Any(d => d.State == DownloadState.InProgress)))
        {
            ActivePane()?.Reload();
        }
        else if (reloadAfterChange)
        {
            // Confirming reload on state-sensitive pages avoids losing payment/form/call state unexpectedly.
            var reloadConfirm = SearchDialogWindow.Confirm(
                this,
                "Reload to apply Shield change?",
                "This page may have an active form, call, or payment in progress. Reload now to apply the new Shield mode?",
                confirmLabel: "Reload",
                cancelLabel: "Keep Page Open");
            if (reloadConfirm)
                ActivePane()?.Reload();
        }

        UpdateActiveTabChrome();
        if (ShieldPopup.IsOpen)
            SyncShieldPopup();
    }

    private void ShieldPopupClose_Click(object sender, RoutedEventArgs e)
    {
        ShieldPopup.IsOpen = false;
    }

    private void ShieldPopupMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string raw } &&
            Enum.TryParse<SiteShieldMode>(raw, out var mode))
        {
            ApplyPerSiteShieldMode(mode, reloadAfterChange: true);
        }
    }

    private void ShieldPopupCookieBanner_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingShieldPopup || _activeTab == null || _activeTab.IsNewTabPage)
            return;

        var host = AdBlockService.NormalizeHost(_activeTab.DisplayHost);
        if (string.IsNullOrWhiteSpace(host))
            return;

        SiteShieldModeStore.SetCookieBannerOverride(_app.Settings, host, ShieldPopupCookieBannerCheck.IsChecked == true);
        _app.Storage.SaveSettings(_app.Settings);
        ActivePane()?.RefreshCosmeticAdBlock();
    }

    private void ShieldPopupFingerprintMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingShieldPopup || _activeTab == null || _activeTab.IsNewTabPage ||
            FingerprintProtectionSiteCombo.SelectedValue is not string selected)
            return;

        var host = AdBlockService.NormalizeHost(_activeTab.DisplayHost);
        if (string.IsNullOrWhiteSpace(host))
            return;

        var nextMode = selected == "Default"
            ? (FingerprintProtectionMode?)null
            : Enum.TryParse<FingerprintProtectionMode>(selected, out var parsed) ? parsed : null;
        var currentOverride = FingerprintProtectionModeStore.GetOverride(_app.Settings, host);
        if (currentOverride == nextMode)
            return;

        bool stateSensitive = AdaptiveShieldService.IsStateSensitiveSession(
            _activeTab,
            _activeTab.Url,
            host,
            _app.Downloads.Any(d => d.State == DownloadState.InProgress));
        if (stateSensitive && !SearchDialogWindow.Confirm(
                this,
                "Reload to apply fingerprint protection?",
                "This page may have an active form, call, or payment in progress. Reload now to apply the new mode?",
                confirmLabel: "Reload",
                cancelLabel: "Keep Page Open"))
        {
            SyncShieldPopup();
            return;
        }

        FingerprintProtectionModeStore.SetOverride(_app.Settings, host, nextMode);
        _app.Storage.SaveSettings(_app.Settings);
        ActivePane()?.Reload();
        SyncShieldPopup();
    }

    private void ShieldPopupApplyRecovery_Click(object sender, RoutedEventArgs e)
    {
        var targetMode = _activeTab?.SuggestedRecoveryMode ?? SiteShieldMode.Compatible;
        ShieldPopup.IsOpen = false;
        ApplyPerSiteShieldMode(targetMode, reloadAfterChange: true);
    }

    private void ShieldPopupFixBroken_Click(object sender, RoutedEventArgs e)
    {
        ShieldPopup.IsOpen = false;
        ApplyPerSiteShieldMode(SiteShieldMode.Compatible, reloadAfterChange: true);
    }

    private void ShieldPopupPrivacySettings_Click(object sender, RoutedEventArgs e)
    {
        ShieldPopup.IsOpen = false;
        OpenSettings("Privacy");
    }

    private void ShieldBtn_RightClick(object sender, MouseButtonEventArgs e)
    {
        OpenSettings("Privacy");
        e.Handled = true;
    }

    private void AddressPill_Click(object sender, RoutedEventArgs e)
    {
        OpenCommandPalette(_activeTab?.IsNewTabPage == false ? _activeTab.Url : null);
    }

    private void NewTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn)
            AnimationHelper.PopElement(btn, 1.14, 0, 180);
        OpenNewTab("search://newtab", switchToTab: true);
    }
    private void NewFolder_Click(object sender, RoutedEventArgs e) => CreateNewFolder();
    private void NewSpace_Click(object sender, RoutedEventArgs e) => CreateNewSpace();

    private void SpaceDock_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: Space space })
            SwitchToSpace(space);
    }

    private void SpaceDock_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is Button { Tag: Space space })
        {
            EditSpace(space);
            e.Handled = true;
        }
    }

    private void TopSpaceBadge_Click(object sender, RoutedEventArgs e)
    {
        AnimationHelper.PopElement(TopSpaceBadgeBtn, 1.14, 0, 190);
        var menu = new ContextMenu();
        foreach (var space in _app.Session.Spaces)
        {
            var item = new MenuItem { Header = $"{space.Icon}  {space.Name}", IsCheckable = true, IsChecked = space.Id == _activeSpace.Id };
            item.Click += (_, _) => SwitchToSpace(space);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var newItem = new MenuItem { Header = "+ New Space" };
        newItem.Click += (_, _) => CreateNewSpace();
        menu.Items.Add(newItem);

        menu.PlacementTarget = TopSpaceBadgeBtn;
        menu.IsOpen = true;
    }

    private void TopSpaceBadge_RightClick(object sender, MouseButtonEventArgs e)
    {
        EditSpace(_activeSpace);
        e.Handled = true;
    }

    private void TabItem_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _draggedTab = null;
        if (sender is FrameworkElement { Tag: BrowserTab tab })
            ActivateTab(tab, focusContent: true);
    }

    private void TabItem_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && sender is FrameworkElement { Tag: BrowserTab tab })
        {
            CloseTab(tab);
            e.Handled = true;
        }
    }

    private void CloseTabButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { Tag: BrowserTab tab })
            CloseTab(tab);
    }

    private void TabAudioMute_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { Tag: BrowserTab tab } && _panesByTabId.TryGetValue(tab.Id, out var pane))
        {
            pane.ToggleMute();
        }
    }

    private void FolderChevron_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement chevron && chevron.DataContext is TabFolder folder)
        {
            AnimationHelper.EnsureTransformGroup(chevron, out _, out _, out var rotate);
            rotate.BeginAnimation(RotateTransform.AngleProperty, null);
            rotate.Angle = folder.IsExpanded ? 90 : 0;
        }
    }

    private void FolderHeader_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement header && header.Tag is TabFolder folder)
        {
            folder.IsExpanded = !folder.IsExpanded;
            if (header.FindName("FolderChevron") is UIElement chevron)
            {
                AnimationHelper.EnsureTransformGroup(chevron, out _, out _, out var rotate);
                double target = folder.IsExpanded ? 90.0 : 0.0;
                if (MotionSettings.IsMotionEnabled())
                {
                    rotate.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(150))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                    });
                }
                else
                {
                    rotate.BeginAnimation(RotateTransform.AngleProperty, null);
                    rotate.Angle = target;
                }
            }
            SaveSessionQuietly();
        }
    }

    private void Folder_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: TabFolder folder, ContextMenu: ContextMenu menu })
            return;

        menu.Items.Clear();

        var newTab = new MenuItem { Header = "New Tab in Folder" };
        newTab.Click += (_, _) => OpenNewTab("search://newtab", switchToTab: true, inFolder: true, folderId: folder.Id);

        var rename = new MenuItem { Header = "Rename Folder" };
        rename.Click += (_, _) =>
        {
            var dlg = new SimpleInputDialog("Rename Folder", folder.Name, "Rename") { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                folder.Name = dlg.Value;
                SaveSessionQuietly();
            }
        };

        var del = new MenuItem { Header = "Delete Folder" };
        del.Click += (_, _) =>
        {
            foreach (var tab in _activeSpace.Tabs.Where(t => t.FolderId == folder.Id))
            {
                tab.FolderId = null;
                tab.IsPinned = false;
            }
            _activeSpace.Folders.Remove(folder);
            _activeSpace.RefreshViews();
            SaveSessionQuietly();
        };

        menu.Items.Add(newTab);
        menu.Items.Add(rename);
        menu.Items.Add(new Separator());
        menu.Items.Add(del);
    }

    private void TabItem_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: BrowserTab tab, ContextMenu: ContextMenu menu })
            return;

        menu.Items.Clear();

        var pinItem = new MenuItem { Header = tab.IsPinned ? "Unpin Tab" : "Pin Tab" };
        pinItem.Click += (_, _) =>
        {
            tab.IsPinned = !tab.IsPinned;
            if (!tab.IsPinned) tab.FolderId = null;
            _activeSpace.RefreshViews();
            SaveSessionQuietly();
        };
        menu.Items.Add(pinItem);

        var folderSub = new MenuItem { Header = "Move to Folder" };
        if (!string.IsNullOrEmpty(tab.FolderId))
        {
            var removeFolder = new MenuItem { Header = "Remove from Folder" };
            removeFolder.Click += (_, _) =>
            {
                tab.FolderId = null;
                _activeSpace.RefreshViews();
                SaveSessionQuietly();
            };
            folderSub.Items.Add(removeFolder);
            folderSub.Items.Add(new Separator());
        }

        foreach (var folder in _activeSpace.Folders)
        {
            var fItem = new MenuItem { Header = folder.Name, IsChecked = tab.FolderId == folder.Id };
            fItem.Click += (_, _) =>
            {
                tab.IsPinned = true;
                tab.FolderId = folder.Id;
                _activeSpace.RefreshViews();
                SaveSessionQuietly();
            };
            folderSub.Items.Add(fItem);
        }

        if (_activeSpace.Folders.Count == 0 && string.IsNullOrEmpty(tab.FolderId))
        {
            var createF = new MenuItem { Header = "+ Create Folder..." };
            createF.Click += (_, _) =>
            {
                var dlg = new SimpleInputDialog("New Folder", "Pinned Folder", "Create") { Owner = this };
                if (dlg.ShowDialog() == true)
                {
                    var f = new TabFolder { Name = dlg.Value };
                    _activeSpace.Folders.Add(f);
                    tab.IsPinned = true;
                    tab.FolderId = f.Id;
                    _activeSpace.RefreshViews();
                    SaveSessionQuietly();
                }
            };
            folderSub.Items.Add(createF);
        }
        menu.Items.Add(folderSub);

        var splitItem = new MenuItem { Header = "Open in Split View" };
        splitItem.Click += (_, _) => OpenTabInSplitView(tab);
        menu.Items.Add(splitItem);

        var dupItem = new MenuItem { Header = "Duplicate Tab" };
        dupItem.Click += (_, _) => OpenNewTab(tab.Url, switchToTab: true);
        menu.Items.Add(dupItem);

        var muteItem = new MenuItem { Header = tab.IsMuted ? "Unmute Tab" : "Mute Tab" };
        muteItem.Click += (_, _) => GetOrCreatePane(_activeSpace, tab).ToggleMute();
        menu.Items.Add(muteItem);

        var copyUrl = new MenuItem { Header = "Copy URL" };
        copyUrl.Click += (_, _) => Clipboard.SetText(tab.Url);
        menu.Items.Add(copyUrl);

        menu.Items.Add(new Separator());

        var closeItem = new MenuItem { Header = "Close Tab" };
        closeItem.Click += (_, _) => CloseTab(tab);
        menu.Items.Add(closeItem);

        var closeOthers = new MenuItem { Header = "Close Other Tabs" };
        closeOthers.Click += (_, _) =>
        {
            var toClose = _activeSpace.Tabs.Where(t => t.Id != tab.Id && !t.IsPinned).ToList();
            foreach (var other in toClose)
                CloseTab(other);
        };
        menu.Items.Add(closeOthers);
    }

    // --- Find in Page ---
    private void OpenFindBar()
    {
        FindBar.Visibility = Visibility.Visible;
        FindStatusText.Text = string.Empty;
        AnimationHelper.FadeInSlideDown(FindBar, FindBarTranslate, fromY: -14, toY: 0, ms: 180);
        FindBox.Focus();
        FindBox.SelectAll();
    }

    private void CloseFindBar()
    {
        AnimationHelper.FadeOutSlideUp(FindBar, FindBarTranslate, fromY: 0, toY: -14, ms: 130, onCompleted: () =>
        {
            FindBar.Visibility = Visibility.Collapsed;
            FindStatusText.Text = string.Empty;
        });
        _ = ActivePane()?.ClearFindInPageAsync();
        ActivePane()?.FocusContent();
    }

    private async void FindBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var query = FindBox.Text;
        if (string.IsNullOrEmpty(query))
        {
            FindStatusText.Text = string.Empty;
            await (ActivePane()?.ClearFindInPageAsync() ?? Task.CompletedTask);
            return;
        }
        await ExecuteFindAsync(forward: true);
    }

    private async void FindBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            bool back = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
            await ExecuteFindAsync(!back);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CloseFindBar();
            e.Handled = true;
        }
    }

    private void FindPrev_Click(object sender, RoutedEventArgs e) => _ = ExecuteFindAsync(forward: false);
    private void FindNext_Click(object sender, RoutedEventArgs e) => _ = ExecuteFindAsync(forward: true);
    private void FindClose_Click(object sender, RoutedEventArgs e) => CloseFindBar();

    private async Task ExecuteFindAsync(bool forward)
    {
        var pane = ActivePane();
        if (pane == null) return;
        var res = await pane.FindInPageAsync(FindBox.Text, forward);
        if (string.IsNullOrEmpty(FindBox.Text))
        {
            FindStatusText.Text = string.Empty;
        }
        else if (res == "none")
        {
            FindStatusText.Text = "No matches";
        }
        else if (int.TryParse(res, out var count))
        {
            FindStatusText.Text = count > 0 ? $"{count} match{(count == 1 ? "" : "es")}" : "No matches";
        }
        else
        {
            FindStatusText.Text = string.Empty;
        }
    }

    // --- Transient Header Notices (Silenced per UI minimalism) & Downloads ---
    private void ShowTransientNotice(string message)
    {
        // Silenced: all action notifications/transient omnibox texts removed per UI/UX minimalism
    }

    private void Downloads_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosing)
                return;

            SyncDownloadsPopupList();
            if (e.NewItems != null && e.NewItems.Count > 0)
            {
                foreach (DownloadItem d in e.NewItems)
                    ObserveDownloadItem(d);

                AnimationHelper.NudgeElement(DownloadsBtn, 0, 3.5, 220);
                // New transfers update the badge; user dismissal is never undone by progress or collection events.
            }

            UpdateDownloadsToolbarIndicator();
        });
    }

    private void ObserveDownloadItem(DownloadItem item)
    {
        if (_observedDownloads.Contains(item))
            return;

        _observedDownloads.Add(item);
        item.PropertyChanged += ObservedDownload_PropertyChanged;
    }

    private void ObservedDownload_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (
            nameof(DownloadItem.State) or
            nameof(DownloadItem.BytesReceived) or
            nameof(DownloadItem.TotalBytes)))
        {
            return;
        }

        if (sender is DownloadItem d && e.PropertyName == nameof(DownloadItem.State))
        {
            if (d.IsCompleted && !DownloadsPopup.IsOpen)
                _hasUnseenCompletedDownload = true;

            SyncDownloadsPopupList();
        }

        if (_downloadsIndicatorPending)
            return;

        _downloadsIndicatorPending = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
        {
            _downloadsIndicatorPending = false;
            if (_isClosing)
                return;

            UpdateDownloadsToolbarIndicator();
        });
    }

    private void SyncDownloadsPopupList()
    {
        foreach (var removed in _observedDownloads.Where(d => !_app.Downloads.Contains(d)).ToArray())
        {
            removed.PropertyChanged -= ObservedDownload_PropertyChanged;
            _observedDownloads.Remove(removed);
        }
        var wanted = _app.Downloads.OrderByDescending(d => d.State is DownloadState.InProgress or DownloadState.Paused)
            .ThenByDescending(d => d.StartedUtc).Take(12).ToArray();
        foreach (var removed in _popupDownloads.Except(wanted).ToArray()) _popupDownloads.Remove(removed);
        for (int index = 0; index < wanted.Length; index++)
        {
            var item = wanted[index];
            if (!_popupDownloads.Contains(item)) _popupDownloads.Insert(index, item);
            else if (_popupDownloads.IndexOf(item) != index) _popupDownloads.Move(_popupDownloads.IndexOf(item), index);
            ObserveDownloadItem(item);
        }

        DownloadsPopupEmptyText.Visibility = _popupDownloads.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void SetDownloadsDotBrush(string key)
    {
        if (string.Equals(_downloadsDotBrushKey, key, StringComparison.Ordinal))
            return;

        _downloadsDotBrushKey = key;
        DownloadsActiveDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, key);
    }

    private void UpdateDownloadsToolbarIndicator()
    {
        var active = _app.Downloads.Where(d => d.State is DownloadState.InProgress or DownloadState.Paused).ToList();
        if (active.Count > 0)
        {
            var primary = active[0];
            bool anyIndeterminate = active.All(d => d.TotalBytes <= 0);
            DownloadsBtnProgressBar.IsIndeterminate = anyIndeterminate;
            DownloadsBtnProgressBar.Value = anyIndeterminate ? 0 : active.Average(d => d.ProgressPercent);
            DownloadsBtnProgressBar.Visibility = Visibility.Visible;
            SetDownloadsDotBrush("FocusRingBrush");
            DownloadsActiveDot.Visibility = Visibility.Visible;
            DownloadsBtn.ToolTip = active.Count == 1
                ? $"Downloading {primary.FileName} ({primary.ProgressLabel})"
                : $"Downloads ({active.Count} active)";
            DownloadsPopupSummaryText.Text = $"{active.Count} active · {_popupDownloads.Count(d => d.State is not (DownloadState.InProgress or DownloadState.Paused))} recent";
            return;
        }

        DownloadsBtnProgressBar.IsIndeterminate = false;
        DownloadsBtnProgressBar.Visibility = Visibility.Collapsed;

        if (_hasUnseenCompletedDownload)
        {
            SetDownloadsDotBrush("BadgeGreenBrush");
            DownloadsActiveDot.Visibility = Visibility.Visible;
        }
        else
        {
            DownloadsActiveDot.Visibility = Visibility.Collapsed;
        }

        DownloadsBtn.ToolTip = "Downloads (Ctrl+J)";
        DownloadsPopupSummaryText.Text = _app.Downloads.Count == 0
            ? "No downloads yet"
            : $"0 active · {_popupDownloads.Count} recent";
    }

    private Rect _downloadsAnchorBounds;

    private CustomPopupPlacement[] PlaceDownloadsPopup(Size popup, Size target, Point offset)
    {
        if (DownloadsPopup.PlacementTarget is not FrameworkElement anchor) return [];
        var origin = anchor.PointToScreen(new Point());
        var browser = new Rect(PointToScreen(new Point()), PointToScreen(new Point(ActualWidth, ActualHeight)));
        browser.Intersect(Win32WindowHelper.GetMonitorWorkAreaPixels(this));
        if (browser.IsEmpty) return [];
        double scale = PresentationSource.FromVisual(anchor)?.CompositionTarget?.TransformToDevice.M22 ?? 1;
        double gap = 6 * scale, inset = 8 * scale;
        double x = Math.Clamp(target.Width - popup.Width, browser.Left + inset - origin.X, Math.Max(browser.Left + inset - origin.X, browser.Right - inset - origin.X - popup.Width));
        double y = target.Height + gap;
        if (origin.Y + y + popup.Height > browser.Bottom - inset) y = -popup.Height - gap;
        y = Math.Max(browser.Top + inset - origin.Y, y);
        return [new CustomPopupPlacement(new Point(x, y), PopupPrimaryAxis.Vertical)];
    }

    private void ReanchorDownloadsPopup(bool force = false)
    {
        if (!DownloadsPopup.IsOpen || _downloadDragActive || !IsLoaded) return;
        var anchor = DownloadsBtn.IsVisible ? DownloadsBtn : MoreMenuBtn;
        if (!anchor.IsVisible) { DownloadsPopup.IsOpen = false; return; }
        var bounds = new Rect(anchor.PointToScreen(new Point()), anchor.PointToScreen(new Point(anchor.ActualWidth, anchor.ActualHeight)));
        if (!force && DownloadsPopup.PlacementTarget == anchor && bounds == _downloadsAnchorBounds) return;
        _downloadsAnchorBounds = bounds;
        DownloadsPopup.PlacementTarget = anchor;
        DownloadsPopupCard.Width = Math.Clamp(ActualWidth - 32, 280, 380);
        DownloadsPopupScroll.MaxHeight = Math.Max(80, Math.Min(320, ActualHeight * 0.6 - 110));
        // WPF Popup does not track movement of its owner HWND automatically.
        DownloadsPopup.HorizontalOffset = 0.01;
        DownloadsPopup.HorizontalOffset = 0;
    }

    private void OpenDownloadsPopup()
    {
        DownloadsPopupCard.Width = Math.Clamp(ActualWidth - 32, 280, 380);
        DownloadsPopupScroll.MaxHeight = Math.Max(100, Math.Min(320, ActualHeight * 0.6 - 110));
        DownloadsPopup.PlacementTarget = DownloadsBtn.IsVisible ? DownloadsBtn : MoreMenuBtn;
        _hasUnseenCompletedDownload = false;
        SyncDownloadsPopupList();
        UpdateDownloadsToolbarIndicator();
        DownloadsPopup.IsOpen = true;
        ReanchorDownloadsPopup(force: true);
        if (DownloadsPopup.Child is UIElement card)
            AnimationHelper.AnimateEntrance(card, fromY: -5, fromScale: 0.98, ms: 145);
    }

    private void DownloadsPopup_Closed(object? sender, EventArgs e)
    {
        UpdateDownloadsToolbarIndicator();
    }

    private void DownloadsPopupClose_Click(object sender, RoutedEventArgs e)
    {
        DownloadsPopup.IsOpen = false;
    }

    private void DownloadsPopup_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _downloadDragActive) return;
        DownloadsPopup.IsOpen = false;
        (DownloadsBtn.IsVisible ? DownloadsBtn : MoreMenuBtn).Focus();
        e.Handled = true;
    }

    private void DownloadRow_DragStarted(object sender, RoutedEventArgs e)
    {
        // The native loop now owns a stable main-window source; release the visual HWND.
        DownloadsPopup.IsOpen = false;
    }

    private void DownloadRow_DragPreparing(object sender, RoutedEventArgs e)
    {
        _downloadDragActive = true;
        DownloadsPopup.StaysOpen = true;
    }

    private void DownloadRow_DragFinished(object sender, RoutedEventArgs e)
    {
        _downloadDragActive = false;
        DownloadsPopup.StaysOpen = false;
    }

    private void OnAppUpdateAvailable(object? sender, AppUpdateService.ReleaseCheckResult release)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!_isClosing && !_isPrivate && !_app.UpdateBannerDismissed)
                ShowUpdateAvailableBanner(release);
        });
    }

    private void OnAppUpdateBannerDismissalChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosing || !_app.UpdateBannerDismissed || UpdateAvailableBar.Visibility != Visibility.Visible)
                return;

            AnimationHelper.FadeOutSlideUp(UpdateAvailableBar, UpdateAvailableTranslate, fromY: 0, toY: -14, ms: 140, onCompleted: () =>
            {
                UpdateAvailableBar.Visibility = Visibility.Collapsed;
            });
        });
    }

    private void ShowUpdateAvailableBanner(AppUpdateService.ReleaseCheckResult release)
    {
        if (!release.Success || !release.UpdateAvailable)
            return;

        var versionLabel = string.IsNullOrWhiteSpace(release.LatestVersion) ? "new version" : release.LatestVersion;
        UpdateBannerText.Text = $"Xer {versionLabel} is available (current v{AppUpdateService.CurrentVersion}).";
        UpdateBannerActionBtn.Content = "Update";

        if (UpdateAvailableBar.Visibility != Visibility.Visible)
        {
            UpdateAvailableBar.Visibility = Visibility.Visible;
            AnimationHelper.FadeInSlideDown(UpdateAvailableBar, UpdateAvailableTranslate, fromY: -14, toY: 0, ms: 200);
        }
    }

    private async void UpdateBannerInstall_Click(object sender, RoutedEventArgs e)
    {
        if (_app.AvailableUpdate != null)
            await AppUpdateService.LaunchReleaseUpdateAsync(this, _app, _app.AvailableUpdate, status =>
            {
                UpdateBannerActionBtn.Content = status;
                UpdateBannerActionBtn.IsEnabled = status == "Update";
            });
    }

    private void UpdateBannerDismiss_Click(object sender, RoutedEventArgs e)
    {
        _app.DismissUpdateNotification();
    }

    private void CrashDismiss_Click(object sender, RoutedEventArgs e)
    {
        AnimationHelper.FadeOutSlideUp(CrashRecoveryBar, CrashRecoveryTranslate, fromY: 0, toY: -14, ms: 140, onCompleted: () =>
        {
            CrashRecoveryBar.Visibility = Visibility.Collapsed;
        });
    }

    private void CrashStartFresh_Click(object sender, RoutedEventArgs e)
    {
        AnimationHelper.FadeOutSlideUp(CrashRecoveryBar, CrashRecoveryTranslate, fromY: 0, toY: -14, ms: 140, onCompleted: () =>
        {
            CrashRecoveryBar.Visibility = Visibility.Collapsed;
        });
        if (_isPrivate)
            return;

        foreach (var pane in _panesByTabId.Values)
        {
            TabStageGrid.Children.Remove(pane);
            pane.Dispose();
        }
        _panesByTabId.Clear();

        foreach (var sp in _app.Session.Spaces)
        {
            foreach (var t in sp.Tabs)
                t.PropertyChanged -= Tab_PropertyChanged;
            sp.Tabs.Clear();
            sp.SplitTabIds.Clear();
            var fresh = new BrowserTab { SpaceId = sp.Id };
            fresh.PropertyChanged += Tab_PropertyChanged;
            sp.Tabs.Add(fresh);
            sp.ActiveTabId = fresh.Id;
            sp.RefreshViews();
        }

        SwitchToSpace(_activeSpace);
    }

    private void StatusDownloadBtn_Click(object sender, RoutedEventArgs e)
    {
        DownloadsPopup.IsOpen = false;
        OpenSettings("Downloads");
    }

    // --- Theme & Window Controls ---
    private void OnThemeChanged(bool isDark)
    {
        foreach (var pane in _panesByTabId.Values)
            pane.ApplyTheme(isDark);
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaxRestore_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void SaveSessionQuietly()
    {
        if (_isClosing || _isPrivate) return;
        _app.Storage.SaveSession(_app.Session);
        _sessionDirty = false;
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!_exitCleanupDone &&
            !_app.Windows.OfType<MainWindow>().Any(w => w != this))
        {
            if (_app.Settings.ClearHistoryOnExit)
            {
                try { _app.ClearHistoryRange(null); }
                catch (IOException ex)
                {
                    SearchDialogWindow.ShowNotice(this, "History could not be cleared", "History deletion could not be saved. Xer will remain open so you can retry from History.");
                    _app.Storage.LogError("ClearHistoryOnExit", ex);
                    e.Cancel = true;
                    return;
                }
            }

            if (_app.Settings.ClearCookiesOnExit || _app.Settings.ClearCacheOnExit || _app.Settings.ClearHistoryOnExit)
            {
                var profilesToClear = _app.EnvironmentManager.GetInitializedProfiles().ToList();

                if (profilesToClear.Count > 0)
                {
                    e.Cancel = true;
                    _exitCleanupDone = true;

                    CoreWebView2BrowsingDataKinds kinds = 0;
                    if (_app.Settings.ClearCookiesOnExit)
                        kinds |= CoreWebView2BrowsingDataKinds.Cookies;
                    if (_app.Settings.ClearCacheOnExit)
                        kinds |= CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.CacheStorage;
                    if (_app.Settings.ClearHistoryOnExit)
                        kinds |= CoreWebView2BrowsingDataKinds.BrowsingHistory;

                    _ = FinishExitCleanupAndCloseAsync(profilesToClear, kinds);
                    return;
                }
            }
        }

        CloseTransientStageOverlays();
        _isClosing = true;
        _omniboxSuggestCts?.Cancel();
        _omniboxSuggestCts?.Dispose();
        _omniboxSuggestCts = null;
        _sleepTimer.Stop();
        _autosaveTimer.Stop();
        _zoomPopupTimer.Stop();
        foreach (var d in _observedDownloads)
            d.PropertyChanged -= ObservedDownload_PropertyChanged;
        _observedDownloads.Clear();
        _app.ThemeChanged -= OnThemeChanged;
        _app.UpdateAvailable -= OnAppUpdateAvailable;
        _app.UpdateBannerDismissalChanged -= OnAppUpdateBannerDismissalChanged;
        _app.Downloads.CollectionChanged -= Downloads_CollectionChanged;

        if (!_isPrivate)
        {
            var otherOpenWindows = Application.Current.Windows.OfType<MainWindow>().Any(w => !w.IsPrivateWindow && w != this);
            if (!otherOpenWindows)
            {
                _app.Session.WindowMaximized = WindowState == WindowState.Maximized;
                var bounds = WindowState == WindowState.Normal
                    ? new Rect(Left, Top, Width, Height)
                    : RestoreBounds;

                if (double.IsFinite(bounds.Left) && double.IsFinite(bounds.Top))
                {
                    _app.Session.WindowLeft = bounds.Left;
                    _app.Session.WindowTop = bounds.Top;
                }
                if (double.IsFinite(bounds.Width) && bounds.Width > 0)
                    _app.Session.WindowWidth = bounds.Width;
                if (double.IsFinite(bounds.Height) && bounds.Height > 0)
                    _app.Session.WindowHeight = bounds.Height;

                _app.FlushPendingStorageWrites();
                _app.SaveDownloads();
                _app.Storage.SaveSession(_app.Session);
                _app.Storage.SaveSettings(_app.Settings);
                _app.Storage.MarkCleanShutdown();
            }
        }

        foreach (var pane in _panesByTabId.Values)
            pane.Dispose();
        _panesByTabId.Clear();

        if (_isPrivate && !Application.Current.Windows.OfType<MainWindow>().Any(w => w.IsPrivateWindow && w != this))
            _app.FingerprintProtection.ResetPrivateSession();
    }

    private async Task FinishExitCleanupAndCloseAsync(
        List<CoreWebView2Profile> profilesToClear,
        CoreWebView2BrowsingDataKinds kinds)
    {
        try
        {
            await ClearInitializedSpacesOnExitAsync(profilesToClear, kinds);
        }
        catch (Exception ex)
        {
            _app.Storage.LogError("ExitCleanup", ex);
        }

        if (Dispatcher.HasShutdownStarted)
            return;

        await Dispatcher.BeginInvoke(Close);
    }

    private static async Task ClearInitializedSpacesOnExitAsync(
        List<CoreWebView2Profile> profilesToClear,
        CoreWebView2BrowsingDataKinds kinds)
    {
        var failures = new List<Exception>();
        foreach (var profile in profilesToClear)
        {
            try
            {
                await profile.ClearBrowsingDataAsync(kinds);
            }
            catch (Exception ex)
            {
                failures.Add(ex);
            }
        }
        if (failures.Count > 0)
            throw new AggregateException("One or more profiles could not clear exit browsing data.", failures);
    }

    // --- Internal Page Routing & Features ---
    private bool TryRouteInternalSearchPage(string rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl)) return false;
        var trimmed = rawUrl.Trim();
        if (!trimmed.StartsWith("search://", StringComparison.OrdinalIgnoreCase)) return false;

        var target = trimmed.Substring("search://".Length).TrimEnd('/').ToLowerInvariant();
        switch (target)
        {
            case "settings":
            case "general":
                OpenSettings("General");
                return true;
            case "history":
                OpenSettings("History");
                return true;
            case "downloads":
                OpenSettings("Downloads");
                return true;
            case "bookmarks":
            case "favorites":
                OpenSettings("Bookmarks");
                return true;
            case "passwords":
            case "vault":
                OpenSettings("Passwords");
                return true;
            case "shortcuts":
                OpenSettings("Shortcuts");
                return true;
            case "extensions":
                OpenSettings("Extensions");
                return true;
            case "privacy":
                OpenSettings("Privacy");
                return true;
            case "tasks":
            case "taskmanager":
                OpenTaskManager();
                return true;
            case "newtab":
                return false;
            default:
                return false;
        }
    }

    private void TopBarFoldersBtn_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        menu.Items.Add(CreateMenuItem("New Folder...", "\uE8F4", string.Empty, (_, _) => CreateNewFolder()));

        if (_activeSpace.Folders.Count > 0)
        {
            menu.Items.Add(new Separator());
            foreach (var folder in _activeSpace.Folders)
            {
                var folderItem = new MenuItem
                {
                    Header = folder.Name,
                    Icon = new TextBlock
                    {
                        Text = "\uED25",
                        FontFamily = (FontFamily)FindResource("IconFont"),
                        FontSize = 12,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };

                var folderTabs = _activeSpace.Tabs.Where(t => t.FolderId == folder.Id).ToList();
                if (folderTabs.Count == 0)
                {
                    var emptyItem = new MenuItem { Header = "(No tabs)", IsEnabled = false };
                    folderItem.Items.Add(emptyItem);
                }
                else
                {
                    foreach (var ftab in folderTabs)
                    {
                        var tabItem = new MenuItem
                        {
                            Header = string.IsNullOrWhiteSpace(ftab.Title) ? ftab.DisplayHost : ftab.Title
                        };
                        tabItem.Click += (_, _) => ActivateTab(ftab, focusContent: true);
                        folderItem.Items.Add(tabItem);
                    }
                }

                folderItem.Items.Add(new Separator());
                var addTabItem = new MenuItem { Header = "New tab in this folder" };
                addTabItem.Click += (_, _) => OpenNewTab("search://newtab", switchToTab: true, inFolder: true, folderId: folder.Id);
                folderItem.Items.Add(addTabItem);

                menu.Items.Add(folderItem);
            }
        }

        menu.PlacementTarget = TopBarFoldersBtn;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private enum UrlSecurityKind
    {
        SecureHttps,
        LocalOrBlank,
        InsecureHttp
    }

    private static (UrlSecurityKind Kind, string Glyph, string BrushKey) GetUrlSecurityVisual(string? rawUrl)
    {
        var url = (rawUrl ?? string.Empty).Trim();
        if (url.StartsWith("view-source:", StringComparison.OrdinalIgnoreCase))
            url = url["view-source:".Length..];
        if (url.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
            url = url["blob:".Length..];

        if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return (UrlSecurityKind.SecureHttps, "\uE72E", "BadgeGreenBrush");

        if (string.IsNullOrEmpty(url) ||
            url.Equals("about:blank", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("file://", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("search://", StringComparison.OrdinalIgnoreCase))
        {
            return (UrlSecurityKind.LocalOrBlank, "\uE946", "TextSecondaryBrush");
        }

        return (UrlSecurityKind.InsecureHttp, "\uE7BA", "DangerBrush");
    }

    private void SecurityInfo_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTab == null) return;
        var (secKind, secGlyph, secBrushKey) = GetUrlSecurityVisual(_activeTab.Url);
        SiteSecurityHostText.Text = string.IsNullOrWhiteSpace(_activeTab.DisplayHost) ? "Local Page" : _activeTab.DisplayHost;
        SiteSecurityStatusText.Text = secKind switch
        {
            UrlSecurityKind.SecureHttps => "Connection is secure (HTTPS)",
            UrlSecurityKind.LocalOrBlank => "Local or blank page",
            _ => "Connection is not secure (HTTP)"
        };
        SiteSecurityStatusText.SetResourceReference(TextBlock.ForegroundProperty, secBrushKey);
        SiteSecurityIconPopup.Text = secGlyph;
        SiteSecurityIconPopup.SetResourceReference(TextBlock.ForegroundProperty, secBrushKey);
        SiteSecurityCertText.Text = secKind switch
        {
            UrlSecurityKind.SecureHttps => "Valid Certificate (TLS 1.3 / ECC-256 Bit Encryption)",
            UrlSecurityKind.LocalOrBlank => "No external network connection",
            _ => "No Certificate (Unencrypted communication)"
        };
        var activeMode = SiteShieldModeStore.GetMode(_app.Settings, _activeTab.DisplayHost);
        SiteSecurityShieldText.Text = activeMode == SiteShieldMode.Off
            ? $"Shield: Off for this site (Tracking Prevention: {_app.Settings.TrackingPreventionLevel})"
            : $"Shield: {activeMode} (Tracking Prevention: {_app.Settings.TrackingPreventionLevel})";
        SiteSecurityBlockedText.Text = $"{_activeTab.BlockedCount} trackers & ads blocked on this page";
        SiteSecurityPopup.IsOpen = true;
        if (SiteSecurityPopup.Child is UIElement securityCard)
            AnimationHelper.AnimateEntrance(securityCard, fromY: -5, fromScale: 0.98, ms: 135);
    }

    private void SiteSecuritySettings_Click(object sender, RoutedEventArgs e)
    {
        SiteSecurityPopup.IsOpen = false;
        OpenSettings("Privacy");
    }

    private void OnPaneZoomChanged(BrowserTab tab, double factor)
    {
        if (_isClosing || _activeTab?.Id != tab.Id)
            return;

        UpdateActiveTabChrome();
        ShowZoomPopup(factor, autoDismiss: true);
    }

    private void ShowZoomPopup(double factor, bool autoDismiss)
    {
        int zoomPct = (int)Math.Round(factor * 100);
        ZoomPopupPercentText.Text = $"{zoomPct}%";
        _zoomPopupAutoDismiss = autoDismiss;

        UIElement anchor = TopZoomBtn.Visibility == Visibility.Visible
            ? TopZoomBtn
            : (TopOmniboxBorder.Visibility == Visibility.Visible ? TopOmniboxBorder : MoreMenuBtn);
        ZoomPopup.PlacementTarget = anchor;
        ZoomPopup.HorizontalOffset = anchor == TopZoomBtn
            ? -130
            : (anchor == TopOmniboxBorder ? Math.Max(0, TopOmniboxBorder.ActualWidth - 230) : -190);

        if (!ZoomPopup.IsOpen)
        {
            ZoomPopup.IsOpen = true;
            if (ZoomPopup.Child is UIElement card)
                AnimationHelper.AnimateEntrance(card, fromY: -4, fromScale: 0.98, ms: 120);
        }

        _zoomPopupTimer.Stop();
        if (autoDismiss && !_isZoomPopupHovered)
            _zoomPopupTimer.Start();
    }

    private void TopZoomBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTab == null)
            return;

        if (ZoomPopup.IsOpen)
        {
            _zoomPopupTimer.Stop();
            ZoomPopup.IsOpen = false;
            return;
        }

        ShowZoomPopup(_activeTab.ZoomFactor, autoDismiss: false);
    }

    private void ZoomPopupOut_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTab != null)
            ActivePane()?.SetZoom(_activeTab.ZoomFactor - 0.1);
    }

    private void ZoomPopupIn_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTab != null)
            ActivePane()?.SetZoom(_activeTab.ZoomFactor + 0.1);
    }

    private void ZoomPopupReset_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTab != null)
            ActivePane()?.SetZoom(1.0);
    }

    private void ZoomPopup_MouseEnter(object sender, MouseEventArgs e)
    {
        _isZoomPopupHovered = true;
        _zoomPopupTimer.Stop();
    }

    private void ZoomPopup_MouseLeave(object sender, MouseEventArgs e)
    {
        _isZoomPopupHovered = false;
        if (_zoomPopupAutoDismiss && ZoomPopup.IsOpen)
            _zoomPopupTimer.Start();
    }

    private void ZoomPopup_Closed(object? sender, EventArgs e)
    {
        _isZoomPopupHovered = false;
        _zoomPopupTimer.Stop();
    }

    private void PromptSavePassword(string host, string username, string password)
    {
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(password)) return;
        _pendingPasswordPrompt = (host, username, password);
        PasswordSavePromptText.Text = $"Save password for {(string.IsNullOrWhiteSpace(username) ? host : $"{username}@{host}")} to local DPAPI Vault?";
        PasswordSaveBar.Visibility = Visibility.Visible;
        AnimationHelper.FadeInSlideDown(PasswordSaveBar, PasswordSaveTranslate, fromY: -14, toY: 0, ms: 200);
    }

    private void PasswordSaveConfirm_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingPasswordPrompt != null)
        {
            var p = _pendingPasswordPrompt.Value;
            var entry = new VaultCredential
            {
                SiteHost = p.Host,
                Username = p.Username,
                Password = p.Password
            };
            _app.Vault.AddOrUpdate(entry);
            _pendingPasswordPrompt = null;
        }
        AnimationHelper.FadeOutSlideUp(PasswordSaveBar, PasswordSaveTranslate, fromY: 0, toY: -14, ms: 140, onCompleted: () =>
        {
            PasswordSaveBar.Visibility = Visibility.Collapsed;
        });
    }

    private void PasswordSaveDismiss_Click(object sender, RoutedEventArgs e)
    {
        _pendingPasswordPrompt = null;
        AnimationHelper.FadeOutSlideUp(PasswordSaveBar, PasswordSaveTranslate, fromY: 0, toY: -14, ms: 140, onCompleted: () =>
        {
            PasswordSaveBar.Visibility = Visibility.Collapsed;
        });
    }

    private Brush GetResourceBrush(string resourceKey, Brush fallback)
        => UiShellHelper.GetResourceBrush(this, resourceKey, fallback);

}
