using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using SearchBrowser.Models;
using Xer.Mobile.Controls;
using Xer.Mobile.Services;

namespace Xer.Mobile;

public sealed class MobileTabCard : ObservableObject, IDisposable
{
    private readonly MobileBrowserState _state;
    public BrowserTab Tab { get; }
    private ImageSource? _preview;
    private ImageSource? _favicon;
    public ImageSource? Preview { get => _preview; private set => SetProperty(ref _preview, value); }
    public ImageSource? Favicon { get => _favicon; private set => SetProperty(ref _favicon, value); }
    public double PreviewHeight { get; private set; } = 180;
    public XerIconKind PlaceholderIcon => _state.IsTabPrivate(Tab.Id) ? XerIconKind.EyeOff : XerIconKind.Globe;
    public string PreviewStatus => _state.IsTabPrivate(Tab.Id) ? "Private preview hidden" : Tab.IsLoading ? "Loading page..."
        : Tab.IsNewTabPage ? "New Tab" : Tab.IsSleeping ? "Suspended - preview unavailable" : "Preview unavailable";

    public MobileTabCard(MobileBrowserState state, BrowserTab tab)
    {
        _state = state; Tab = tab;
        Tab.PropertyChanged += TabChanged;
        RefreshImages();
    }
    private void TabChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BrowserTab.IsLoading) or nameof(BrowserTab.Url) or nameof(BrowserTab.IsSleeping))
            OnPropertyChanged(nameof(PreviewStatus));
    }
    public void SetLayout(double height)
    {
        if (PreviewHeight == height) return;
        PreviewHeight = height;
        OnPropertyChanged(nameof(PreviewHeight));
    }
    public void RefreshImages()
    {
        if (_state.IsTabPrivate(Tab.Id)) { Preview = null; Favicon = null; return; }
        Preview = MobileImageSource.FromCache(_state.Previews, Tab.Id, _state.Navigations.Revision(Tab.Id));
        Favicon = MobileImageSource.Favicon(_state.Previews, Tab.Url);
    }
    public void Dispose() { Tab.PropertyChanged -= TabChanged; Preview = null; Favicon = null; }
}

internal static class MobileImageSource
{
    public static ImageSource? FromCache(MobilePreviewCache cache, string key, long revision)
    {
        if (cache.Get(key, revision) == null) return null;
        // The source retains a key, never the evicted screenshot bytes. Decode happens only for realized rows.
        return ImageSource.FromStream(() => cache.Get(key, revision) is { } bytes ? new MemoryStream(bytes, writable: false) : Stream.Null);
    }
    public static ImageSource? Favicon(MobilePreviewCache cache, string url) => FromCache(cache, "icon:" + MobileHistoryRepository.Host(url), 0);
}

public partial class TabsSpacesPage : ContentPage
{
    private readonly MobileBrowserState _state;
    private readonly ObservableCollection<MobileTabCard> _cards = [];
    private readonly Dictionary<string, MobileTabCard> _cardById = new(StringComparer.Ordinal);
    private bool _privateMode;
    private string _scopeId = "";
    private bool _observing;
    private readonly string _originTabId;
    private bool _selectedTab;
    private bool _leaving;

