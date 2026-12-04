using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using SearchBrowser.Models;
using SearchBrowser.Services;
using Xer.Mobile.Controls;
using Xer.Mobile.Services;

namespace Xer.Mobile;

public sealed record MobileOmniboxSuggestion(
    string Title,
    string Subtitle,
    string TargetUrl,
    string Badge,
    XerIconKind IconKind);

public partial class MainPage : ContentPage
{
    internal const string PrefShowNewTabBookmarks = "xer.mobile.show_newtab_bookmarks";
    internal const string PrefGreetingName = "xer.mobile.greeting_name";

    private readonly MobileBrowserState _state;
    private readonly ObservableCollection<MobileOmniboxSuggestion> _suggestions = [];
    private IDispatcherTimer? _clockTimer;
    private BrowserTab? _observedTab;
    private CancellationTokenSource? _suggestCts;
    private bool _isEditingOmnibox;
    private bool _zapperActive;
    private int _refreshPending;
    private int _toastSeq;
    private bool _openingTabs;
    private bool _initializing;
    private bool _pageVisible;

    public MainPage(MobileBrowserState state)
    {
        InitializeComponent();
        _state = state;

        SuggestionsList.ItemsSource = _suggestions;
        StartBookmarksList.ItemsSource = _state.Bookmarks;
        WebViewport.StatusToast += (_, msg) => ShowToast(msg);

        _state.SessionLayoutChanged += OnSessionLayoutChanged;
        _state.PropertyChanged += OnStatePropertyChanged;
        _state.KeyboardDismissRequested += () =>
        {
            _suggestCts?.Cancel();
            SuggestionsOverlay.IsVisible = false;
            _isEditingOmnibox = false;
            MobileKeyboard.Dismiss(OmniboxEntry);
        };
        _state.HistoryChanged += () =>
        {
            if (_isEditingOmnibox) BuildLocalSuggestions(OmniboxEntry.Text ?? "");
            else _suggestions.Clear();
            SuggestionsOverlay.IsVisible = _isEditingOmnibox && _suggestions.Count > 0;
            if (_state.HistoryError != null) ShowToast(_state.HistoryError);
        };

        SizeChanged += (_, _) => UpdateResponsiveChrome();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _pageVisible = true;
        await InitializeBrowserAsync();
    }

    private async void StartupRetry_Clicked(object? sender, EventArgs e) => await InitializeBrowserAsync();

    private async Task InitializeBrowserAsync()
    {
        if (_initializing) return;
        _initializing = true;
        TopToolbarGrid.IsEnabled = false;
        BottomToolbar.IsEnabled = false;
        StartupErrorPanel.IsEnabled = false;
        try
        {
            do
            {
                try
                {
                    await _state.InitializeAsync();
                    if (_state.HistoryError != null) ShowToast(_state.HistoryError);
                    WebViewport.State = _state;
                    if (_pageVisible) StartClockTimer();
                    RefreshUiFromState();
                    StartupErrorPanel.IsVisible = false;
                    TopToolbarGrid.IsEnabled = true;
                    BottomToolbar.IsEnabled = true;
                    return;
                }
                catch
                {
                    StartupErrorPanel.IsVisible = true;
                    if (!_pageVisible || !await ModalHost.ShowConfirmAsync("Unable to start Xer", "Browser initialization did not finish. Try loading your browser data again.", "Retry", "Not now")) return;
                }
            } while (_pageVisible);
        }
        finally
        {
            StartupErrorPanel.IsEnabled = true;
            _initializing = false;
        }
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _pageVisible = false;
        _suggestCts?.Cancel();
        _clockTimer?.Stop();
    }

