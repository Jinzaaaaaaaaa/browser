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
    public bool ShowPreview { get; private set; } = true;
    public bool ShowDetails => !ShowPreview;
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
    public void SetLayout(bool grid, double height)
    {
        ShowPreview = grid; PreviewHeight = height;
        OnPropertyChanged(nameof(ShowPreview)); OnPropertyChanged(nameof(ShowDetails)); OnPropertyChanged(nameof(PreviewHeight));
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
    private const string LayoutPreference = "xer.mobile.tabs.grid";
    private readonly MobileBrowserState _state;
    private readonly ObservableCollection<MobileTabCard> _cards = [];
    private readonly Dictionary<string, MobileTabCard> _cardById = new(StringComparer.Ordinal);
    private bool _privateMode;
    private bool _allSpaces;
    private bool _grid;
    private bool _observing;
    private readonly string _originTabId;
    private bool _selectedTab;
    private bool _leaving;

    public TabsSpacesPage(MobileBrowserState state)
    {
        InitializeComponent(); _state = state;
        _originTabId = state.ActiveTab.Id;
        _privateMode = state.IsTabPrivate(state.ActiveTab.Id);
        _grid = Preferences.Default.Get(LayoutPreference, true);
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
        if (!_selectedTab && _state.FindTab(_originTabId) != null && _state.ActiveTab.Id != _originTabId) _state.SelectTab(_originTabId);
        base.OnDisappearing();
    }
    protected override bool OnBackButtonPressed() => ModalHost.DismissIfOpen() || base.OnBackButtonPressed();

    private void Refresh()
    {
        var all = _state.AllTabs.ToArray();
        NormalMode.Text = _privateMode ? "Tabs" : $"Tabs {all.Count(t => !_state.IsTabPrivate(t.Id))}";
        PrivateMode.Text = _privateMode ? $"Private {all.Count(t => _state.IsTabPrivate(t.Id))}" : "Private";
        StyleMode(NormalMode, !_privateMode); StyleMode(PrivateMode, _privateMode);
        SpaceControls.IsVisible = !_privateMode;
        RenderSpaces();
        var tabs = MobileTabQuery.Filter(all, _state.IsTabPrivate, _privateMode, _state.CurrentSpace.Id, _allSpaces, TabSearch.Text).ToArray();
        var wanted = tabs.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var removed in _cardById.Keys.Where(id => !wanted.Contains(id)).ToArray())
        {
            var card = _cardById[removed]; _cards.Remove(card); card.Dispose(); _cardById.Remove(removed);
        }
        for (int i = 0; i < tabs.Length; i++)
        {
            if (!_cardById.TryGetValue(tabs[i].Id, out var card)) { card = new(_state, tabs[i]); _cardById.Add(tabs[i].Id, card); }
            if (i < _cards.Count && ReferenceEquals(_cards[i], card)) continue;
            _cards.Remove(card); _cards.Insert(i, card);
        }
        ResultCount.IsVisible = !string.IsNullOrWhiteSpace(TabSearch.Text);
        ResultCount.Text = $"{tabs.Length} matching tabs{(!_privateMode && _allSpaces ? " across Spaces" : "")}";
        EmptyText.Text = !string.IsNullOrWhiteSpace(TabSearch.Text) ? "No matching tabs. Clear search to see your tabs." : _privateMode ? "No private tabs" : "No tabs in this space";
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
        var fontScale = global::Android.App.Application.Context.Resources?.Configuration?.FontScale ?? 1;
        int columns = !_grid ? 1 : Math.Clamp((int)((Width - 24) / (160 * Math.Max(1, fontScale))), 1, 4);
        if (TabsList.ItemsLayout is not GridItemsLayout layout || layout.Span != columns)
            TabsList.ItemsLayout = new GridItemsLayout(columns, ItemsLayoutOrientation.Vertical) { HorizontalItemSpacing = 10, VerticalItemSpacing = 12 };
        double cardWidth = Math.Max(120, (Width - 24 - (columns - 1) * 10) / columns);
        foreach (var card in _cards) card.SetLayout(_grid, Math.Min(400, cardWidth * 4 / 3));
        LayoutButton.IconKind = _grid ? XerIconKind.FileText : XerIconKind.Layers;
        SemanticProperties.SetDescription(LayoutButton, _grid ? "Show list view" : "Show grid view");
    }
    private void PreviewChanged(string key) => MainThread.BeginInvokeOnMainThread(() =>
    {
        if (!_observing) return;
        if (_cardById.TryGetValue(key, out var card)) card.RefreshImages();
        else if (key.StartsWith("icon:", StringComparison.Ordinal))
            foreach (var row in _cards.Where(c => "icon:" + MobileHistoryRepository.Host(c.Tab.Url) == key)) row.RefreshImages();
    });
    private void RenderSpaces()
    {
        SpacesHost.Clear();
        if (_privateMode) return;
        foreach (var space in _state.Session.Spaces)
        {
            var button = XerUi.CreateButton($"{space.Name} {space.Tabs.Count(t => !_state.IsTabPrivate(t.Id))}", XerButtonVariant.Secondary);
            button.CornerRadius = 24;
            button.Padding = new Thickness(12, 0);
            button.FontSize = 13;
            button.LineBreakMode = LineBreakMode.NoWrap;
            button.FontAttributes = space.Id == _state.CurrentSpace.Id ? FontAttributes.Bold : FontAttributes.None;
            if (space.Id == _state.CurrentSpace.Id) button.SetDynamicResource(Button.BorderColorProperty, "TextPrimaryColor");
            SemanticProperties.SetDescription(button, button.Text + (space.Id == _state.CurrentSpace.Id ? ", selected" : ""));
            button.Clicked += (_, _) => _state.SwitchSpace(space.Id);
            SpacesHost.Add(button);
        }
    }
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
    private void Layout_Clicked(object? sender, EventArgs e) { _grid = !_grid; Preferences.Default.Set(LayoutPreference, _grid); UpdateLayout(); }
    private async void NewSpace_Clicked(object? sender, EventArgs e)
    {
        var name = await ModalHost.ShowPromptAsync("New Space", "Organize normal tabs in a space:", confirmText: "Create", cancelText: "Cancel", placeholder: "Space name");
        if (!string.IsNullOrWhiteSpace(name)) _state.CreateSpace(name);
    }
    private async void TabCard_Tapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is BrowserTab tab && _state.FindTab(tab.Id) != null) await LeaveAsync(() => _state.SelectTab(tab.Id));
    }
    private void CloseTab_Clicked(object? sender, EventArgs e) { if (sender is XerIconButton { CommandParameter: BrowserTab tab }) _state.CloseTab(tab.Id); }
    private async void NewTab_Clicked(object? sender, EventArgs e) => await LeaveAsync(() => _state.OpenNewTab(isPrivate: _privateMode));
    private async void TabActions_Clicked(object? sender, EventArgs e)
    {
        if (sender is XerIconButton { CommandParameter: BrowserTab tab }) await ShowTabActionsAsync(tab);
    }
    private async void TabCard_LongPressed(object? sender, EventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is MobileTabCard card) await ShowTabActionsAsync(card.Tab);
    }
    private async Task ShowTabActionsAsync(BrowserTab tab)
    {
        var actions = new List<string> { "Page address", "Copy address", "Duplicate tab", "Move earlier", "Move later", "Close tab" };
        if (!_state.IsTabPrivate(tab.Id) && _state.Session.Spaces.Count > 1) actions.Insert(1, "Move to space");
        var action = await ModalHost.ShowSelectionAsync("Tab actions", actions.ToArray(), "");
        if (_state.FindTab(tab.Id) == null) return;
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
            if (index >= 0) _state.MoveTab(tab.Id, spaces[index].Id);
        }
        else if (action is "Move earlier" or "Move later")
        {
            var tabs = _state.Session.Spaces.First(s => s.Id == tab.SpaceId).Tabs;
            int index = tabs.IndexOf(tab), target = index + (action == "Move earlier" ? -1 : 1);
            while (target >= 0 && target < tabs.Count && _state.IsTabPrivate(tabs[target].Id) != _state.IsTabPrivate(tab.Id)) target += action == "Move earlier" ? -1 : 1;
            if (target >= 0 && target < tabs.Count) { tabs.Move(index, target); _state.SaveSessionQuietly(); Refresh(); }
        }
    }
    private async void Overflow_Clicked(object? sender, EventArgs e)
    {
        var scope = _privateMode ? "private session" : $"space {_state.CurrentSpace.Name}";
        var scoped = MobileTabQuery.Filter(_state.AllTabs, _state.IsTabPrivate, _privateMode, _state.CurrentSpace.Id, false, "").ToArray();
        var actions = new List<string> { "New tab", "New private tab" };
        if (scoped.Length > 1 && scoped.Any(t => t.Id == _state.ActiveTab.Id)) actions.Add($"Close other tabs ({scoped.Length - 1})");
        if (scoped.Length > 0) actions.Add($"Close all tabs ({scoped.Length})");
        if (!_privateMode) { actions.Add(_allSpaces ? "Search current Space" : "Search all Spaces"); actions.Add("Rename space"); if (_state.Session.Spaces.Count > 1) actions.Add("Delete space"); }
        var action = await ModalHost.ShowSelectionAsync($"Actions - {scope}", actions.ToArray(), "");
        if (action is "New tab" or "New private tab") await LeaveAsync(() => _state.OpenNewTab(isPrivate: action == "New private tab"));
        else if (action?.StartsWith("Close ", StringComparison.Ordinal) == true)
        {
            var closing = scoped.Where(t => !action.StartsWith("Close other", StringComparison.Ordinal) || t.Id != _state.ActiveTab.Id).Select(t => t.Id).ToArray();
            if (await ModalHost.ShowConfirmAsync("Close tabs", $"Close {closing.Length} tabs in {scope}?", "Close tabs", "Cancel", isDestructive: true))
                foreach (var id in closing) _state.CloseTab(id);
        }
        else if (action is "Search current Space" or "Search all Spaces") { _allSpaces = action == "Search all Spaces"; Refresh(); }
        else if (action == "Rename space")
        {
            var name = await ModalHost.ShowPromptAsync("Rename space", "Choose a name:", confirmText: "Save", cancelText: "Cancel", placeholder: _state.CurrentSpace.Name);
            if (!string.IsNullOrWhiteSpace(name)) _state.RenameCurrentSpace(name);
        }
        else if (action == "Delete space" && await ModalHost.ShowConfirmAsync("Delete space", $"Delete {_state.CurrentSpace.Name} and its {scoped.Length} normal tabs? Private tabs remain in the private session.", "Delete", "Cancel", isDestructive: true)) _state.DeleteCurrentSpace();
    }
}
