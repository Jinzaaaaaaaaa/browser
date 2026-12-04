using SearchBrowser.Models;
using Xer.Mobile.Services;

namespace Xer.Mobile;

public partial class TabsSpacesPage : ContentPage
{
    private readonly MobileBrowserState _state;

    public TabsSpacesPage(MobileBrowserState state)
    {
        InitializeComponent();
        _state = state;
        TabsList.ItemsSource = _state.VisibleTabs;
        RenderSpaces();
    }

    private void RenderSpaces()
    {
        SpacesHost.Children.Clear();
        foreach (var space in _state.Session.Spaces)
        {
            bool isCurrent = string.Equals(space.Id, _state.CurrentSpace.Id, StringComparison.Ordinal);
            var btn = new Button
            {
                Text = $"{space.Icon} {space.Name} ({space.Tabs.Count})",
                FontSize = 13,
                HeightRequest = 36,
                Padding = new Thickness(14, 0),
                CornerRadius = 18,
                BackgroundColor = isCurrent ? Color.FromArgb("#58A6FF") : Color.FromArgb("#21262D"),
                TextColor = isCurrent ? Color.FromArgb("#0D1117") : Color.FromArgb("#F0F6FC"),
                FontAttributes = isCurrent ? FontAttributes.Bold : FontAttributes.None
            };
            var captured = space;
            btn.Clicked += (_, _) =>
            {
                _state.SwitchSpace(captured.Id);
                RenderSpaces();
            };
            SpacesHost.Children.Add(btn);
        }
    }

    private async void NewSpace_Clicked(object? sender, EventArgs e)
    {
        var name = await DisplayPromptAsync("New Space", "Enter a name for the Space:", "Create", "Cancel", "Work, Research, Shopping...");
        if (string.IsNullOrWhiteSpace(name))
            return;

        _state.CreateSpace(name);
        RenderSpaces();
    }

    private async void TabCard_Tapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is BrowserTab tab)
        {
            _state.SelectTab(tab.Id);
            await Navigation.PopAsync();
        }
    }

    private void CloseTab_Clicked(object? sender, EventArgs e)
    {
        if (sender is Button btn && btn.CommandParameter is BrowserTab tab)
        {
            _state.CloseTab(tab.Id);
            RenderSpaces();
        }
    }

    private async void NewNormalTab_Clicked(object? sender, EventArgs e)
    {
        _state.OpenNewTab("search://newtab", isPrivate: false);
        await Navigation.PopAsync();
    }

    private async void NewPrivateTab_Clicked(object? sender, EventArgs e)
    {
        _state.OpenNewTab("search://newtab", isPrivate: true);
        await Navigation.PopAsync();
    }
}