    public TabsSpacesPage(MobileBrowserState state)
    {
        InitializeComponent(); _state = state;
        _originTabId = state.ActiveTab.Id;
        _privateMode = state.IsTabPrivate(state.ActiveTab.Id);
        TabsList.ItemsSource = _cards;
        TabSearch.SearchButtonPressed += (_, _) => MobileKeyboard.Dismiss(TabSearch);
        SizeChanged += (_, _) => UpdateLayout();
    }
    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (!_observing) { _state.SessionLayoutChanged += Refresh; _state.Previews.Changed += PreviewChanged; _observing = true; }
        Refresh(); _state.RequestPreviewCapture();
    }
    protected override void OnDisappearing()
    {
        if (_observing) { _state.SessionLayoutChanged -= Refresh; _state.Previews.Changed -= PreviewChanged; _observing = false; }
        foreach (var card in _cardById.Values) card.Dispose();
        _cardById.Clear(); _cards.Clear();
        if (!_selectedTab && _state.FindTab(_originTabId) is { } origin && origin.SpaceId == _state.CurrentSpace.Id && _state.ActiveTab.Id != _originTabId) _state.SelectTab(_originTabId);
        base.OnDisappearing();
    }
    protected override bool OnBackButtonPressed() => ModalHost.DismissIfOpen() || base.OnBackButtonPressed();

    private void Refresh()
    {
        if (!MainThread.IsMainThread) { MainThread.BeginInvokeOnMainThread(() => { if (_observing) Refresh(); }); return; }
        if (_scopeId != _state.CurrentSpace.Id)
        {
            _scopeId = _state.CurrentSpace.Id;
            foreach (var old in _cardById.Values) old.Dispose();
            _cardById.Clear(); _cards.Clear();
            TabSearch.Text = "";
        }
        var all = _state.AllTabs.Where(t => t.SpaceId == _scopeId).ToArray();
        NormalMode.Text = _privateMode ? "Tabs" : $"Tabs {all.Count(t => !_state.IsTabPrivate(t.Id))}";
        PrivateMode.Text = _privateMode ? $"Private {all.Count(t => _state.IsTabPrivate(t.Id))}" : "Private";
        StyleMode(NormalMode, !_privateMode); StyleMode(PrivateMode, _privateMode);
        var tabs = MobileTabQuery.Filter(all, _state.IsTabPrivate, _privateMode, _scopeId, false, TabSearch.Text).ToArray();
        var wanted = all.Where(t => _state.IsTabPrivate(t.Id) == _privateMode).Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var removed in _cardById.Keys.Where(id => !wanted.Contains(id)).ToArray())
        {
            var card = _cardById[removed]; _cards.Remove(card); card.Dispose(); _cardById.Remove(removed);
        }
        var visibleIds = tabs.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var hidden in _cards.Where(c => !visibleIds.Contains(c.Tab.Id)).ToArray()) _cards.Remove(hidden);
        for (int i = 0; i < tabs.Length; i++)
        {
            if (!_cardById.TryGetValue(tabs[i].Id, out var card)) { card = new(_state, tabs[i]); _cardById.Add(tabs[i].Id, card); }
            if (i < _cards.Count && ReferenceEquals(_cards[i], card)) continue;
            _cards.Remove(card); _cards.Insert(i, card);
        }
        EmptyText.Text = !string.IsNullOrWhiteSpace(TabSearch.Text) ? "No matching tabs" : "No open tabs";
        UpdateLayout();
    }
    private static void StyleMode(Button button, bool selected)
    {
        button.SetDynamicResource(Button.BackgroundColorProperty, selected ? "BgHoverColor" : "BgCardColor");
        button.SetDynamicResource(Button.TextColorProperty, "TextPrimaryColor");
        button.FontAttributes = selected ? FontAttributes.Bold : FontAttributes.None;
        SemanticProperties.SetDescription(button, button.Text + (selected ? ", selected" : ""));
    }
    private void UpdateLayout()
    {
        if (TabsList == null) return;
        int columns = Width <= Height ? 2 : Math.Clamp((int)((Width - 24) / 180), 2, 4);
        if (TabsList.ItemsLayout is not GridItemsLayout layout || layout.Span != columns)
            TabsList.ItemsLayout = new GridItemsLayout(columns, ItemsLayoutOrientation.Vertical) { HorizontalItemSpacing = 10, VerticalItemSpacing = 12 };
        double cardWidth = Math.Max(120, (Width - 24 - (columns - 1) * 10) / columns);
        foreach (var card in _cards) card.SetLayout(Math.Min(400, cardWidth * 4 / 3));
    }
    private void PreviewChanged(string key) => MainThread.BeginInvokeOnMainThread(() =>
    {
        if (!_observing) return;
        if (_cardById.TryGetValue(key, out var card)) card.RefreshImages();
        else if (key.StartsWith("icon:", StringComparison.Ordinal))
            foreach (var row in _cards.Where(c => "icon:" + MobileHistoryRepository.Host(c.Tab.Url) == key)) row.RefreshImages();
    });
    private void NormalMode_Clicked(object? sender, EventArgs e) { _privateMode = false; Refresh(); }
    private void PrivateMode_Clicked(object? sender, EventArgs e) { _privateMode = true; Refresh(); }
    private void Search_TextChanged(object? sender, TextChangedEventArgs e) { if (_state != null) Refresh(); }
    private async void Back_Clicked(object? sender, EventArgs e) => await LeaveAsync();
    private async Task LeaveAsync(Action? selectTab = null)
    {
        if (_leaving || Navigation.NavigationStack.LastOrDefault() != this) return;
        _leaving = true;
        bool previousSelection = _selectedTab;
        try
        {
            if (selectTab != null) { _selectedTab = true; selectTab(); }
            await Navigation.PopAsync();
        }
        catch
        {
            _selectedTab = previousSelection;
            await ModalHost.ShowAlertAsync("Unable to return to browser", "Please try again.");
        }
        finally { _leaving = false; }
    }
    private async void TabCard_Tapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is BrowserTab tab && IsInScope(tab)) await LeaveAsync(() => _state.SelectTab(tab.Id));
    }
    private void CloseTab_Clicked(object? sender, EventArgs e) { if (sender is XerIconButton { CommandParameter: BrowserTab tab } && IsInScope(tab)) _state.CloseTab(tab.Id); }
    private async void NewTab_Clicked(object? sender, EventArgs e) => await LeaveAsync(() => _state.OpenNewTab(isPrivate: _privateMode));
    private async void TabCard_LongPressed(object? sender, EventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is MobileTabCard card) await ShowTabActionsAsync(card.Tab);
    }
    private async Task ShowTabActionsAsync(BrowserTab tab)
    {
        if (!IsInScope(tab)) return;
        var actions = new List<string> { "Page address", "Copy address", "Duplicate tab", "Move earlier", "Move later", "Close tab" };
        if (!_state.IsTabPrivate(tab.Id) && _state.Session.Spaces.Count > 1) actions.Insert(1, "Move to space");
        var action = await ModalHost.ShowSelectionAsync("Tab actions", actions.ToArray(), "");
        if (!IsInScope(tab)) return;
        if (action == "Page address") await ModalHost.ShowAlertAsync(tab.Title, tab.Url);
        else if (action == "Copy address") await Clipboard.Default.SetTextAsync(tab.Url);
        else if (action == "Close tab") _state.CloseTab(tab.Id);
        else if (action == "Duplicate tab") _state.OpenNewTab(tab.Url, _state.IsTabPrivate(tab.Id), activate: false);
        else if (action == "Move to space")
        {
            var spaces = _state.Session.Spaces.Where(s => s.Id != tab.SpaceId).ToArray();
            var names = spaces.Select((s, i) => $"{i + 1}. {s.Name}").ToArray();
            var picked = await ModalHost.ShowSelectionAsync("Move to space", names, "");
            int index = Array.IndexOf(names, picked);
            if (index >= 0 && IsInScope(tab)) _state.MoveTab(tab.Id, spaces[index].Id);
        }
        else if (action is "Move earlier" or "Move later")
        {
            var tabs = _state.Session.Spaces.First(s => s.Id == tab.SpaceId).Tabs;
            int index = tabs.IndexOf(tab), target = index + (action == "Move earlier" ? -1 : 1);
            while (target >= 0 && target < tabs.Count && _state.IsTabPrivate(tabs[target].Id) != _state.IsTabPrivate(tab.Id)) target += action == "Move earlier" ? -1 : 1;
            if (target >= 0 && target < tabs.Count) { tabs.Move(index, target); _state.SaveSessionQuietly(); Refresh(); }
        }
    }
    private bool IsInScope(BrowserTab tab) => _state.FindTab(tab.Id) is { } current &&
        current.SpaceId == _state.CurrentSpace.Id && _state.IsTabPrivate(current.Id) == _privateMode;
}