    protected override bool OnBackButtonPressed()
    {
        if (ModalHost.DismissIfOpen())
            return true;
        if (MenuSheetOverlay.IsVisible)
        {
            MenuSheetOverlay.IsVisible = false;
            return true;
        }
        if (ShieldSheetOverlay.IsVisible)
        {
            ShieldSheetOverlay.IsVisible = false;
            return true;
        }
        if (SuggestionsOverlay.IsVisible)
        {
            SuggestionsOverlay.IsVisible = false;
            OmniboxEntry.Unfocus();
            return true;
        }
        if (_state.ActiveTab.CanGoBack)
        {
            _state.RequestGoBack();
            return true;
        }
        return base.OnBackButtonPressed();
    }

    private void StartClockTimer()
    {
        if (_clockTimer == null)
        {
            _clockTimer = Dispatcher.CreateTimer();
            _clockTimer.Interval = TimeSpan.FromSeconds(10);
            _clockTimer.Tick += (_, _) => UpdateClockAndGreeting();
        }
        UpdateClockAndGreeting();
        if (!_clockTimer.IsRunning)
            _clockTimer.Start();
    }

    private void UpdateClockAndGreeting()
    {
        var now = DateTime.Now;
        NewTabClockLabel.Text = now.ToString("h:mm tt", CultureInfo.InvariantCulture).ToLowerInvariant();

        var greeting = now.Hour switch
        {
            < 12 => "Good morning",
            < 17 => "Good afternoon",
            _ => "Good evening"
        };

        var customName = Preferences.Default.Get(PrefGreetingName, string.Empty).Trim();
        NewTabGreetingLabel.Text = string.IsNullOrEmpty(customName)
            ? greeting
            : $"{greeting}, {customName}";
    }

