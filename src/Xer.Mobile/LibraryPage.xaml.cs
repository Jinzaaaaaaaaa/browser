using System.Collections.ObjectModel;
using SearchBrowser.Models;
using SearchBrowser.Services;
using Xer.Mobile.Services;

namespace Xer.Mobile;

public partial class LibraryPage : ContentPage
{
    private readonly MobileBrowserState _state;
    private readonly ObservableCollection<HistoryEntry> _filteredHistory = [];
    private readonly ObservableCollection<VaultCredential> _credentials = [];

    public LibraryPage(MobileBrowserState state)
    {
        InitializeComponent();
        _state = state;

        BookmarksPanel.ItemsSource = _state.Bookmarks;
        HistoryList.ItemsSource = _filteredHistory;
        DownloadsPanel.ItemsSource = _state.Downloads;
        VaultList.ItemsSource = _credentials;

        RefreshHistory(string.Empty);
        RefreshVault();
        SelectSection("Bookmarks");
    }

    private void SwitchSection_Clicked(object? sender, EventArgs e)
    {
        if (sender is Button btn && btn.CommandParameter is string section)
            SelectSection(section);
    }

    private void SelectSection(string section)
    {
        BookmarksPanel.IsVisible = section == "Bookmarks";
        HistoryPanel.IsVisible = section == "History";
        DownloadsPanel.IsVisible = section == "Downloads";
        VaultPanel.IsVisible = section == "Vault";

        StyleTabButton(BookmarksTabBtn, section == "Bookmarks");
        StyleTabButton(HistoryTabBtn, section == "History");
        StyleTabButton(DownloadsTabBtn, section == "Downloads");
        StyleTabButton(VaultTabBtn, section == "Vault");
    }

    private static void StyleTabButton(Button btn, bool active)
    {
        btn.BackgroundColor = active ? Color.FromArgb("#58A6FF") : Color.FromArgb("#21262D");
        btn.TextColor = active ? Color.FromArgb("#0D1117") : Color.FromArgb("#F0F6FC");
        btn.FontAttributes = active ? FontAttributes.Bold : FontAttributes.None;
    }

    private async void BookmarkRow_Tapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is BookmarkItem item)
        {
            _state.NavigateInput(item.Url);
            await Navigation.PopAsync();
        }
    }

    private void DeleteBookmark_Clicked(object? sender, EventArgs e)
    {
        if (sender is Button btn && btn.CommandParameter is BookmarkItem item)
            _state.RemoveBookmark(item);
    }

    private void HistorySearchEntry_TextChanged(object? sender, TextChangedEventArgs e) =>
        RefreshHistory(e.NewTextValue ?? string.Empty);

    private void RefreshHistory(string query)
    {
        _filteredHistory.Clear();
        var items = string.IsNullOrWhiteSpace(query)
            ? _state.History
            : _state.History.Where(h =>
                h.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                h.Url.Contains(query, StringComparison.OrdinalIgnoreCase));

        foreach (var item in items.Take(200))
            _filteredHistory.Add(item);
    }

    private async void HistoryRow_Tapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is HistoryEntry item)
        {
            _state.NavigateInput(item.Url);
            await Navigation.PopAsync();
        }
    }

    private async void ClearHistory_Clicked(object? sender, EventArgs e)
    {
        bool confirm = await DisplayAlertAsync("Clear History", "Clear all browsing history on this device?", "Clear", "Cancel");
        if (!confirm)
            return;

        _state.ClearAllHistory();
        RefreshHistory(string.Empty);
    }

    private void RefreshVault()
    {
        _credentials.Clear();
        foreach (var c in _state.Vault.LoadAll())
            _credentials.Add(c);
    }

    private async void AddCredential_Clicked(object? sender, EventArgs e)
    {
        var defaultHost = UrlPrivacyService.IsSafeHttpUrl(_state.ActiveTab.Url)
            ? _state.ActiveTab.DisplayHost
            : string.Empty;

        var site = await DisplayPromptAsync("Save Login (1/3)", "HTTPS site or host (e.g. github.com):", "Next", "Cancel", initialValue: defaultHost);
        if (string.IsNullOrWhiteSpace(site))
            return;

        var user = await DisplayPromptAsync("Save Login (2/3)", "Username or email:", "Next", "Cancel");
        if (string.IsNullOrWhiteSpace(user))
            return;

        var pass = await DisplayPromptAsync("Save Login (3/3)", "Password:", "Save", "Cancel");
        if (string.IsNullOrEmpty(pass))
            return;

        try
        {
            _state.Vault.AddOrUpdate(new VaultCredential
            {
                SiteHost = site,
                Username = user.Trim(),
                Password = pass
            });
            RefreshVault();
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Unable to Save", ex.Message, "OK");
        }
    }

    private async void FillCredential_Clicked(object? sender, EventArgs e)
    {
        if (sender is not Button btn || btn.CommandParameter is not VaultCredential cred)
            return;

        var activeOrigin = PasswordVaultService.NormalizeCredentialOrigin(_state.ActiveTab.Url);
        if (!string.Equals(activeOrigin, cred.SiteHost, StringComparison.OrdinalIgnoreCase))
        {
            await DisplayAlertAsync(
                "Origin Mismatch",
                $"This credential is scoped to {cred.SiteHost}. Navigate there before autofilling.",
                "OK");
            return;
        }

        _state.ExecuteScriptOnActiveTab(PasswordVaultService.GetAutofillScript(cred.Username, cred.Password));
        await Navigation.PopAsync();
    }

    private async void DeleteCredential_Clicked(object? sender, EventArgs e)
    {
        if (sender is not Button btn || btn.CommandParameter is not VaultCredential cred)
            return;

        bool confirm = await DisplayAlertAsync("Delete Credential", $"Delete login for {cred.Username} at {cred.SiteHost}?", "Delete", "Cancel");
        if (!confirm)
            return;

        _state.Vault.Delete(cred.Id);
        RefreshVault();
    }
}
