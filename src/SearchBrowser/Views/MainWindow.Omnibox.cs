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
    #region Helium Unified Top Omnibox Implementation

    public void FocusTopOmnibox(string? initialText = null)
    {
        bool isTopBarMode = _app.Settings.LayoutMode == BrowserLayoutMode.TopBar;
        if (_activeTab?.IsNewTabPage == true && !isTopBarMode)
        {
            if (initialText != null)
                ActivePane()?.FocusNewTabAndType(initialText);
            else
                ActivePane()?.FocusContent();
            return;
        }

        if (_activeTab?.IsNewTabPage == true && TopOmniboxInput.IsKeyboardFocused && string.IsNullOrEmpty(initialText))
        {
            if (string.Equals(TopOmniboxInput.Text, _activeTab.Url, StringComparison.OrdinalIgnoreCase))
            {
                _isUpdatingOmniboxFromTab = true;
                try { TopOmniboxInput.Text = string.Empty; }
                finally { _isUpdatingOmniboxFromTab = false; }
            }
            else if (!string.IsNullOrEmpty(TopOmniboxInput.Text))
            {
                TopOmniboxInput.SelectAll();
            }

            var focusedPlaceholderVis = string.IsNullOrEmpty(TopOmniboxInput.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (TopOmniboxPlaceholder.Visibility != focusedPlaceholderVis)
                TopOmniboxPlaceholder.Visibility = focusedPlaceholderVis;
            var focusedClearVis = string.IsNullOrEmpty(TopOmniboxInput.Text) ? Visibility.Collapsed : Visibility.Visible;
            if (TopOmniboxClearBtn.Visibility != focusedClearVis)
                TopOmniboxClearBtn.Visibility = focusedClearVis;
            return;
        }

        if (!TopOmniboxInput.IsKeyboardFocused)
        {
            Win32WindowHelper.ReclaimWin32Focus(this);
        }

        _isUpdatingOmniboxFromTab = true;
        try
        {
            if (initialText != null)
            {
                var nextText = string.Equals(TopOmniboxInput.Text, _activeTab?.Url, StringComparison.OrdinalIgnoreCase)
                    ? initialText
                    : TopOmniboxInput.Text + initialText;
                if (TopOmniboxInput.Text != nextText)
                    TopOmniboxInput.Text = nextText;
            }
            else if (_activeTab != null && !_activeTab.IsNewTabPage)
            {
                if (TopOmniboxInput.Text != _activeTab.Url)
                    TopOmniboxInput.Text = _activeTab.Url;
                TopOmniboxInput.SelectAll();
            }
            else
            {
                if (string.Equals(TopOmniboxInput.Text, _activeTab?.Url, StringComparison.OrdinalIgnoreCase))
                    TopOmniboxInput.Text = string.Empty;
                else if (!string.IsNullOrEmpty(TopOmniboxInput.Text))
                    TopOmniboxInput.SelectAll();
            }
        }
        finally
        {
            _isUpdatingOmniboxFromTab = false;
        }

        var placeholderVis = string.IsNullOrEmpty(TopOmniboxInput.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (TopOmniboxPlaceholder.Visibility != placeholderVis)
            TopOmniboxPlaceholder.Visibility = placeholderVis;

        var clearBtnVis = string.IsNullOrEmpty(TopOmniboxInput.Text) ? Visibility.Collapsed : Visibility.Visible;
        if (TopOmniboxClearBtn.Visibility != clearBtnVis)
            TopOmniboxClearBtn.Visibility = clearBtnVis;

        if (!TopOmniboxInput.IsKeyboardFocused)
        {
            _suppressSelectAllOnFocus = initialText != null;
            try
            {
                TopOmniboxInput.Focus();
            }
            finally
            {
                _suppressSelectAllOnFocus = false;
            }
        }

        if (initialText != null)
        {
            TopOmniboxInput.CaretIndex = TopOmniboxInput.Text.Length;
            TopOmniboxInput.SelectionLength = 0;
        }

        if (!string.IsNullOrWhiteSpace(TopOmniboxInput.Text))
        {
            RebuildOmniboxSuggestions(TopOmniboxInput.Text);
        }
    }

    private void TopOmniboxInput_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!_isUpdatingOmniboxFromTab && _activeTab != null && !_activeTab.IsNewTabPage)
        {
            _isUpdatingOmniboxFromTab = true;
            try
            {
                TopOmniboxInput.Text = _activeTab.Url;
                if (!_suppressSelectAllOnFocus)
                    TopOmniboxInput.SelectAll();
            }
            finally
            {
                _isUpdatingOmniboxFromTab = false;
            }
        }
        else if (!_suppressSelectAllOnFocus)
        {
            TopOmniboxInput.SelectAll();
        }

        if (LoadingDot.Visibility != Visibility.Collapsed)
            LoadingDot.Visibility = Visibility.Collapsed;

        var placeholderVis = string.IsNullOrEmpty(TopOmniboxInput.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (TopOmniboxPlaceholder.Visibility != placeholderVis)
            TopOmniboxPlaceholder.Visibility = placeholderVis;

        var clearVis = string.IsNullOrEmpty(TopOmniboxInput.Text) ? Visibility.Collapsed : Visibility.Visible;
        if (TopOmniboxClearBtn.Visibility != clearVis)
            TopOmniboxClearBtn.Visibility = clearVis;

        if (!string.IsNullOrWhiteSpace(TopOmniboxInput.Text))
        {
            RebuildOmniboxSuggestions(TopOmniboxInput.Text);
        }
    }

    private void TopOmniboxInput_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        var newFocus = e.NewFocus as DependencyObject;
        bool isFocusInPopup = newFocus != null &&
                              (TopOmniboxPopup.IsKeyboardFocusWithin ||
                               TopOmniboxPopup.IsAncestorOf(newFocus) ||
                               FindAncestor<Popup>(newFocus) == TopOmniboxPopup);

        if (!isFocusInPopup)
        {
            TopOmniboxPopup.IsOpen = false;
            CancelOmniboxSuggestions();
            TopOmniboxClearBtn.Visibility = Visibility.Collapsed;
            UpdateActiveTabChrome();
        }
    }

    private void CancelOmniboxSuggestions()
    {
        _omniboxQueryGeneration++;
        _omniboxSuggestCts?.Cancel();
    }

    private AutofillMatch? FindBestAutofillCandidate(string query) =>
        SearchSuggestionService.FindBestAutofillCandidate(
            query,
            _app.Settings,
            _isPrivate,
            _app.History,
            _app.Bookmarks,
            _isPrivate ? new[] { _activeSpace } : _app.Session.Spaces);

    private void TopOmniboxInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool hasText = !string.IsNullOrEmpty(TopOmniboxInput.Text);
        var placeholderVis = hasText ? Visibility.Collapsed : Visibility.Visible;
        if (TopOmniboxPlaceholder.Visibility != placeholderVis)
            TopOmniboxPlaceholder.Visibility = placeholderVis;

        if (_isUpdatingOmniboxFromTab)
        {
            if (TopOmniboxClearBtn.Visibility != Visibility.Collapsed)
                TopOmniboxClearBtn.Visibility = Visibility.Collapsed;
            return;
        }

        var clearVis = hasText && TopOmniboxInput.IsKeyboardFocused ? Visibility.Visible : Visibility.Collapsed;
        if (TopOmniboxClearBtn.Visibility != clearVis)
            TopOmniboxClearBtn.Visibility = clearVis;

        if (_isAutofilling)
            return;

        if (LoadingDot.Visibility != Visibility.Collapsed)
            LoadingDot.Visibility = Visibility.Collapsed;

        if (!hasText)
        {
            CancelOmniboxSuggestions();
            if (TopOmniboxPopup.IsOpen)
                TopOmniboxPopup.IsOpen = false;
            TopOmniboxSuggestionsList.ItemsSource = null;
            return;
        }

        string fullText = TopOmniboxInput.Text;
        string typed = fullText;
        if (TopOmniboxInput.SelectionLength > 0 &&
            TopOmniboxInput.SelectionStart + TopOmniboxInput.SelectionLength == fullText.Length)
        {
            typed = fullText[..TopOmniboxInput.SelectionStart];
        }

        bool shouldAutofill = !_suppressAutofill &&
                              TopOmniboxInput.IsKeyboardFocused &&
                              !string.IsNullOrWhiteSpace(typed);
        _suppressAutofill = false;

        AutofillMatch? match = null;
        if (shouldAutofill)
        {
            match = FindBestAutofillCandidate(typed.Trim());
        }

        if (match != null &&
            match.CompletionText.StartsWith(typed, StringComparison.OrdinalIgnoreCase) &&
            match.CompletionText.Length > typed.Length)
        {
            var suffix = match.CompletionText[typed.Length..];
            var nextText = typed + suffix;
            _isAutofilling = true;
            try
            {
                if (!string.Equals(TopOmniboxInput.Text, nextText, StringComparison.Ordinal))
                    TopOmniboxInput.Text = nextText;
                TopOmniboxInput.Select(typed.Length, suffix.Length);
            }
            finally
            {
                _isAutofilling = false;
            }
        }

        RebuildOmniboxSuggestions(typed, match);
    }

    private void TopOmniboxInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                TopOmniboxPopup.IsOpen = false;
                CancelOmniboxSuggestions();
                UpdateActiveTabChrome();
                ActivePane()?.FocusContent();
                e.Handled = true;
                break;

            case Key.Back:
                if (TopOmniboxInput.SelectionLength > 0 &&
                    TopOmniboxInput.SelectionStart + TopOmniboxInput.SelectionLength == TopOmniboxInput.Text.Length)
                {
                    int start = TopOmniboxInput.SelectionStart;
                    _suppressAutofill = false;
                    _isAutofilling = true;
                    try
                    {
                        TopOmniboxInput.Text = TopOmniboxInput.Text[..start];
                        TopOmniboxInput.CaretIndex = start;
                    }
                    finally
                    {
                        _isAutofilling = false;
                    }
                    RebuildOmniboxSuggestions(TopOmniboxInput.Text, null);
                    e.Handled = true;
                    return;
                }
                _suppressAutofill = true;
                break;

            case Key.Delete:
                if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift &&
                    TopOmniboxPopup.IsOpen &&
                    TopOmniboxSuggestionsList.SelectedItem is OmniboxSuggestionItem { CanRemove: true } selItem)
                {
                    RemoveHistorySuggestion(selItem);
                    e.Handled = true;
                    return;
                }
                _suppressAutofill = true;
                break;

            case Key.Tab:
            case Key.Right:
                if (TopOmniboxInput.SelectionLength > 0 &&
                    TopOmniboxInput.SelectionStart + TopOmniboxInput.SelectionLength == TopOmniboxInput.Text.Length)
                {
                    TopOmniboxInput.CaretIndex = TopOmniboxInput.Text.Length;
                    TopOmniboxInput.SelectionLength = 0;
                    e.Handled = true;
                    return;
                }
                break;

            case Key.Down:
                e.Handled = true;
                if (TopOmniboxSuggestionsList.Items.Count > 0)
                {
                    if (!TopOmniboxPopup.IsOpen)
                    {
                        TopOmniboxPopup.IsOpen = true;
                        TopOmniboxSuggestionsList.SelectedIndex = 0;
                    }
                    else
                    {
                        int next = TopOmniboxSuggestionsList.SelectedIndex + 1;
                        TopOmniboxSuggestionsList.SelectedIndex = next >= TopOmniboxSuggestionsList.Items.Count ? 0 : next;
                    }
                    TopOmniboxSuggestionsList.ScrollIntoView(TopOmniboxSuggestionsList.SelectedItem);
                    UpdateInputFromSelectedItem();
                }
                break;

            case Key.Up:
                e.Handled = true;
                if (TopOmniboxSuggestionsList.Items.Count > 0 && TopOmniboxPopup.IsOpen)
                {
                    int prev = TopOmniboxSuggestionsList.SelectedIndex - 1;
                    TopOmniboxSuggestionsList.SelectedIndex = prev < 0 ? TopOmniboxSuggestionsList.Items.Count - 1 : prev;
                    TopOmniboxSuggestionsList.ScrollIntoView(TopOmniboxSuggestionsList.SelectedItem);
                    UpdateInputFromSelectedItem();
                }
                break;

            case Key.Enter:
                e.Handled = true;
                string? targetUrl = null;

                if (TopOmniboxPopup.IsOpen &&
                    TopOmniboxSuggestionsList.SelectedIndex >= 0 &&
                    TopOmniboxSuggestionsList.SelectedItem is OmniboxSuggestionItem selected &&
                    !string.IsNullOrWhiteSpace(selected.TargetUrl))
                {
                    targetUrl = selected.TargetUrl;
                }
                else if (TopOmniboxPopup.IsOpen &&
                         TopOmniboxSuggestionsList.Items.Count > 0 &&
                         TopOmniboxSuggestionsList.Items[0] is OmniboxSuggestionItem firstItem &&
                         !string.IsNullOrWhiteSpace(firstItem.TargetUrl))
                {
                    targetUrl = firstItem.TargetUrl;
                }
                else if (!string.IsNullOrWhiteSpace(TopOmniboxInput.Text))
                {
                    targetUrl = TopOmniboxInput.Text.Trim();
                }

                TopOmniboxPopup.IsOpen = false;
                CancelOmniboxSuggestions();

                if (!string.IsNullOrWhiteSpace(targetUrl))
                {
                    ExecuteOmniboxNavigation(targetUrl);
                }
                break;
        }
    }

    private void UpdateInputFromSelectedItem()
    {
        if (TopOmniboxSuggestionsList.SelectedItem is OmniboxSuggestionItem item)
        {
            _suppressAutofill = false;
            _isAutofilling = true;
            try
            {
                TopOmniboxInput.Text = !string.IsNullOrWhiteSpace(item.Title) ? item.Title : item.TargetUrl;
                TopOmniboxInput.CaretIndex = TopOmniboxInput.Text.Length;
                TopOmniboxInput.SelectionLength = 0;
            }
            finally
            {
                _isAutofilling = false;
            }
        }
    }

    private void TopOmniboxClearBtn_Click(object sender, RoutedEventArgs e)
    {
        _suppressAutofill = false;
        TopOmniboxInput.Text = string.Empty;
        CancelOmniboxSuggestions();
        TopOmniboxPopup.IsOpen = false;
        TopOmniboxSuggestionsList.ItemsSource = null;
        TopOmniboxPlaceholder.Visibility = Visibility.Visible;
        TopOmniboxClearBtn.Visibility = Visibility.Collapsed;
        TopOmniboxInput.Focus();
    }

    private void TopOmniboxSuggestionsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TopOmniboxSuggestionsList.SelectedItem is OmniboxSuggestionItem item)
        {
            TopOmniboxSuggestionsList.ScrollIntoView(item);
        }
    }

    private void TopOmniboxSuggestionsList_Click(object sender, MouseButtonEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        if (FindAncestor<Button>(source) != null)
            return;

        var item = FindAncestor<ListBoxItem>(source)?.DataContext as OmniboxSuggestionItem
                   ?? TopOmniboxSuggestionsList.SelectedItem as OmniboxSuggestionItem;

        if (item != null && !string.IsNullOrWhiteSpace(item.TargetUrl))
        {
            TopOmniboxPopup.IsOpen = false;
            ExecuteOmniboxNavigation(item.TargetUrl);
            e.Handled = true;
        }
    }

    private void RemoveOmniboxSuggestion_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: OmniboxSuggestionItem { CanRemove: true } item })
        {
            RemoveHistorySuggestion(item);
            e.Handled = true;
        }
    }

    private void RemoveHistorySuggestion(OmniboxSuggestionItem item)
    {
        if (_isPrivate)
            return;

        int prevIdx = TopOmniboxSuggestionsList.SelectedIndex;
        try { _app.RemoveHistoryVisits(h =>
            string.Equals(h.Url, item.TargetUrl, StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrWhiteSpace(item.Title) &&
             string.Equals(SearchSuggestionService.ExtractSearchQueryFromUrl(h.Url), item.Title, StringComparison.OrdinalIgnoreCase))); }
        catch (IOException) { SearchDialogWindow.ShowNotice(this, "History", "History deletion could not be saved. Retry from History."); }

        string fullText = TopOmniboxInput.Text;
        string typed = fullText;
        if (TopOmniboxInput.SelectionLength > 0 &&
            TopOmniboxInput.SelectionStart + TopOmniboxInput.SelectionLength == fullText.Length)
        {
            typed = fullText[..TopOmniboxInput.SelectionStart];
            _suppressAutofill = true;
            _isAutofilling = true;
            try
            {
                TopOmniboxInput.Text = typed;
                TopOmniboxInput.CaretIndex = typed.Length;
            }
            finally
            {
                _isAutofilling = false;
            }
        }

        RebuildOmniboxSuggestions(typed, null);
        if (TopOmniboxSuggestionsList.Items.Count > 0 && prevIdx >= 0)
        {
            TopOmniboxSuggestionsList.SelectedIndex = Math.Clamp(prevIdx, 0, TopOmniboxSuggestionsList.Items.Count - 1);
        }
        TopOmniboxPlaceholder.Visibility = string.IsNullOrEmpty(TopOmniboxInput.Text) ? Visibility.Visible : Visibility.Collapsed;
        TopOmniboxClearBtn.Visibility = string.IsNullOrEmpty(TopOmniboxInput.Text) ? Visibility.Collapsed : Visibility.Visible;
        if (!TopOmniboxInput.IsKeyboardFocused)
            TopOmniboxInput.Focus();
    }

    private void TopOmniboxBorder_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!TopOmniboxInput.IsKeyboardFocused)
            TopOmniboxInput.Focus();
        e.Handled = true;
    }

    private void TopOmniboxPopup_Opened(object? sender, EventArgs e)
    {
        TopOmniboxBorder.CornerRadius = new CornerRadius(10, 10, 0, 0);
        TopOmniboxBorder.BorderThickness = new Thickness(1, 1, 1, 0);
        TopOmniboxBorder.Padding = new Thickness(8, 0, 6, 1);
        if (TopOmniboxPopup.Child is UIElement child)
            AnimationHelper.AnimateEntrance(child, fromY: -5, fromScale: 0.985, ms: 130);
    }

    private void TopOmniboxPopup_Closed(object? sender, EventArgs e)
    {
        TopOmniboxBorder.ClearValue(Border.CornerRadiusProperty);
        TopOmniboxBorder.ClearValue(Border.BorderThicknessProperty);
        TopOmniboxBorder.ClearValue(Border.PaddingProperty);
    }

    private void RebuildOmniboxSuggestions(string rawQuery, AutofillMatch? topAutofillMatch = null)
    {
        CancelOmniboxSuggestions();
        long queryGeneration = _omniboxQueryGeneration;

        if (string.IsNullOrWhiteSpace(rawQuery))
        {
            TopOmniboxSuggestionsList.ItemsSource = null;
            TopOmniboxPopup.IsOpen = false;
            return;
        }

        var query = rawQuery.Trim();
        var items = new List<OmniboxSuggestionItem>();
        var seenTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var resolved = SearchEngineService.ResolveInput(query, _app.Settings);
        bool looksLikeUrl = SearchSuggestionService.IsLikelyNavigationInput(query, _app.Settings);

        // 1. If we have a Top Autofill Match (e.g. facebook.com for "fac"), promote it to index 0!
        if (topAutofillMatch != null)
        {
            items.Add(new OmniboxSuggestionItem
            {
                Icon = topAutofillMatch.IsSearchQuery ? "\uE721" : "\uE774",
                IconBrush = topAutofillMatch.IsSearchQuery
                    ? GetResourceBrush("TextSecondaryBrush", Brushes.SlateGray)
                    : GetResourceBrush("BadgeGreenBrush", Brushes.MediumSeaGreen),
                Title = topAutofillMatch.DisplayTitle,
                Subtitle = topAutofillMatch.Subtitle,
                TargetUrl = topAutofillMatch.TargetUrl,
                CanRemove = topAutofillMatch.FromHistory
            });
            seenTitles.Add(topAutofillMatch.DisplayTitle);
            seenUrls.Add(SearchSuggestionService.CanonicalizeUrlForDeduplication(topAutofillMatch.TargetUrl));
        }

        // 2. Add Search Engine or Direct URL action
        var primaryAction = new OmniboxSuggestionItem
        {
            Icon = looksLikeUrl ? "\uE774" : "\uE721",
            IconBrush = looksLikeUrl
                ? GetResourceBrush("BadgeGreenBrush", Brushes.MediumSeaGreen)
                : GetResourceBrush("TextSecondaryBrush", Brushes.SlateGray),
            Title = looksLikeUrl ? resolved : query,
            Subtitle = looksLikeUrl ? string.Empty : $"{_app.Settings.SearchEngine} Search",
            TargetUrl = resolved
        };

        if (seenTitles.Add(primaryAction.Title))
        {
            items.Add(primaryAction);
            seenUrls.Add(SearchSuggestionService.CanonicalizeUrlForDeduplication(primaryAction.TargetUrl));
        }
        else if (topAutofillMatch != null)
        {
            var searchTarget = SearchEngineService.BuildSearchUrl(query, _app.Settings);
            items.Add(new OmniboxSuggestionItem
            {
                Icon = "\uE721",
                IconBrush = GetResourceBrush("TextSecondaryBrush", Brushes.SlateGray),
                Title = query,
                Subtitle = $"{_app.Settings.SearchEngine} Search",
                TargetUrl = searchTarget
            });
        }

        // 3. Open tabs
        var tabSources = _isPrivate ? new[] { _activeSpace } : _app.Session.Spaces.ToArray();
        var tabMatches = tabSources
            .SelectMany(s => s.Tabs.Select(t => (Space: s, Tab: t)))
            .Where(x => !x.Tab.IsNewTabPage &&
                        ((x.Tab.Title?.Contains(query, StringComparison.OrdinalIgnoreCase) == true) ||
                         (x.Tab.Url?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)))
            .Take(3);

        foreach (var (space, tab) in tabMatches)
        {
            var cleanT = SearchSuggestionService.CleanSuggestionTitle(string.IsNullOrWhiteSpace(tab.Title) ? tab.DisplayHost : tab.Title);
            var cleanSub = SearchSuggestionService.CleanDisplayUrl(tab.Url);
            var canonicalTabUrl = SearchSuggestionService.CanonicalizeUrlForDeduplication(tab.Url);
            if (!seenUrls.Contains(canonicalTabUrl) && seenTitles.Add(cleanT))
            {
                seenUrls.Add(canonicalTabUrl);
                items.Add(new OmniboxSuggestionItem
                {
                    Icon = tab.IsPinned ? "\uE735" : "\uE7C3",
                    IconBrush = GetResourceBrush("FocusRingBrush", Brushes.CornflowerBlue),
                    Title = cleanT,
                    Subtitle = cleanSub,
                    TargetUrl = tab.Url
                });
            }
        }

        // 4. Bookmarks
        var bookmarkMatches = _app.Bookmarks
            .Where(b => !string.IsNullOrWhiteSpace(b.Url) &&
                        ((b.Title?.Contains(query, StringComparison.OrdinalIgnoreCase) == true) ||
                         b.Url.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .Take(3);

        foreach (var bm in bookmarkMatches)
        {
            var cleanT = SearchSuggestionService.CleanSuggestionTitle(string.IsNullOrWhiteSpace(bm.Title) ? bm.Url : bm.Title);
            var cleanSub = SearchSuggestionService.CleanDisplayUrl(bm.Url);
            var canonicalBmUrl = SearchSuggestionService.CanonicalizeUrlForDeduplication(bm.Url);
            if (!seenUrls.Contains(canonicalBmUrl) && seenTitles.Add(cleanT))
            {
                seenUrls.Add(canonicalBmUrl);
                items.Add(new OmniboxSuggestionItem
                {
                    Icon = "\uE734",
                    IconBrush = GetResourceBrush("FocusRingBrush", Brushes.Goldenrod),
                    Title = cleanT,
                    Subtitle = cleanSub,
                    TargetUrl = bm.Url
                });
            }
        }

        // 5. History (filter noisy auth/verification URLs and duplicates; _app.History is newest-first)
        if (!_isPrivate)
        {
            int addedHistory = 0;
            foreach (var h in _app.History)
            {
                if (string.IsNullOrWhiteSpace(h.Url) ||
                    h.Url.StartsWith("search://", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                bool matches = (h.Title?.Contains(query, StringComparison.OrdinalIgnoreCase) == true) ||
                               h.Url.Contains(query, StringComparison.OrdinalIgnoreCase);
                if (!matches || SearchSuggestionService.IsNoisyAuthUrl(h.Url))
                    continue;

                var cleanT = SearchSuggestionService.CleanSuggestionTitle(string.IsNullOrWhiteSpace(h.Title) ? h.Url : h.Title);
                var cleanSub = SearchSuggestionService.CleanDisplayUrl(h.Url);
                var canonicalHistoryUrl = SearchSuggestionService.CanonicalizeUrlForDeduplication(h.Url);

                if (seenUrls.Contains(canonicalHistoryUrl) || !seenTitles.Add(cleanT))
                    continue;

                seenUrls.Add(canonicalHistoryUrl);
                items.Add(new OmniboxSuggestionItem
                {
                    Icon = "\uE81C",
                    IconBrush = GetResourceBrush("TextMutedBrush", Brushes.SlateGray),
                    Title = cleanT,
                    Subtitle = cleanSub,
                    TargetUrl = h.Url,
                    CanRemove = true
                });
                addedHistory++;
                if (addedHistory >= 4) break;
            }
        }

        TopOmniboxSuggestionsList.ItemsSource = items;
        if (items.Count > 0)
        {
            TopOmniboxSuggestionsList.SelectedIndex = topAutofillMatch != null ? 0 : -1;
            TopOmniboxPopup.IsOpen = true;
        }
        else
        {
            TopOmniboxPopup.IsOpen = false;
        }

        if (SearchSuggestionService.ShouldQueryRemoteSuggestions(query, _app.Settings, _isPrivate))
        {
            var cts = new CancellationTokenSource();
            _omniboxSuggestCts = cts;
            _ = FetchRemoteOmniboxSuggestionsAsync(query, queryGeneration, items, cts.Token);
        }
    }

    private async Task FetchRemoteOmniboxSuggestionsAsync(string query, long generation, List<OmniboxSuggestionItem> baseItems, CancellationToken ct)
    {
        try
        {
            await Task.Delay(150, ct);
            if (ct.IsCancellationRequested || _isClosing || generation != _omniboxQueryGeneration)
                return;

            var suggestions = await SearchSuggestionService.FetchSuggestionsAsync(query, _app.Settings, ct, isPrivate: _isPrivate);
            if (ct.IsCancellationRequested || _isClosing || generation != _omniboxQueryGeneration || suggestions.Count == 0)
                return;

            if (!string.Equals(TopOmniboxInput.Text.Trim(), query, StringComparison.Ordinal))
                return;

            var merged = new List<OmniboxSuggestionItem>(baseItems);
            var seenTitles = new HashSet<string>(merged.Select(m => m.Title), StringComparer.OrdinalIgnoreCase);

            foreach (var s in suggestions)
            {
                if (!seenTitles.Add(s) || string.Equals(s, query, StringComparison.OrdinalIgnoreCase))
                    continue;

                var target = SearchEngineService.BuildSearchUrl(s, _app.Settings);
                merged.Add(new OmniboxSuggestionItem
                {
                    Icon = "\uE721",
                    IconBrush = GetResourceBrush("TextMutedBrush", Brushes.SlateGray),
                    Title = s,
                    Subtitle = string.Empty,
                    TargetUrl = target
                });
            }

            int prevIdx = TopOmniboxSuggestionsList.SelectedIndex;
            TopOmniboxSuggestionsList.ItemsSource = merged;
            if (merged.Count > 0)
            {
                TopOmniboxSuggestionsList.SelectedIndex = prevIdx >= 0 ? Math.Clamp(prevIdx, 0, merged.Count - 1) : -1;
                TopOmniboxPopup.IsOpen = true;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _app.Storage.LogError("OmniboxSuggest", ex);
        }
    }

    private void ExecuteOmniboxNavigation(string? explicitUrl = null)
    {
        TopOmniboxPopup.IsOpen = false;
        CancelOmniboxSuggestions();

        var input = explicitUrl ?? TopOmniboxInput.Text;
        if (string.IsNullOrWhiteSpace(input))
            return;

        var trimmed = input.Trim();

        if (_activeTab != null)
        {
            NavigateTab(_activeTab, trimmed);
        }
        else
        {
            OpenNewTab(trimmed, switchToTab: true);
        }

        if (_activeTab?.IsNewTabPage == true && _app.Settings.LayoutMode == BrowserLayoutMode.TopBar)
        {
            FocusTopOmnibox();
        }
        else
        {
            ActivePane()?.FocusContent();
        }
    }

    #endregion
}
