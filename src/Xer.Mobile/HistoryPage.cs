using System.Collections.ObjectModel;
using SearchBrowser.Models;
using Xer.Mobile.Controls;
using Xer.Mobile.Services;

namespace Xer.Mobile;

public sealed class HistoryRow(HistoryEntry entry, ImageSource? favicon)
{
    public HistoryEntry Visit { get; } = entry;
    public string Title => string.IsNullOrWhiteSpace(Visit.Title) ? Host : Visit.Title;
    public string Host => MobileHistoryRepository.Host(Visit.Url);
    public ImageSource? Favicon { get; } = favicon;
}
public sealed class HistoryGroup(string title, DateTime date) : ObservableCollection<HistoryRow>
{
    public string Title { get; } = title;
    public DateTime Date { get; } = date;
}

/// <summary>A standalone, paged normal-history destination; it never reads private navigation state.</summary>
public sealed class HistoryPage : ContentPage
{
    private readonly MobileBrowserState _state;
    private readonly XerModalHost _modal = new();
    private readonly ObservableCollection<HistoryGroup> _groups = [];
    private readonly CollectionView _list;
    private readonly Entry _search;
    private readonly Grid _searchRow;
    private readonly Button _delete;
    private readonly Label _message;
    private readonly Button _retry;
    private readonly Button _clear;
    private readonly ActivityIndicator _loading;
    private readonly Grid _body;
    private readonly Grid _storageErrorRow;
    private readonly Label _storageErrorText;
    private CancellationTokenSource? _query;
    private IDispatcherTimer? _dateTimer;
    private int _offset;
    private int _total;
    private int _unfilteredTotal;
    private bool _fetching;
    private bool _deleting;
    private bool _appeared;
    private bool _openingUrl;
    private bool _privacyAccepted;
    private readonly string? _privateReturn;
    private long _generation;
    private string _dateContext = "";

