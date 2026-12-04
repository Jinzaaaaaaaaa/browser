using System.Collections.ObjectModel;
using System.ComponentModel;
using SearchBrowser.Models;
using SearchBrowser.Services;
using Xer.Mobile.Services;

namespace Xer.Mobile;

public sealed record MobileOmniboxSuggestion(string Title, string Subtitle, string TargetUrl, string Badge);

public partial class MainPage : ContentPage
{
    private readonly MobileBrowserState _state;
    private readonly ObservableCollection<MobileOmniboxSuggestion> _suggestions = [];
    private BrowserTab? _observedTab;
    private CancellationTokenSource? _suggestCts;
    private bool _isEditingOmnibox;
    private bool _zapperActive;

    public MainPage(MobileBrowserState state)
    {
        InitializeComponent();
        _state = state;

        SuggestionsList.ItemsSource = _suggestions;
        StartBookmarksList.ItemsSource = _state.Bookmarks;
        WebViewport.StatusToast += (_, msg) => ShowToast(msg);

        _state.SessionLayoutChanged += OnSessionLayoutChanged;
        _state.PropertyChanged += OnStatePropertyChanged;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _state.InitializeAsync();
        WebViewport.State = _state;
        RefreshUiFromState();
    }

    protected override bool OnBackButtonPressed()
    {
        if (ShieldSheetOverlay.IsVisible)
        {
            ShieldSheetOverlay.IsVisible = false;
            return true;
        }
        if (SuggestionsOverlay.IsVisible)
        {
            SuggestionsOverlay.IsVisible = false;
            return true;
        }
        if (_state.ActiveTab.CanGoBack)
        {
            _state.RequestGoBack();
            return true;
        }
        return base.OnBackButtonPressed();
    }

