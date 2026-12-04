using System.Windows;
using System.IO;
using SearchBrowser.Views;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using SearchBrowser.Helpers;
using SearchBrowser.Models;
using SearchBrowser.Services;

namespace SearchBrowser.Controls;

public partial class NewTabView : UserControl, IDisposable
{
    public event EventHandler<string>? NavigateRequested;
    public event EventHandler<AppUpdateService.ReleaseCheckResult>? UpdateActionRequested;
    public event EventHandler? UpdateDismissRequested;

    private readonly DispatcherTimer _clockTimer;
    private Space? _space;
    private IEnumerable<HistoryEntry>? _history;
    private IEnumerable<BookmarkItem>? _bookmarks;
    private AppSettings _settings = new();
    private bool _isPrivate;
    private AppUpdateService.ReleaseCheckResult? _availableUpdate;
    private CancellationTokenSource? _suggestCts;
    private bool _isUpdatingText;
    private int _prevLength;
    private bool _disposed;

    public NewTabView()
    {
        InitializeComponent();

        _clockTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(15)
        };
        _clockTimer.Tick += (_, _) => UpdateClockAndGreeting();

        Loaded += (_, _) =>
        {
            if (_disposed)
                return;

            if (IsVisible)
            {
                UpdateClockAndGreeting();
                _clockTimer.Start();
            }

            HeroTranslate.Y = 0;
            CenterHeroPanel.Opacity = 1.0;

            if (_settings.LayoutMode != BrowserLayoutMode.TopBar && IsVisible)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Input, () => FocusInput());
            }
        };

        IsVisibleChanged += (_, _) =>
        {
            if (_disposed)
                return;

            if (IsVisible && IsLoaded)
            {
                UpdateClockAndGreeting();
                _clockTimer.Start();
            }
            else
            {
                _clockTimer.Stop();
                HeroSuggestionsPopup.IsOpen = false;
            }
        };

        Unloaded += (_, _) =>
        {
            _clockTimer.Stop();
            _suggestCts?.Cancel();
            HeroSuggestionsPopup.IsOpen = false;
        };
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _clockTimer.Stop();
        _suggestCts?.Cancel();
        _suggestCts?.Dispose();
        _suggestCts = null;
        if (HeroSearchInput.IsKeyboardFocused || HeroSearchInput.IsFocused)
            Keyboard.ClearFocus();
        HeroSuggestionsPopup.IsOpen = false;
        HeroSuggestionsPopup.PlacementTarget = null;
        HeroSuggestionsList.ItemsSource = null;
        NavigateRequested = null;
        UpdateActionRequested = null;
        UpdateDismissRequested = null;
        _space = null;
        _history = null;
        _bookmarks = null;
        _availableUpdate = null;
    }

    private void UpdateClockAndGreeting()
    {
        var now = DateTime.Now;
        ClockText.Text = now.ToString("h:mm tt").ToLowerInvariant();
        GreetingText.Text = now.Hour switch
        {
            < 12 => "Good morning, baby",
            < 17 => "Hello there, baby",
            _ => "Good evening, baby"
        };
    }

    public void SetPrivateMode(bool isPrivate)
    {
        _isPrivate = isPrivate;
        if (isPrivate)
        {
            _suggestCts?.Cancel();
            _suggestCts?.Dispose();
            _suggestCts = null;
            UpdateReleaseState(null);
        }
    }

    public void UpdateReleaseState(AppUpdateService.ReleaseCheckResult? release)
    {
        if (_isPrivate || release == null || !release.Success || !release.UpdateAvailable)
        {
            _availableUpdate = null;
            UpdatePillBorder.Visibility = Visibility.Collapsed;
            return;
        }

        _availableUpdate = release;
        var versionLabel = string.IsNullOrWhiteSpace(release.LatestVersion) ? "new release" : release.LatestVersion;
        UpdatePillText.Text = $"Xer {versionLabel} is available (current v{AppUpdateService.CurrentVersion})";
        UpdatePillActionBtn.Content = "Update";

        if (UpdatePillBorder.Visibility != Visibility.Visible)
        {
            UpdatePillBorder.Visibility = Visibility.Visible;
            if (IsLoaded)
                AnimationHelper.FadeInSlideUp(UpdatePillBorder, UpdatePillTranslate, fromY: 12, toY: 0, ms: 180);
        }
    }

    private void UpdatePillAction_Click(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate != null)
            UpdateActionRequested?.Invoke(this, _availableUpdate);
    }

    public void SetUpdateActionStatus(string status)
    {
        UpdatePillActionBtn.Content = status;
        UpdatePillActionBtn.IsEnabled = status == "Update";
    }

    private void UpdatePillDismiss_Click(object sender, RoutedEventArgs e)
    {
        UpdatePillBorder.Visibility = Visibility.Collapsed;
        UpdateDismissRequested?.Invoke(this, EventArgs.Empty);
    }

    public void RefreshData(Space space, IEnumerable<HistoryEntry>? history, AppSettings? settings = null, long totalAdsBlocked = 0, IEnumerable<BookmarkItem>? bookmarks = null)
    {
        _space = space;
        _history = history;
        _settings = settings ?? new AppSettings();
        _bookmarks = bookmarks;

        var engineDisplay = SearchEngineService.GetDisplayName(_settings.SearchEngine);
        HeroPlaceholder.Text = $"Search {engineDisplay} or type a URL";
        bool wasClockVisible = CenterHeroPanel.Visibility == Visibility.Visible;
        CenterHeroPanel.Visibility = (_settings.ShowNewTabClock) ? Visibility.Visible : Visibility.Collapsed;
        if (!wasClockVisible && CenterHeroPanel.Visibility == Visibility.Visible && IsLoaded)
            AnimationHelper.AnimateEntrance(CenterHeroPanel, fromY: 8, fromScale: 0.98, ms: 190);

        // When using Top Bar mode, the omnibox is already at the top of the window,
        // so hide the redundant search bar in the center of the page!
        bool isTopBar = _settings.LayoutMode == BrowserLayoutMode.TopBar;
        HeroSearchBorder.Visibility = isTopBar ? Visibility.Collapsed : Visibility.Visible;
    }

    public void FocusInput()
    {
        if (_settings.LayoutMode == BrowserLayoutMode.TopBar)
            return;

        HeroSearchInput.Focus();
        Keyboard.Focus(HeroSearchInput);
        HeroSearchInput.SelectAll();
    }

    public void FocusAndAppendText(string text)
    {
        if (_settings.LayoutMode == BrowserLayoutMode.TopBar)
            return;

        HeroSearchInput.Focus();
        Keyboard.Focus(HeroSearchInput);
        HeroSearchInput.Text += text;
        HeroSearchInput.CaretIndex = HeroSearchInput.Text.Length;
    }

    private void HeroSearchBorder_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        HeroSearchInput.Focus();
        e.Handled = true;
    }

    private void HeroClearBtn_Click(object sender, RoutedEventArgs e)
    {
        _suggestCts?.Cancel();
        HeroSuggestionsPopup.IsOpen = false;
        HeroSuggestionsList.ItemsSource = null;
        HeroSearchInput.Clear();
        HeroSearchInput.Focus();
    }

    private void HeroSearchInput_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        HeroPlaceholder.Visibility = string.IsNullOrEmpty(HeroSearchInput.Text) ? Visibility.Visible : Visibility.Collapsed;
        HeroClearBtn.Visibility = string.IsNullOrEmpty(HeroSearchInput.Text) ? Visibility.Collapsed : Visibility.Visible;

        HeroSearchBorder.BeginAnimation(WidthProperty, null);
        HeroSearchBorder.Width = 580;

        if (!string.IsNullOrWhiteSpace(HeroSearchInput.Text))
        {
            RebuildSuggestions(HeroSearchInput.Text);
        }
    }

    private void HeroSearchInput_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        var newFocus = e.NewFocus as DependencyObject;
        bool isFocusInPopup = newFocus != null &&
                              (HeroSuggestionsPopup.IsKeyboardFocusWithin ||
                               HeroSuggestionsPopup.IsAncestorOf(newFocus) ||
                               FindAncestor<Popup>(newFocus) == HeroSuggestionsPopup);

        if (!isFocusInPopup)
        {
            HeroSuggestionsPopup.IsOpen = false;
            _suggestCts?.Cancel();
            HeroClearBtn.Visibility = Visibility.Collapsed;
            HeroPlaceholder.Visibility = string.IsNullOrEmpty(HeroSearchInput.Text) ? Visibility.Visible : Visibility.Collapsed;

            HeroSearchBorder.BeginAnimation(WidthProperty, null);
            HeroSearchBorder.Width = 580;
        }
    }

    private void HeroSearchInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isUpdatingText)
            return;

        var text = HeroSearchInput.Text;
        HeroPlaceholder.Visibility = string.IsNullOrEmpty(text) ? Visibility.Visible : Visibility.Collapsed;
        HeroClearBtn.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;

        if (string.IsNullOrWhiteSpace(text))
        {
            HeroGhostText.Visibility = Visibility.Collapsed;
            HeroSuggestionsPopup.IsOpen = false;
            HeroSuggestionsList.ItemsSource = null;
            _suggestCts?.Cancel();
            _prevLength = 0;
            return;
        }

        bool isTypingForward = text.Length > _prevLength;
        _prevLength = text.Length;

        AutofillMatch? topMatch = null;
        if (isTypingForward && HeroSearchInput.SelectionLength == 0)
        {
            topMatch = FindBestAutofillCandidate(text);
            if (topMatch != null && topMatch.CompletionText.StartsWith(text, StringComparison.OrdinalIgnoreCase) &&
                topMatch.CompletionText.Length > text.Length)
            {
                int originalLen = text.Length;
                _isUpdatingText = true;
                try
                {
                    HeroSearchInput.Text = topMatch.CompletionText;
                    HeroSearchInput.Select(originalLen, topMatch.CompletionText.Length - originalLen);
                }
                finally
                {
                    _isUpdatingText = false;
                }
            }
        }
        else
        {
            topMatch = FindBestAutofillCandidate(text);
        }

        RebuildSuggestions(text, topMatch);
    }

    private void HeroSearchInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                string? target = null;
                if (HeroSuggestionsPopup.IsOpen && HeroSuggestionsList.SelectedItem is OmniboxSuggestionItem sel)
                {
                    target = sel.TargetUrl;
                }
                else
                {
                    var text = HeroSearchInput.Text.Trim();
                    if (!string.IsNullOrEmpty(text))
                    {
                        target = SearchEngineService.ResolveInput(text, _settings);
                    }
                }

                if (!string.IsNullOrEmpty(target))
                {
                    HeroSuggestionsPopup.IsOpen = false;
                    _suggestCts?.Cancel();
                    NavigateRequested?.Invoke(this, target);
                }
                break;

            case Key.Down:
                if (HeroSuggestionsPopup.IsOpen && HeroSuggestionsList.Items.Count > 0)
                {
                    e.Handled = true;
                    int next = HeroSuggestionsList.SelectedIndex + 1;
                    HeroSuggestionsList.SelectedIndex = next >= HeroSuggestionsList.Items.Count ? 0 : next;
                    HeroSuggestionsList.ScrollIntoView(HeroSuggestionsList.SelectedItem);
                    UpdateInputFromSelectedItem();
                }
                break;

            case Key.Up:
                if (HeroSuggestionsPopup.IsOpen && HeroSuggestionsList.Items.Count > 0)
                {
                    e.Handled = true;
                    int prev = HeroSuggestionsList.SelectedIndex - 1;
                    HeroSuggestionsList.SelectedIndex = prev < 0 ? HeroSuggestionsList.Items.Count - 1 : prev;
                    HeroSuggestionsList.ScrollIntoView(HeroSuggestionsList.SelectedItem);
                    UpdateInputFromSelectedItem();
                }
                break;

            case Key.Tab:
            case Key.Right:
                if (HeroSearchInput.SelectionLength > 0 &&
                    HeroSearchInput.SelectionStart + HeroSearchInput.SelectionLength == HeroSearchInput.Text.Length)
                {
                    e.Handled = true;
                    HeroSearchInput.CaretIndex = HeroSearchInput.Text.Length;
                    HeroSearchInput.SelectionLength = 0;
                }
                break;

            case Key.Escape:
                e.Handled = true;
                if (HeroSuggestionsPopup.IsOpen)
                {
                    HeroSuggestionsPopup.IsOpen = false;
                }
                else
                {
                    HeroSearchInput.Clear();
                }
                break;

            case Key.Delete:
                if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift &&
                    HeroSuggestionsPopup.IsOpen &&
                    HeroSuggestionsList.SelectedItem is OmniboxSuggestionItem { CanRemove: true } selItem)
                {
                    e.Handled = true;
                    RemoveHeroHistorySuggestion(selItem);
                }
                break;
        }
    }

    private void UpdateInputFromSelectedItem()
    {
        if (HeroSuggestionsList.SelectedItem is OmniboxSuggestionItem item)
        {
            _isUpdatingText = true;
            try
            {
                var display = !string.IsNullOrWhiteSpace(item.Title) && !item.Title.StartsWith("Search ")
                    ? item.Title
                    : item.TargetUrl;
                HeroSearchInput.Text = display;
                HeroSearchInput.SelectAll();
            }
            finally
            {
                _isUpdatingText = false;
            }
        }
    }

    private void HeroSuggestionsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Visual selection update
    }

    private void HeroSuggestionsList_Click(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<Button>(e.OriginalSource as DependencyObject) != null)
            return;

        if (HeroSuggestionsList.SelectedItem is OmniboxSuggestionItem item && !string.IsNullOrEmpty(item.TargetUrl))
        {
            HeroSuggestionsPopup.IsOpen = false;
            _suggestCts?.Cancel();
            NavigateRequested?.Invoke(this, item.TargetUrl);
        }
    }

    private void RemoveHeroSuggestion_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: OmniboxSuggestionItem { CanRemove: true } item })
        {
            RemoveHeroHistorySuggestion(item);
            e.Handled = true;
        }
    }

    private void RemoveHeroHistorySuggestion(OmniboxSuggestionItem item)
    {
        if (_isPrivate)
            return;

        int prevIdx = HeroSuggestionsList.SelectedIndex;
        if (Application.Current is App app)
        {
            try { app.RemoveHistoryUrl(item.TargetUrl); }
            catch (IOException) { SearchDialogWindow.ShowNotice(Window.GetWindow(this), "History", "History deletion could not be saved. Retry from History."); }
        }
        else if (_history is List<HistoryEntry> list)
        {
            list.RemoveAll(h => string.Equals(h.Url, item.TargetUrl, StringComparison.OrdinalIgnoreCase));
        }

        string fullText = HeroSearchInput.Text;
        string typed = fullText;
        if (HeroSearchInput.SelectionLength > 0 &&
            HeroSearchInput.SelectionStart + HeroSearchInput.SelectionLength == fullText.Length)
        {
            typed = fullText[..HeroSearchInput.SelectionStart];
            _isUpdatingText = true;
            try
            {
                HeroSearchInput.Text = typed;
                HeroSearchInput.CaretIndex = typed.Length;
                _prevLength = typed.Length;
            }
            finally
            {
                _isUpdatingText = false;
            }
        }

        RebuildSuggestions(typed, null);
        if (HeroSuggestionsList.Items.Count > 0 && prevIdx >= 0)
        {
            HeroSuggestionsList.SelectedIndex = Math.Clamp(prevIdx, 0, HeroSuggestionsList.Items.Count - 1);
        }
        if (!HeroSearchInput.IsKeyboardFocused)
            HeroSearchInput.Focus();
    }

    private AutofillMatch? FindBestAutofillCandidate(string query)
    {
        var spaces = _space != null ? new[] { _space } : null;
        return SearchSuggestionService.FindBestAutofillCandidate(
            query,
            _settings,
            _isPrivate,
            _history,
            _bookmarks,
            spaces);
    }

    private void RebuildSuggestions(string rawQuery, AutofillMatch? topAutofillMatch = null)
    {
        _suggestCts?.Cancel();

        if (string.IsNullOrWhiteSpace(rawQuery))
        {
            HeroSuggestionsList.ItemsSource = null;
            HeroSuggestionsPopup.IsOpen = false;
            return;
        }

        var query = rawQuery.Trim();
        var items = new List<OmniboxSuggestionItem>();
        var seenTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Promoted Top Autofill Match
        if (topAutofillMatch != null)
        {
            items.Add(new OmniboxSuggestionItem
            {
                Icon = topAutofillMatch.IsSearchQuery ? "\uE721" : "\uE774",
                IconBrush = topAutofillMatch.IsSearchQuery ? TryFindBrush("TextSecondaryBrush", Brushes.SlateGray) : TryFindBrush("BadgeGreenBrush", Brushes.MediumSeaGreen),
                Title = topAutofillMatch.DisplayTitle,
                Subtitle = topAutofillMatch.Subtitle,
                TargetUrl = topAutofillMatch.TargetUrl,
                CanRemove = topAutofillMatch.FromHistory
            });
            seenTitles.Add(topAutofillMatch.DisplayTitle);
            seenUrls.Add(topAutofillMatch.TargetUrl);
        }

        // 2. Search Engine Primary Action
        var resolved = SearchEngineService.ResolveInput(query, _settings);
        bool looksLikeUrl = SearchSuggestionService.IsLikelyNavigationInput(query, _settings);

        var primaryAction = new OmniboxSuggestionItem
        {
            Icon = looksLikeUrl ? "\uE774" : "\uE721",
            IconBrush = looksLikeUrl ? TryFindBrush("BadgeGreenBrush", Brushes.MediumSeaGreen) : TryFindBrush("FocusRingBrush", Brushes.DodgerBlue),
            Title = looksLikeUrl ? resolved : $"Search {_settings.SearchEngine} for \"{query}\"",
            Subtitle = looksLikeUrl ? string.Empty : resolved,
            TargetUrl = resolved
        };

        if (topAutofillMatch == null || !string.Equals(primaryAction.TargetUrl, topAutofillMatch.TargetUrl, StringComparison.OrdinalIgnoreCase))
        {
            items.Add(primaryAction);
            seenTitles.Add(primaryAction.Title);
            seenUrls.Add(primaryAction.TargetUrl);
        }

        // 3. History matches (exclude noisy auth URLs)
        if (!_isPrivate && _history != null)
        {
            var historyMatches = _history
                .Where(h => !string.IsNullOrWhiteSpace(h.Url) &&
                            !h.Url.StartsWith("search://", StringComparison.OrdinalIgnoreCase) &&
                            !SearchSuggestionService.IsNoisyAuthUrl(h.Url) &&
                            ((h.Title?.Contains(query, StringComparison.OrdinalIgnoreCase) == true) ||
                             h.Url.Contains(query, StringComparison.OrdinalIgnoreCase)))
                .Take(4);

            foreach (var h in historyMatches)
            {
                if (seenUrls.Contains(h.Url)) continue;
                var host = SearchEngineService.GetDisplayHost(h.Url);
                var rawTitle = !string.IsNullOrWhiteSpace(h.Title) && !h.Title.Equals("New Tab", StringComparison.OrdinalIgnoreCase)
                    ? h.Title
                    : host;
                var title = SearchSuggestionService.CleanSuggestionTitle(rawTitle);

                items.Add(new OmniboxSuggestionItem
                {
                    Icon = "\uE81C", // History icon
                    IconBrush = TryFindBrush("TextMutedBrush", Brushes.SlateGray),
                    Title = string.IsNullOrEmpty(title) ? host : title,
                    Subtitle = SearchSuggestionService.CleanDisplayUrl(h.Url),
                    TargetUrl = h.Url,
                    CanRemove = true
                });
                seenUrls.Add(h.Url);
            }
        }

        // 4. Bookmarks matches
        if (_bookmarks != null)
        {
            var bookmarkMatches = _bookmarks
                .Where(b => !string.IsNullOrWhiteSpace(b.Url) &&
                            ((b.Title?.Contains(query, StringComparison.OrdinalIgnoreCase) == true) ||
                             b.Url.Contains(query, StringComparison.OrdinalIgnoreCase)))
                .Take(2);

            foreach (var b in bookmarkMatches)
            {
                if (seenUrls.Contains(b.Url)) continue;
                items.Add(new OmniboxSuggestionItem
                {
                    Icon = "\uE734", // Star icon
                    IconBrush = TryFindBrush("BadgeYellowBrush", Brushes.Goldenrod),
                    Title = SearchSuggestionService.CleanSuggestionTitle(string.IsNullOrWhiteSpace(b.Title) ? b.Url : b.Title),
                    Subtitle = SearchSuggestionService.CleanDisplayUrl(b.Url),
                    TargetUrl = b.Url
                });
                seenUrls.Add(b.Url);
            }
        }

        HeroSuggestionsList.ItemsSource = items;
        HeroSuggestionsPopup.IsOpen = items.Count > 0;
        HeroSuggestionsList.SelectedIndex = -1;

        // 5. Query Search Suggestions Async
        if (SearchSuggestionService.ShouldQueryRemoteSuggestions(query, _settings, _isPrivate))
        {
            _suggestCts = new CancellationTokenSource();
            _ = QuerySuggestionsAsync(query, items, _suggestCts.Token);
        }
    }

    private async Task QuerySuggestionsAsync(string query, List<OmniboxSuggestionItem> baseItems, CancellationToken ct)
    {
        try
        {
            await Task.Delay(80, ct); // Debounce
            if (_isPrivate)
                return;
            var suggestions = await SearchSuggestionService.FetchSuggestionsAsync(query, _settings, ct, isPrivate: _isPrivate);
            if (_isPrivate || ct.IsCancellationRequested || suggestions.Count == 0)
                return;

            if (!string.Equals(HeroSearchInput.Text.Trim(), query, StringComparison.Ordinal))
                return;

            var merged = new List<OmniboxSuggestionItem>(baseItems);
            var seenTitles = new HashSet<string>(merged.Select(m => m.Title), StringComparer.OrdinalIgnoreCase);

            foreach (var s in suggestions)
            {
                if (string.IsNullOrWhiteSpace(s) || seenTitles.Contains(s))
                    continue;

                var target = SearchEngineService.BuildSearchUrl(s, _settings);
                merged.Add(new OmniboxSuggestionItem
                {
                    Icon = "\uE721",
                    IconBrush = TryFindBrush("TextMutedBrush", Brushes.SlateGray),
                    Title = s,
                    Subtitle = target,
                    TargetUrl = target
                });
                seenTitles.Add(s);
            }

            _ = Dispatcher.BeginInvoke(() =>
            {
                if (ct.IsCancellationRequested || !string.Equals(HeroSearchInput.Text.Trim(), query, StringComparison.Ordinal))
                    return;

                HeroSuggestionsList.ItemsSource = merged;
                HeroSuggestionsPopup.IsOpen = merged.Count > 0;
            });
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    private Brush TryFindBrush(string key, Brush fallback)
        => UiShellHelper.GetResourceBrush(this, key, fallback);

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
        => UiShellHelper.FindAncestor<T>(current);
}