    public HistoryPage(MobileBrowserState state)
    {
        _state = state;
        _privateReturn = state.IsTabPrivate(state.ActiveTab.Id) ? state.ActiveTab.Id : null;
        NavigationPage.SetHasNavigationBar(this, false);
        SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.Container);
        SetDynamicResource(BackgroundColorProperty, "BgCanvasColor");
        var header = new XerPageHeader { Title = "History" };
        header.BackClicked += async (_, _) => await Navigation.PopAsync();
        var searchButton = new XerIconButton { IconKind = XerIconKind.Search };
        SemanticProperties.SetDescription(searchButton, "Search history");
        header.TrailingContent = searchButton;
        _search = new Entry { Placeholder = "Search history", FontSize = 15, ReturnType = ReturnType.Search };
        _search.SetDynamicResource(Entry.TextColorProperty, "TextPrimaryColor");
        _search.SetDynamicResource(Entry.PlaceholderColorProperty, "TextMutedColor");
        _search.TextChanged += (_, _) => { if (_appeared) StartQuery(debounce: true); };
        _search.Completed += (_, _) => { MobileKeyboard.Dismiss(_search); StartQuery(); };
        var exit = new XerIconButton { IconKind = XerIconKind.Close };
        SemanticProperties.SetDescription(exit, "Clear and exit history search");
        _searchRow = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, Padding = new Thickness(16, 0), IsVisible = false };
        _searchRow.Add(_search, 0, 0); _searchRow.Add(exit, 1, 0);
        exit.Clicked += (_, _) => { MobileKeyboard.Dismiss(_search); _searchRow.IsVisible = false; _search.Text = ""; StartQuery(); };
        searchButton.Clicked += (_, _) => { _searchRow.IsVisible = true; _search.Focus(); };
        _delete = XerUi.CreateButton("Delete browsing data...", XerButtonVariant.Secondary);
        _delete.BackgroundColor = Colors.Transparent; _delete.BorderWidth = 0;
        _delete.HorizontalOptions = LayoutOptions.Start;
        _delete.Clicked += DeleteRange;
        _message = new Label { FontSize = 15, HorizontalTextAlignment = TextAlignment.Center, Margin = 24 };
        _message.SetDynamicResource(Label.TextColorProperty, "TextSecondaryColor");
        _retry = XerUi.CreateButton("Retry", XerButtonVariant.Secondary);
        _retry.Clicked += async (_, _) => { await _state.RefreshHistoryAsync(reload: true); StartQuery(); };
        _clear = XerUi.CreateButton("Clear search", XerButtonVariant.Secondary);
        _clear.Clicked += (_, _) => _search.Text = "";
        _loading = new ActivityIndicator { IsVisible = false, IsRunning = false, HorizontalOptions = LayoutOptions.Center };
        _loading.SetDynamicResource(ActivityIndicator.ColorProperty, "TextPrimaryColor");
        var empty = new VerticalStackLayout { VerticalOptions = LayoutOptions.Center, HorizontalOptions = LayoutOptions.Center, Spacing = 8 };
        empty.Add(_loading); empty.Add(_message); empty.Add(_retry); empty.Add(_clear);
        _list = new CollectionView { ItemsSource = _groups, IsGrouped = true, SelectionMode = SelectionMode.None,
            RemainingItemsThreshold = 10, ItemSizingStrategy = ItemSizingStrategy.MeasureAllItems };
        _list.ItemsLayout = new LinearItemsLayout(ItemsLayoutOrientation.Vertical);
        _list.RemainingItemsThresholdReached += async (_, _) => await LoadPageAsync(false, _generation, _query?.Token ?? default);
        _list.GroupHeaderTemplate = new DataTemplate(() =>
        {
            var label = new Label { FontSize = 14, FontAttributes = FontAttributes.Bold, Margin = new Thickness(16, 20, 16, 8) };
            label.SetBinding(Label.TextProperty, nameof(HistoryGroup.Title)); label.SetDynamicResource(Label.TextColorProperty, "TextPrimaryColor");
            return label;
        });
        _list.ItemTemplate = new DataTemplate(CreateRow);
        _storageErrorText = new Label { FontSize = 13, LineBreakMode = LineBreakMode.WordWrap, VerticalOptions = LayoutOptions.Center };
        _storageErrorText.SetDynamicResource(Label.TextColorProperty, "DangerColor");
        var storageRetry = XerUi.CreateButton("Retry", XerButtonVariant.Secondary);
        storageRetry.Clicked += async (_, _) => { await _state.RefreshHistoryAsync(reload: true); StartQuery(); };
        _storageErrorRow = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 8, Padding = new Thickness(16, 0, 16, 8), IsVisible = false };
        _storageErrorRow.Add(_storageErrorText, 0, 0); _storageErrorRow.Add(storageRetry, 1, 0);
        _body = new Grid { RowDefinitions = { new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star) } };
        _body.Add(_delete, 0, 0); _body.Add(_storageErrorRow, 0, 1); _body.Add(_list, 0, 2); _body.Add(empty, 0, 2);
        _list.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(IsVisible)) empty.IsVisible = !_list.IsVisible; };
        _body.IsVisible = _privateReturn == null;
        var root = new Grid { RowDefinitions = { new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star) } };
        root.Add(header, 0, 0); root.Add(_searchRow, 0, 1); root.Add(_body, 0, 2);
        root.Add(_modal); Grid.SetRowSpan(_modal, 3); Content = root;
    }
    private View CreateRow()
    {
        var grid = new Grid { ColumnDefinitions = { new(32), new(GridLength.Star), new(48), new(48) }, Padding = new Thickness(16, 2, 4, 2), ColumnSpacing = 8, MinimumHeightRequest = 72 };
        var icon = new Grid { WidthRequest = 28, HeightRequest = 28, VerticalOptions = LayoutOptions.Center };
        var fallback = new XerIcon { Kind = XerIconKind.Globe, IconSize = 20 };
        fallback.SetDynamicResource(XerIcon.TintColorProperty, "TextMutedColor");
        icon.Add(fallback);
        var image = new Image { Aspect = Aspect.AspectFit, WidthRequest = 24, HeightRequest = 24 };
        image.SetBinding(Image.SourceProperty, nameof(HistoryRow.Favicon)); icon.Add(image); grid.Add(icon, 0, 0);
        var text = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
        var title = new Label { FontSize = 15, MaxLines = 2, LineBreakMode = LineBreakMode.TailTruncation };
        title.SetBinding(Label.TextProperty, nameof(HistoryRow.Title)); title.SetDynamicResource(Label.TextColorProperty, "TextPrimaryColor");
        var host = new Label { FontSize = 13, LineBreakMode = LineBreakMode.TailTruncation };
        host.SetBinding(Label.TextProperty, nameof(HistoryRow.Host)); host.SetDynamicResource(Label.TextColorProperty, "TextMutedColor");
        text.Add(title); text.Add(host); grid.Add(text, 1, 0);
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (sender, _) => { if ((sender as BindableObject)?.BindingContext is HistoryRow row) await OpenAsync(row.Visit.Url, false); };
        text.GestureRecognizers.Add(tap);
        var menu = new XerIconButton { IconKind = XerIconKind.MoreVertical };
        SemanticProperties.SetDescription(menu, "Visit actions");
        menu.Clicked += RowActions; grid.Add(menu, 2, 0);
        var remove = new XerIconButton { IconKind = XerIconKind.Close };
        SemanticProperties.SetDescription(remove, "Delete this visit");
        remove.Clicked += async (sender, _) => { if ((sender as BindableObject)?.BindingContext is HistoryRow row) await DeleteVisitAsync(row.Visit); };
        grid.Add(remove, 3, 0); return grid;
    }
    protected override async void OnAppearing()
    {
        base.OnAppearing(); _appeared = true;
        if (_privateReturn != null && !_privacyAccepted)
        {
            _privacyAccepted = await _modal.ShowConfirmAsync("Normal browsing history", "History contains only normal browsing visits. Open normal history? Going back returns to your private tab.", "Open history", "Cancel");
            if (!_appeared) return;
            if (!_privacyAccepted) { await Navigation.PopAsync(); return; }
            _state.SwitchSpace(_state.CurrentSpace.Id); _body.IsVisible = true;
        }
        _state.HistoryChanged += HistoryChanged;
        StartQuery();
        _dateContext = DateContext();
        _dateTimer ??= Dispatcher.CreateTimer(); _dateTimer.Interval = TimeSpan.FromSeconds(30);
        _dateTimer.Tick += DateTick; _dateTimer.Start();
    }
    protected override void OnDisappearing()
    {
        _appeared = false; _state.HistoryChanged -= HistoryChanged;
        _query?.Cancel(); _query?.Dispose(); _query = null;
        if (_dateTimer != null) { _dateTimer.Stop(); _dateTimer.Tick -= DateTick; }
        _groups.Clear(); _modal.Dismiss();
        if (!_openingUrl && _privateReturn != null && _state.FindTab(_privateReturn) != null) _state.SelectTab(_privateReturn);
        base.OnDisappearing();
    }
    protected override bool OnBackButtonPressed() => _modal.DismissIfOpen() || base.OnBackButtonPressed();
    private static string DateContext() => DateTime.Now.Date.ToString("O") + TimeZoneInfo.Local.GetUtcOffset(DateTime.Now);
    private void DateTick(object? sender, EventArgs e) { var context = DateContext(); if (context != _dateContext) { _dateContext = context; StartQuery(); } }
    private void HistoryChanged() { if (_appeared) StartQuery(); }
    public void RefreshOnResume() { if (_appeared) { _dateContext = DateContext(); StartQuery(); } }
    private void StartQuery(bool debounce = false)
    {
        _storageErrorRow.IsVisible = _state.HistoryError != null;
        _storageErrorText.Text = _state.HistoryError ?? "";
        _query?.Cancel(); _query?.Dispose(); _query = new();
        long generation = ++_generation; _fetching = false;
        _ = BeginQueryAsync(generation, debounce, _query.Token);
    }
    private async Task BeginQueryAsync(long generation, bool debounce, CancellationToken token)
    {
        try { if (debounce) await Task.Delay(200, token); await LoadPageAsync(true, generation, token); }
        catch (OperationCanceledException) { }
    }
    private async Task LoadPageAsync(bool reset, long generation, CancellationToken token)
    {
        if (generation != _generation || token.IsCancellationRequested || _fetching || !_appeared || (!reset && _offset >= _total)) return;
        _fetching = true;
        if (reset) { _list.IsVisible = false; _message.Text = "Loading history..."; _retry.IsVisible = false; _clear.IsVisible = false; _loading.IsVisible = _loading.IsRunning = true; }
        try
        {
            var page = await _state.HistoryRepository.QueryAsync(_search.Text, reset ? 0 : _offset, 50, token);
            token.ThrowIfCancellationRequested(); if (generation != _generation) return;
            if (reset) { _groups.Clear(); _offset = 0; }
            _total = page.Total;
            foreach (var entry in page.Items)
            {
                var date = entry.VisitedUtc.ToLocalTime().Date;
                var group = _groups.LastOrDefault();
                if (group == null || group.Date != date) { group = new(MobileHistoryRepository.DateHeading(date, DateTime.Now), date); _groups.Add(group); }
                group.Add(new(entry, MobileImageSource.Favicon(_state.Previews, entry.Url)));
            }
            _offset += page.Items.Count;
            _list.IsVisible = _offset > 0;
            _message.Text = string.IsNullOrWhiteSpace(_search.Text) ? "No browsing history\nVisited non-private pages appear here." : "No matching history";
            _clear.IsVisible = _total == 0 && !string.IsNullOrWhiteSpace(_search.Text);
            var unfiltered = await _state.HistoryRepository.QueryAsync("", 0, 1, token);
            token.ThrowIfCancellationRequested();
            if (generation != _generation || !_appeared) return;
            _unfilteredTotal = unfiltered.Total;
            _delete.IsEnabled = _unfilteredTotal > 0 && !_deleting;
            if (_state.HistoryError != null && _offset == 0) { _message.Text = _state.HistoryError; _retry.IsVisible = true; }
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (generation == _generation && _appeared) { _list.IsVisible = false; _message.Text = "Couldn't load history"; _retry.IsVisible = true; _clear.IsVisible = false; _delete.IsEnabled = false; }
        }
        finally { if (generation == _generation) { _fetching = false; _loading.IsRunning = _loading.IsVisible = false; } }
    }
    private async Task OpenAsync(string url, bool newTab)
    {
        _openingUrl = true;
        if (_state.IsTabPrivate(_state.ActiveTab.Id)) _state.SwitchSpace(_state.CurrentSpace.Id);
        if (newTab) _state.OpenNewTab(url); else _state.NavigateInput(url);
        await Navigation.PopToRootAsync();
    }
    private async void RowActions(object? sender, EventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is not HistoryRow row) return;
        var action = await _modal.ShowSelectionAsync("Visit actions", ["Open in new tab", "Copy link", "Delete visit"], "");
        if (action == "Open in new tab") await OpenAsync(row.Visit.Url, true);
        else if (action == "Copy link") await Clipboard.Default.SetTextAsync(row.Visit.Url);
        else if (action == "Delete visit") await DeleteVisitAsync(row.Visit);
    }
    private async Task DeleteVisitAsync(HistoryEntry entry)
    {
        if (_deleting || !await _modal.ShowConfirmAsync("Delete visit", $"Remove this visit to {MobileHistoryRepository.Host(entry.Url)} from browsing history?", "Delete", "Cancel", isDestructive: true)) return;
        await DeleteAsync(entry.Id, null);
    }
    private async void DeleteRange(object? sender, EventArgs e)
    {
        if (_deleting) return;
        string[] ranges = ["Last hour", "Last 24 hours", "Last 7 days", "Last 4 weeks", "All time"];
        var selected = await _modal.ShowSelectionAsync("Delete browsing history", ranges, "Last hour");
        int index = Array.IndexOf(ranges, selected); if (index < 0) return;
        DateTime? since = index switch { 0 => DateTime.UtcNow.AddHours(-1), 1 => DateTime.UtcNow.AddDays(-1), 2 => DateTime.UtcNow.AddDays(-7), 3 => DateTime.UtcNow.AddDays(-28), _ => null };
        if (await _modal.ShowConfirmAsync("Delete browsing history", $"Delete {selected!.ToLowerInvariant()} of normal browsing history on this device? Cookies, cache, passwords and bookmarks stay unchanged.", "Delete history", "Cancel", isDestructive: true)) await DeleteAsync(null, since);
    }
    private async Task DeleteAsync(string? id, DateTime? since)
    {
        if (_deleting) return;
        _deleting = true; _delete.IsEnabled = false; _list.IsEnabled = false;
        try { await _state.DeleteHistoryAsync(id, since); StartQuery(); }
        catch (Exception) { await _modal.ShowAlertAsync("Couldn't delete history", "The stored history was not changed. Check available storage and retry."); }
        finally { _deleting = false; _list.IsEnabled = true; _delete.IsEnabled = _unfilteredTotal > 0; StartQuery(); }
    }
}