    private void OnStatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MobileBrowserState.StatusMessage) or nameof(MobileBrowserState.Session) or nameof(MobileBrowserState.ActiveTab))
            MainThread.BeginInvokeOnMainThread(RefreshUiFromState);
    }

    private void OnSessionLayoutChanged() =>
        MainThread.BeginInvokeOnMainThread(RefreshUiFromState);

    private void OnActiveTabPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        MainThread.BeginInvokeOnMainThread(RefreshUiFromState);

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
        NewTabOverlay.IsVisible = isNewTab;
        NewTabPrivateNotice.IsVisible = isNewTab && _state.IsTabPrivate(tab.Id);
        NewTabSpaceBadge.Text = $"{_state.CurrentSpace.Icon} {_state.CurrentSpace.Name}";
        TotalBlockedLabel.Text = $"{_state.Session.TotalAdsBlocked:N0} blocked";
        EngineStatusLabel.Text = _state.StatusMessage;

        if (!_isEditingOmnibox)
            OmniboxEntry.Text = isNewTab ? string.Empty : tab.Url;

        ShieldButton.Text = $"🛡️ {tab.BlockedCount}";
        TabCountButton.Text = _state.ActiveTabCount.ToString();
        ReloadButton.Text = tab.IsLoading ? "✕" : "↻";
        LoadingIndicator.IsVisible = tab.IsLoading;
        BackButton.IsEnabled = !isNewTab && tab.CanGoBack;
        BackButton.TextColor = BackButton.IsEnabled ? Color.FromArgb("#F0F6FC") : Color.FromArgb("#484F58");
        ForwardButton.IsEnabled = !isNewTab && tab.CanGoForward;
        ForwardButton.TextColor = ForwardButton.IsEnabled ? Color.FromArgb("#F0F6FC") : Color.FromArgb("#484F58");
        BookmarkButton.Text = _state.IsBookmarked(tab.Url) ? "★" : "☆";
        BookmarkButton.TextColor = _state.IsBookmarked(tab.Url) ? Color.FromArgb("#D29922") : Color.FromArgb("#F0F6FC");

        if (ShieldSheetOverlay.IsVisible)
            RefreshShieldSheet(tab);
    }

    private void RefreshShieldSheet(BrowserTab tab)
    {
        var host = tab.DisplayHost;
        var mode = SiteShieldModeStore.GetMode(_state.Settings, host);
        ShieldHostLabel.Text = string.IsNullOrWhiteSpace(host) || tab.Url.Equals("search://newtab", StringComparison.OrdinalIgnoreCase)
            ? "New Tab"
            : host;
        ShieldStatsLabel.Text = $"{tab.AdsBlockedCount} ads · {tab.TrackersBlockedCount} trackers";

        SetModeButtonStyle(ModeStandardBtn, mode == SiteShieldMode.Standard);
        SetModeButtonStyle(ModeAggressiveBtn, mode == SiteShieldMode.Aggressive);
        SetModeButtonStyle(ModeCompatBtn, mode == SiteShieldMode.Compatible);
        SetModeButtonStyle(ModeOffBtn, mode == SiteShieldMode.Off);
    }

    private static void SetModeButtonStyle(Button btn, bool active)
    {
        btn.BackgroundColor = active ? Color.FromArgb("#58A6FF") : Color.FromArgb("#21262D");
        btn.TextColor = active ? Color.FromArgb("#0D1117") : Color.FromArgb("#F0F6FC");
    }

    private void OmniboxEntry_Focused(object? sender, FocusEventArgs e) => _isEditingOmnibox = true;

    private void OmniboxEntry_Unfocused(object? sender, FocusEventArgs e)
    {
        _isEditingOmnibox = false;
        SuggestionsOverlay.IsVisible = false;
        RefreshUiFromState();
    }

    private async void OmniboxEntry_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (!_isEditingOmnibox)
            return;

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

        if (!_state.Settings.EnableSearchSuggestions ||
            query.Length < 2 ||
            query.Contains("://", StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            await Task.Delay(180, cts.Token);
            var remote = await SearchSuggestionService.FetchSuggestionsAsync(query, _state.Settings, cts.Token);
            if (cts.Token.IsCancellationRequested || remote.Count == 0)
                return;

            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (!_isEditingOmnibox)
                    return;
                foreach (var item in remote.Take(5))
                {
                    if (_suggestions.All(s => !string.Equals(s.Title, item, StringComparison.OrdinalIgnoreCase)))
                        _suggestions.Add(new MobileOmniboxSuggestion(item, "Search suggestion", item, "Search"));
                }
                SuggestionsOverlay.IsVisible = _suggestions.Count > 0;
            });
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer keystrokes
        }
        catch
        {
            // Ignore transient network errors for optional search suggestions
        }
    }

    private void BuildLocalSuggestions(string query)
    {
        _suggestions.Clear();

        if (SearchEngineService.TryMatchBang(query, _state.Settings, out var bang, out var bangQuery) && bang != null)
        {
            var resolved = SearchEngineService.ResolveInput(query, _state.Settings);
            var desc = string.IsNullOrEmpty(bangQuery) ? bang.Name : $"Search {bang.Name} for \"{bangQuery}\"";
            _suggestions.Add(new MobileOmniboxSuggestion(desc, resolved, resolved, $"!{bang.Keyword}"));
        }

        foreach (var bm in _state.Bookmarks.Where(b =>
                     b.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                     b.Url.Contains(query, StringComparison.OrdinalIgnoreCase)).Take(3))
        {
            _suggestions.Add(new MobileOmniboxSuggestion(bm.Title, bm.Url, bm.Url, "Bookmark"));
        }

        foreach (var h in _state.History.Where(h =>
                     h.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                     h.Url.Contains(query, StringComparison.OrdinalIgnoreCase)).Take(4))
        {
            if (_suggestions.All(s => !string.Equals(s.TargetUrl, h.Url, StringComparison.OrdinalIgnoreCase)))
                _suggestions.Add(new MobileOmniboxSuggestion(h.Title, h.Url, h.Url, "History"));
        }
    }

    private void OmniboxEntry_Completed(object? sender, EventArgs e)
    {
        var input = OmniboxEntry.Text;
        SuggestionsOverlay.IsVisible = false;
        _isEditingOmnibox = false;
        OmniboxEntry.Unfocus();
        _state.NavigateInput(input);
    }

    private void StartSearchEntry_Completed(object? sender, EventArgs e)
    {
        var input = StartSearchEntry.Text;
        StartSearchEntry.Text = string.Empty;
        StartSearchEntry.Unfocus();
        _state.NavigateInput(input);
    }

    private void BangChip_Clicked(object? sender, EventArgs e)
    {
        if (sender is Button btn && btn.CommandParameter is string prefix)
        {
            StartSearchEntry.Text = prefix;
            StartSearchEntry.CursorPosition = prefix.Length;
            StartSearchEntry.Focus();
        }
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
            OmniboxEntry.Unfocus();
            _state.NavigateInput(item.TargetUrl);
        }
    }

    private void ShieldButton_Clicked(object? sender, EventArgs e)
    {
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
            await DisplayAlertAsync("Vault Autofill", "No saved HTTPS credentials match this origin.", "OK");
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
            var picked = await DisplayActionSheetAsync("Choose login to fill", "Cancel", null, usernames);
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

    private void ReloadButton_Clicked(object? sender, EventArgs e)
    {
        if (_state.ActiveTab.IsLoading)
            _state.RequestStop();
        else
            _state.RequestReload();
    }

    private void BackButton_Clicked(object? sender, EventArgs e) => _state.RequestGoBack();
    private void ForwardButton_Clicked(object? sender, EventArgs e) => _state.RequestGoForward();
    private void NewTabButton_Clicked(object? sender, EventArgs e) => _state.OpenNewTab("search://newtab");

    private async void TabsButton_Clicked(object? sender, EventArgs e) =>
        await Navigation.PushAsync(new TabsSpacesPage(_state));

    private async void MenuButton_Clicked(object? sender, EventArgs e)
    {
        var action = await DisplayActionSheetAsync(
            "Xer Menu",
            "Close",
            null,
            "Library (Bookmarks, History, Vault)",
            "Tabs & Spaces",
            "Private Tab",
            "Settings & Backups");

        switch (action)
        {
            case "Library (Bookmarks, History, Vault)":
                await Navigation.PushAsync(new LibraryPage(_state));
                break;
            case "Tabs & Spaces":
                await Navigation.PushAsync(new TabsSpacesPage(_state));
                break;
            case "Private Tab":
                _state.OpenNewTab("search://newtab", isPrivate: true);
                break;
            case "Settings & Backups":
                await Navigation.PushAsync(new SettingsPage(_state));
                break;
        }
    }

    private async void ShowToast(string message)
    {
        ToastLabel.Text = message;
        ToastBanner.IsVisible = true;
        await Task.Delay(2200);
        ToastBanner.IsVisible = false;
    }
}