    private void OnStatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MobileBrowserState.StatusMessage)
            or nameof(MobileBrowserState.Session)
            or nameof(MobileBrowserState.ActiveTab)
            or nameof(MobileBrowserState.AvailableUpdate)
            or nameof(MobileBrowserState.UpdateBannerDismissed))
            ScheduleRefreshUiFromState();
    }

    private void OnSessionLayoutChanged() => ScheduleRefreshUiFromState();

    private void OnActiveTabPropertyChanged(object? sender, PropertyChangedEventArgs e) => ScheduleRefreshUiFromState();

    private void ScheduleRefreshUiFromState()
    {
        if (Interlocked.Exchange(ref _refreshPending, 1) != 0)
            return;

        MainThread.BeginInvokeOnMainThread(() =>
        {
            Interlocked.Exchange(ref _refreshPending, 0);
            RefreshUiFromState();
        });
    }

    private void RefreshUiFromState()
    {
        var tab = _state.ActiveTab;
        if (!ReferenceEquals(_observedTab, tab))
        {
            if (_observedTab != null)
                _observedTab.PropertyChanged -= OnActiveTabPropertyChanged;
            _observedTab = tab;
            _observedTab.PropertyChanged += OnActiveTabPropertyChanged;
        }

        bool isNewTab = tab.Url.Equals("search://newtab", StringComparison.OrdinalIgnoreCase);
        bool isPrivate = _state.IsTabPrivate(tab.Id);

        NewTabOverlay.IsVisible = isNewTab;
        NewTabClockContainer.IsVisible = isNewTab && _state.Settings.ShowNewTabClock;
        NewTabPrivateNotice.IsVisible = isNewTab && isPrivate;
        OptionalNewTabBookmarksSection.IsVisible = isNewTab &&
                                                   Preferences.Default.Get(PrefShowNewTabBookmarks, false) &&
                                                   _state.Bookmarks.Count > 0;
        if (isNewTab)
            UpdateClockAndGreeting();

        RefreshUpdatePill(isNewTab, isPrivate);

        var engineDisplay = SearchEngineService.GetDisplayName(_state.Settings.SearchEngine);
        OmniboxEntry.Placeholder = $"Search {engineDisplay} or type a URL";

        if (!_isEditingOmnibox)
            OmniboxEntry.Text = isNewTab ? string.Empty : tab.Url;

        UpdateOmniboxIcons(tab, isNewTab);

        // Shield button & live counter
        bool hasBlocked = tab.BlockedCount > 0;
        ShieldCountLabel.IsVisible = hasBlocked;
        ShieldCountLabel.Text = tab.BlockedCount.ToString();
        ShieldButtonIcon.Kind = hasBlocked ? XerIconKind.ShieldCheck : XerIconKind.Shield;
        ShieldButtonIcon.TintColor = null;
        if (hasBlocked)
            ShieldButtonIcon.TintColor = XerThemeManager.GetColor("BadgeGreenColor", "#4ADE80");

        // Count the active mode across Spaces, matching the overview segments.
        int tabCount = _state.AllTabs.Count(t => _state.IsTabPrivate(t.Id) == isPrivate);
        TabCountLabel.Text = tabCount.ToString(CultureInfo.InvariantCulture);
        SemanticProperties.SetDescription(TabCountButton, $"Open tabs, {tabCount} {(isPrivate ? "private" : "normal")} tabs");
        LoadingIndicator.IsVisible = tab.IsLoading;

        BackButton.IsEnabled = !isNewTab && tab.CanGoBack;
        ForwardButton.IsEnabled = !isNewTab && tab.CanGoForward;

        bool isBookmarked = !isNewTab && _state.IsBookmarked(tab.Url);
        BookmarkButton.IconKind = isBookmarked ? XerIconKind.StarFilled : XerIconKind.Star;
        BookmarkButton.IconTintColor = isBookmarked
            ? XerThemeManager.GetColor("WarningColor", "#FBBF24")
            : null;

        UpdateResponsiveChrome();

        if (ShieldSheetOverlay.IsVisible)
            RefreshShieldSheet(tab);
    }

    private void RefreshUpdatePill(bool isNewTab, bool isPrivate)
    {
        var rel = _state.AvailableUpdate;
        bool show = isNewTab &&
                    !isPrivate &&
                    !_state.UpdateBannerDismissed &&
                    rel is { Success: true, UpdateAvailable: true };

        UpdatePillBorder.IsVisible = show;
        if (!show || rel == null)
            return;

        var versionLabel = string.IsNullOrWhiteSpace(rel.LatestVersion) ? "new release" : rel.LatestVersion;
        UpdatePillText.Text = $"Xer {versionLabel} available (v{AppVersionInfo.CurrentVersion})";
        UpdatePillActionBtn.Text = "Update";
    }

    private async void UpdatePillAction_Click(object? sender, EventArgs e)
    {
        var updates = new SettingsPage(_state, "Updates");
        await Navigation.PushAsync(updates);
        await updates.StartUpdateAsync();
    }

    private void UpdatePillDismiss_Click(object? sender, EventArgs e)
    {
        _state.DismissUpdateNotification();
        UpdatePillBorder.IsVisible = false;
    }

    private void UpdateOmniboxIcons(BrowserTab tab, bool isNewTab)
    {
        if (isNewTab)
        {
            OmniboxLeadingIcon.Kind = XerIconKind.Search;
            OmniboxLeadingIcon.TintColor = XerThemeManager.GetColor("TextMutedColor", "#8A8A8A");
        }
        else if (tab.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            OmniboxLeadingIcon.Kind = XerIconKind.Lock;
            OmniboxLeadingIcon.TintColor = XerThemeManager.GetColor("BadgeGreenColor", "#4ADE80");
        }
        else
        {
            OmniboxLeadingIcon.Kind = XerIconKind.Unlock;
            OmniboxLeadingIcon.TintColor = XerThemeManager.GetColor("WarningColor", "#FBBF24");
        }

        if (_isEditingOmnibox)
        {
            bool hasText = !string.IsNullOrEmpty(OmniboxEntry.Text);
            OmniboxTrailingBtn.IsVisible = hasText;
            OmniboxTrailingIcon.Kind = XerIconKind.Close;
            SemanticProperties.SetDescription(OmniboxTrailingBtn, "Clear address");
        }
        else if (!isNewTab)
        {
            OmniboxTrailingBtn.IsVisible = true;
            OmniboxTrailingIcon.Kind = tab.IsLoading ? XerIconKind.Close : XerIconKind.Refresh;
            SemanticProperties.SetDescription(OmniboxTrailingBtn, tab.IsLoading ? "Stop loading" : "Reload page");
        }
        else
        {
            OmniboxTrailingBtn.IsVisible = false;
        }
    }

    private void UpdateResponsiveChrome()
    {
        var tab = _state.ActiveTab;
        bool isNewTab = tab.Url.Equals("search://newtab", StringComparison.OrdinalIgnoreCase);
        // Keep bookmark button in top chrome on webpages when width >= 350dp; at 320dp it lives cleanly in Overflow Menu.
        BookmarkButton.IsVisible = !isNewTab && (Width <= 0 || Width >= 350);
    }

    private void RefreshShieldSheet(BrowserTab tab)
    {
        var host = tab.DisplayHost;
        var mode = SiteShieldModeStore.GetMode(_state.Settings, host);
        ShieldHostLabel.Text = string.IsNullOrWhiteSpace(host) || tab.Url.Equals("search://newtab", StringComparison.OrdinalIgnoreCase)
            ? "New Tab"
            : host;
        ShieldStatsLabel.Text = $"{tab.AdsBlockedCount} ads Â· {tab.TrackersBlockedCount} trackers";

        SetModeButtonStyle(ModeStandardBtn, mode == SiteShieldMode.Standard);
        SetModeButtonStyle(ModeAggressiveBtn, mode == SiteShieldMode.Aggressive);
        SetModeButtonStyle(ModeCompatBtn, mode == SiteShieldMode.Compatible);
        SetModeButtonStyle(ModeOffBtn, mode == SiteShieldMode.Off);
    }

    private static void SetModeButtonStyle(Button btn, bool active)
    {
        btn.SetDynamicResource(Button.BackgroundColorProperty, active ? "PrimaryActionBgColor" : "BgElevatedColor");
        btn.SetDynamicResource(Button.TextColorProperty, active ? "PrimaryActionTextColor" : "TextPrimaryColor");
        btn.SetDynamicResource(Button.BorderColorProperty, active ? "PrimaryActionBgColor" : "BorderHairlineColor");
        btn.FontAttributes = active ? FontAttributes.Bold : FontAttributes.None;
    }

    private void OmniboxEntry_Focused(object? sender, FocusEventArgs e)
    {
        _isEditingOmnibox = true;
        OmniboxBorder.SetDynamicResource(Border.StrokeProperty, "OmniboxFocusBorderColor");
        OmniboxBorder.SetDynamicResource(BackgroundColorProperty, "BgOmniboxFocusColor");

        var tab = _state.ActiveTab;
        bool isNewTab = tab.Url.Equals("search://newtab", StringComparison.OrdinalIgnoreCase);
        if (!isNewTab && !string.IsNullOrEmpty(OmniboxEntry.Text))
        {
            OmniboxEntry.CursorPosition = 0;
            OmniboxEntry.SelectionLength = OmniboxEntry.Text.Length;
        }
        UpdateOmniboxIcons(tab, isNewTab);
    }

    private void OmniboxEntry_Unfocused(object? sender, FocusEventArgs e)
    {
        _isEditingOmnibox = false;
        _suggestCts?.Cancel();
        SuggestionsOverlay.IsVisible = false;
        OmniboxBorder.SetDynamicResource(Border.StrokeProperty, "OmniboxBorderColor");
        OmniboxBorder.SetDynamicResource(BackgroundColorProperty, "BgOmniboxColor");
        RefreshUiFromState();
    }

    private void OmniboxLeadingIcon_Tapped(object? sender, EventArgs e)
    {
        if (!_state.ActiveTab.IsNewTabPage)
            ShieldButton_Clicked(sender, e);
        else
            OmniboxEntry.Focus();
    }

    private void OmniboxTrailingBtn_Tapped(object? sender, EventArgs e)
    {
        if (_isEditingOmnibox)
        {
            OmniboxEntry.Text = string.Empty;
            _suggestions.Clear();
            SuggestionsOverlay.IsVisible = false;
            UpdateOmniboxIcons(_state.ActiveTab, _state.ActiveTab.IsNewTabPage);
            return;
        }

        if (_state.ActiveTab.IsLoading)
            _state.RequestStop();
        else
            _state.RequestReload();
    }

    private async void OmniboxEntry_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (!_isEditingOmnibox)
            return;

        UpdateOmniboxIcons(_state.ActiveTab, _state.ActiveTab.IsNewTabPage);

        var query = e.NewTextValue?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(query))
        {
            SuggestionsOverlay.IsVisible = false;
            _suggestions.Clear();
            return;
        }

        _suggestCts?.Cancel();
        var cts = _suggestCts = new CancellationTokenSource();

        BuildLocalSuggestions(query);
        SuggestionsOverlay.IsVisible = _suggestions.Count > 0;

        bool isPrivate = _state.IsTabPrivate(_state.ActiveTab.Id);
        if (!SearchSuggestionService.ShouldQueryRemoteSuggestions(query, _state.Settings, isPrivate))
            return;

        try
        {
            await Task.Delay(180, cts.Token);
            var remote = await SearchSuggestionService.FetchSuggestionsAsync(query, _state.Settings, cts.Token, isPrivate);
            if (cts.Token.IsCancellationRequested || remote.Count == 0)
                return;

            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (!_isEditingOmnibox)
                    return;
                foreach (var item in remote.Take(5))
                {
                    if (_suggestions.All(s => !string.Equals(s.Title, item, StringComparison.OrdinalIgnoreCase)))
                        _suggestions.Add(new MobileOmniboxSuggestion(item, "Search suggestion", item, "Search", XerIconKind.Search));
                }
                SuggestionsOverlay.IsVisible = _suggestions.Count > 0;
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
    }

    private void BuildLocalSuggestions(string query)
    {
        _suggestions.Clear();

        if (SearchEngineService.TryMatchBang(query, _state.Settings, out var bang, out var bangQuery) && bang != null)
        {
            var resolved = SearchEngineService.ResolveInput(query, _state.Settings);
            var desc = string.IsNullOrEmpty(bangQuery) ? bang.Name : $"Search {bang.Name} for \"{bangQuery}\"";
            var prefixChar = query.StartsWith('@') ? '@' : '!';
            _suggestions.Add(new MobileOmniboxSuggestion(desc, resolved, resolved, $"{prefixChar}{bang.Keyword}", XerIconKind.Zap));
        }

        foreach (var bm in _state.Bookmarks.Where(b =>
                     b.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                     b.Url.Contains(query, StringComparison.OrdinalIgnoreCase)).Take(3))
        {
            _suggestions.Add(new MobileOmniboxSuggestion(bm.Title, bm.Url, bm.Url, "Bookmark", XerIconKind.Bookmark));
        }

        if (!_state.IsTabPrivate(_state.ActiveTab.Id))
        {
            foreach (var h in _state.History.Where(h =>
                         h.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                         h.Url.Contains(query, StringComparison.OrdinalIgnoreCase)).Take(4))
            {
                if (_suggestions.All(s => !string.Equals(s.TargetUrl, h.Url, StringComparison.OrdinalIgnoreCase)))
                    _suggestions.Add(new MobileOmniboxSuggestion(h.Title, h.Url, h.Url, "History", XerIconKind.History));
            }
        }
    }

    private void OmniboxEntry_Completed(object? sender, EventArgs e)
    {
        var input = OmniboxEntry.Text;
        SuggestionsOverlay.IsVisible = false;
        _isEditingOmnibox = false;
        MobileKeyboard.Dismiss(OmniboxEntry);
        _state.NavigateInput(input);
    }

    private void BookmarkTile_Tapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is BookmarkItem bm)
            _state.NavigateInput(bm.Url);
    }

    private void SuggestionItem_Tapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is MobileOmniboxSuggestion item)
        {
            SuggestionsOverlay.IsVisible = false;
            _isEditingOmnibox = false;
            MobileKeyboard.Dismiss(OmniboxEntry);
            _state.NavigateInput(item.TargetUrl);
        }
    }

    private void ShieldButton_Clicked(object? sender, EventArgs e)
    {
        MenuSheetOverlay.IsVisible = false;
        RefreshShieldSheet(_state.ActiveTab);
        ShieldSheetOverlay.IsVisible = true;
    }

    private void CloseShieldSheet_Tapped(object? sender, EventArgs e) =>
        ShieldSheetOverlay.IsVisible = false;

    private void ShieldMode_Clicked(object? sender, EventArgs e)
    {
        if (sender is not Button btn || btn.CommandParameter is not string modeStr)
            return;
        if (!Enum.TryParse<SiteShieldMode>(modeStr, out var mode))
            return;

        var host = _state.ActiveTab.DisplayHost;
        _state.SetSiteShieldMode(host, mode);
        RefreshShieldSheet(_state.ActiveTab);
        if (!_state.ActiveTab.Url.Equals("search://newtab", StringComparison.OrdinalIgnoreCase))
            _state.RequestReload();
        ShowToast($"Shield mode set to {mode}");
    }

    private void ReaderModeButton_Clicked(object? sender, EventArgs e)
    {
        ShieldSheetOverlay.IsVisible = false;
        var tab = _state.ActiveTab;
        if (tab.Url.Equals("search://newtab", StringComparison.OrdinalIgnoreCase))
            return;

        tab.IsReadingMode = !tab.IsReadingMode;
        bool isDark = !string.Equals(_state.Settings.Theme, "Light", StringComparison.OrdinalIgnoreCase);
        _state.ExecuteScriptOnActiveTab(ReadingModeService.GetToggleReadingModeScript(tab.IsReadingMode, isDark));
    }

    private void ElementZapperButton_Clicked(object? sender, EventArgs e)
    {
        ShieldSheetOverlay.IsVisible = false;
        if (_state.ActiveTab.Url.Equals("search://newtab", StringComparison.OrdinalIgnoreCase))
            return;

        _zapperActive = !_zapperActive;
        const string shim = """
            window.chrome = window.chrome || {};
            window.chrome.webview = window.chrome.webview || {
                postMessage: (msg) => {
                    if (msg && msg.type === 'zap-add' && msg.selector && window.__xerNativeBridge) {
                        window.__xerNativeBridge.onZapped(String(msg.selector));
                    }
                }
            };
            """;
        _state.ExecuteScriptOnActiveTab(shim + "\n" + ElementZapperService.GetInteractiveZapperScript(_zapperActive));
        ShowToast(_zapperActive ? "Tap any element on page to hide it" : "Element zapper turned off");
    }

    private void ClearZappedButton_Clicked(object? sender, EventArgs e)
    {
        ShieldSheetOverlay.IsVisible = false;
        var host = _state.ActiveTab.DisplayHost;
        if (string.IsNullOrWhiteSpace(host))
            return;

        if (_state.Settings.HiddenSelectorsByHost.Remove(host))
        {
            _state.SaveSettings();
            _state.ExecuteScriptOnActiveTab(ElementZapperService.GetApplyHiddenSelectorsScript(null));
            ShowToast($"Cleared hidden elements for {host}");
        }
    }

    private async void AutofillButton_Clicked(object? sender, EventArgs e)
    {
        ShieldSheetOverlay.IsVisible = false;
        var url = _state.ActiveTab.Url;
        var matches = _state.Vault.FindMatchingForOrigin(url);
        if (matches.Count == 0)
        {
            await ModalHost.ShowAlertAsync("Vault Autofill", "No saved HTTPS credentials match this origin.");
            return;
        }

        VaultCredential chosen;
        if (matches.Count == 1)
        {
            chosen = matches[0];
        }
        else
        {
            var usernames = matches.Select(m => m.Username).ToArray();
            var picked = await ModalHost.ShowSelectionAsync("Choose login to fill", usernames, null);
            var match = matches.FirstOrDefault(m => string.Equals(m.Username, picked, StringComparison.Ordinal));
            if (match == null)
                return;
            chosen = match;
        }

        _state.ExecuteScriptOnActiveTab(PasswordVaultService.GetAutofillScript(chosen.Username, chosen.Password));
        ShowToast($"Filled credentials for {chosen.Username}");
    }

    private void BookmarkButton_Clicked(object? sender, EventArgs e)
    {
        bool added = _state.ToggleCurrentBookmark();
        RefreshUiFromState();
        ShowToast(added ? "Added to Bookmarks" : "Removed from Bookmarks");
    }

    private void BackButton_Clicked(object? sender, EventArgs e) => _state.RequestGoBack();
    private void ForwardButton_Clicked(object? sender, EventArgs e) => _state.RequestGoForward();
    private void NewTabButton_Clicked(object? sender, EventArgs e) => _state.OpenNewTab("search://newtab", isPrivate: _state.IsTabPrivate(_state.ActiveTab.Id));

    private async void TabsButton_Clicked(object? sender, EventArgs e) => await OpenTabsAsync();

    private async Task OpenTabsAsync()
    {
        if (_openingTabs || Navigation.NavigationStack.LastOrDefault() is TabsSpacesPage) return;
        _openingTabs = true;
        try
        {
            // Request while the outgoing viewport is still attached; capture never blocks navigation.
            _state.RequestPreviewCapture();
            await Navigation.PushAsync(new TabsSpacesPage(_state));
        }
        finally { _openingTabs = false; }
    }

    private void MenuButton_Clicked(object? sender, EventArgs e)
    {
        ShieldSheetOverlay.IsVisible = false;
        PopulateOverflowMenu();
        MenuSheetOverlay.IsVisible = true;
    }

    private void CloseMenuSheet_Tapped(object? sender, EventArgs e) =>
        MenuSheetOverlay.IsVisible = false;

    private void PopulateOverflowMenu()
    {
        MenuGroupTabs.Children.Clear();
        MenuGroupPage.Children.Clear();
        MenuGroupLibrary.Children.Clear();
        MenuGroupSettings.Children.Clear();

        void CloseAnd(Action action)
        {
            MenuSheetOverlay.IsVisible = false;
            action();
        }

        MenuGroupTabs.Add(XerUi.CreateMenuRow(XerIconKind.Plus, "New tab", () => CloseAnd(() =>
            _state.OpenNewTab("search://newtab"))));
        MenuGroupTabs.Add(XerUi.CreateMenuRow(XerIconKind.EyeOff, "New private tab", () => CloseAnd(() =>
            _state.OpenNewTab("search://newtab", isPrivate: true))));

        bool isNewTab = _state.ActiveTab.IsNewTabPage;
        MenuGroupPage.IsVisible = !isNewTab;
        MenuGroupPageDivider.IsVisible = !isNewTab;
        if (!isNewTab)
        {
            bool bookmarked = _state.IsBookmarked(_state.ActiveTab.Url);
            MenuGroupPage.Add(XerUi.CreateMenuRow(
                bookmarked ? XerIconKind.StarFilled : XerIconKind.Star,
                bookmarked ? "Remove bookmark" : "Bookmark this page",
                () => CloseAnd(() => BookmarkButton_Clicked(this, EventArgs.Empty))));
            MenuGroupPage.Add(XerUi.CreateMenuRow(
                _state.ActiveTab.IsLoading ? XerIconKind.Close : XerIconKind.Refresh,
                _state.ActiveTab.IsLoading ? "Stop loading" : "Reload page",
                () => CloseAnd(() =>
                {
                    if (_state.ActiveTab.IsLoading) _state.RequestStop();
                    else _state.RequestReload();
                })));
            MenuGroupPage.Add(XerUi.CreateMenuRow(
                XerIconKind.FileText,
                _state.ActiveTab.IsReadingMode ? "Exit Reader Mode" : "Reader Mode",
                () => CloseAnd(() => ReaderModeButton_Clicked(this, EventArgs.Empty))));
            MenuGroupPage.Add(XerUi.CreateMenuRow(
                XerIconKind.ShieldCheck,
                "Xer Shields",
                () => CloseAnd(() => ShieldButton_Clicked(this, EventArgs.Empty))));
        }

        MenuGroupLibrary.Add(XerUi.CreateMenuRow(XerIconKind.Layers, "Spaces", () => CloseAnd(async () => await ShowSpacesAsync())));
        MenuGroupLibrary.Add(XerUi.CreateMenuRow(XerIconKind.Tabs, "Tabs", () => CloseAnd(async () =>
            await OpenTabsAsync())));
        MenuGroupLibrary.Add(XerUi.CreateMenuRow(XerIconKind.Book, "Library", () => CloseAnd(async () =>
            await Navigation.PushAsync(new LibraryPage(_state)))));
        MenuGroupLibrary.Add(XerUi.CreateMenuRow(XerIconKind.Bookmark, "Bookmarks", () => CloseAnd(async () =>
            await Navigation.PushAsync(new LibraryPage(_state, "Bookmarks")))));
        MenuGroupLibrary.Add(XerUi.CreateMenuRow(XerIconKind.History, "History", () => CloseAnd(async () =>
            await Navigation.PushAsync(new HistoryPage(_state)))));
        MenuGroupLibrary.Add(XerUi.CreateMenuRow(XerIconKind.Download, "Downloads", () => CloseAnd(async () =>
            await Navigation.PushAsync(new LibraryPage(_state, "Downloads")))));
        MenuGroupLibrary.Add(XerUi.CreateMenuRow(XerIconKind.Key, "Vault", () => CloseAnd(async () =>
            await Navigation.PushAsync(new LibraryPage(_state, "Vault")))));

        MenuGroupSettings.Add(XerUi.CreateMenuRow(XerIconKind.Archive, "Import & backup", () => CloseAnd(async () =>
            await Navigation.PushAsync(new SettingsPage(_state, "Import")))));
        MenuGroupSettings.Add(XerUi.CreateMenuRow(XerIconKind.Settings, "Settings", () => CloseAnd(async () =>
            await Navigation.PushAsync(new SettingsPage(_state)))));
    }

    private async Task ShowSpacesAsync()
    {
        var spaces = _state.Session.Spaces.ToArray();
        var choices = spaces.Select((space, i) => $"{i + 1}. {space.Name}").Concat(new[] { "New Space", "Rename current Space", "Delete current Space" }).ToArray();
        var choice = await ModalHost.ShowSelectionAsync("Spaces", choices, "");
        int index = Array.IndexOf(choices, choice);
        if (index >= 0 && index < spaces.Length) _state.SwitchSpace(spaces[index].Id);
        else if (choice == "New Space")
        {
            var name = await ModalHost.ShowPromptAsync("New Space", "Space name", confirmText: "Create", cancelText: "Cancel");
            if (!string.IsNullOrWhiteSpace(name)) _state.CreateSpace(name);
        }
        else if (choice == "Rename current Space")
        {
            var name = await ModalHost.ShowPromptAsync("Rename Space", "Space name", confirmText: "Save", cancelText: "Cancel");
            if (!string.IsNullOrWhiteSpace(name)) _state.RenameCurrentSpace(name);
        }
        else if (choice == "Delete current Space" && _state.Session.Spaces.Count > 1 &&
            await ModalHost.ShowConfirmAsync("Delete Space", $"Delete {_state.CurrentSpace.Name} and its normal tabs?", "Delete", "Cancel", isDestructive: true))
            _state.DeleteCurrentSpace();
    }

    private async void ShowToast(string message)
    {
        int seq = Interlocked.Increment(ref _toastSeq);
        ToastLabel.Text = message;
        ToastBanner.IsVisible = true;
        await Task.Delay(2200);
        if (seq == Volatile.Read(ref _toastSeq))
            ToastBanner.IsVisible = false;
    }
}
