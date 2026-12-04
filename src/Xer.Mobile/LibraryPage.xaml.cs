using System.Collections.ObjectModel;
using SearchBrowser.Models;
using SearchBrowser.Services;
using Xer.Mobile.Controls;
using Xer.Mobile.Services;

namespace Xer.Mobile;

public partial class LibraryPage : ContentPage
{
    private readonly MobileBrowserState _state;
    private readonly ObservableCollection<VaultCredential> _credentials = [];

    private CollectionView VaultList = null!;
    public static LibraryPage? ActiveVault { get; private set; }
    private bool _isVault;
    private bool _authenticating;
    private bool _isDownloads;
    private CancellationTokenSource? _downloadsRefresh;

    public LibraryPage(MobileBrowserState state, string? initialSection = null)
    {
        InitializeComponent();
        _state = state;
        HeaderBar.BackClicked += async (_, _) => await Navigation.PopAsync();
        if (initialSection == null)
        {
            HeaderBar.Title = "Library";
            var chooser = new VerticalStackLayout { Spacing = 12 };
            foreach (var section in new[] { "Bookmarks", "History", "Downloads", "Vault" })
            {
                var destination = section;
                var button = XerUi.CreateButton(destination, XerButtonVariant.Secondary);
                button.Clicked += async (_, _) => await Navigation.PushAsync(destination == "History" ? new HistoryPage(_state) : new LibraryPage(_state, destination));
                chooser.Add(button);
            }
            DestinationHost.Add(chooser);
            return;
        }
        if (initialSection is not ("Bookmarks" or "History" or "Downloads" or "Vault"))
            throw new ArgumentException("Unknown library destination.", nameof(initialSection));

        HeaderBar.Title = initialSection;
        if (initialSection == "Vault")
        {
            _isVault = true;
            ActiveVault = this;
            LockVault();
            return;
        }
        var content = (View)((DataTemplate)Resources[initialSection + "Template"]).CreateContent();
        DestinationHost.Add(content);
        switch (initialSection)
        {
            case "Bookmarks":
                content.FindByName<CollectionView>("BookmarksPanel").ItemsSource = _state.Bookmarks;
                break;
            case "Downloads":
                _isDownloads = true;
                content.FindByName<CollectionView>("DownloadsPanel").ItemsSource = _state.Downloads;
                break;
        }
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (_isVault) ActiveVault = this;
        if (_isDownloads)
        {
            _downloadsRefresh = new CancellationTokenSource();
            _ = RefreshDownloadsAsync(_downloadsRefresh.Token);
        }
    }

    protected override void OnDisappearing()
    {
        _downloadsRefresh?.Cancel();
        _downloadsRefresh?.Dispose();
        _downloadsRefresh = null;
        if (_isVault) { LockVault(); ActiveVault = null; }
        base.OnDisappearing();
    }

    private async void OpenSystemDownloads_Clicked(object? sender, EventArgs e)
    {
        try
        {
            var intent = new global::Android.Content.Intent(global::Android.App.DownloadManager.ActionViewDownloads);
            intent.AddFlags(global::Android.Content.ActivityFlags.NewTask);
            global::Android.App.Application.Context.StartActivity(intent);
        }
        catch (global::Android.Content.ActivityNotFoundException)
        {
            await ModalHost.ShowAlertAsync("Downloads unavailable", "This device does not expose a system downloads screen.");
        }
    }

    private async Task RefreshDownloadsAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var items = _state.Downloads.ToArray();
                var results = await Task.Run(() => AndroidDownloadStatusReader.Read(items), token);
                token.ThrowIfCancellationRequested();
                bool changed = false;
                foreach (var result in results)
                {
                    changed |= result.Item.State != result.State || result.Item.BytesReceived != result.Received || result.Item.TotalBytes != result.Total;
                    result.Item.State = result.State;
                    result.Item.BytesReceived = result.Received;
                    result.Item.TotalBytes = result.Total;
                }
                if (changed) _state.Storage.SaveDownloads(_state.Downloads);
                await Task.Delay(1500, token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (!token.IsCancellationRequested)
                await ModalHost.ShowAlertAsync("Download status unavailable", "Open Android downloads to inspect progress and manage files.");
        }
    }

    public void LockVault()
    {
        if (!_isVault) return;
        _credentials.Clear();
        ModalHost.Dismiss();
        DestinationHost.Clear();
        var stack = new VerticalStackLayout { Spacing = 12 };
        var text = new Label { Text = "Vault is locked. Unlock using your Android screen lock to view or manage logins.", FontSize = 15, LineBreakMode = LineBreakMode.WordWrap };
        text.SetDynamicResource(Label.TextColorProperty, "TextPrimaryColor");
        stack.Add(text);
        var unlock = XerUi.CreateButton("Unlock Vault", XerButtonVariant.Secondary);
        unlock.Clicked += async (_, _) =>
        {
            if (_authenticating) return;
            _authenticating = true;
            try
            {
                if (Platform.CurrentActivity is not MainActivity activity || !await activity.ConfirmVaultAccessAsync())
                {
                    await ModalHost.ShowAlertAsync("Vault locked", "Unlock was cancelled or unavailable. Configure a secure Android screen lock to use Vault.");
                    return;
                }
                if (ActiveVault != this) return;
                var content = (View)((DataTemplate)Resources["VaultTemplate"]).CreateContent();
                VaultList = content.FindByName<CollectionView>("VaultList");
                VaultList.ItemsSource = _credentials;
                DestinationHost.Clear();
                DestinationHost.Add(content);
                try { RefreshVault(); }
                catch (Exception) { LockVault(); await ModalHost.ShowAlertAsync("Vault unavailable", "Encrypted logins could not be read. Retry unlocking; your stored data has not been changed."); }
            }
            finally { _authenticating = false; }
        };
        stack.Add(unlock);
        DestinationHost.Add(stack);
    }

    protected override bool OnBackButtonPressed()
    {
        if (ModalHost.DismissIfOpen())
            return true;
        return base.OnBackButtonPressed();
    }

    private async void BookmarkRow_Tapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is BookmarkItem item)
        {
            _state.NavigateInput(item.Url);
            await Navigation.PopToRootAsync();
        }
    }

    private void DeleteBookmark_Clicked(object? sender, EventArgs e)
    {
        if (sender is XerIconButton btn && btn.CommandParameter is BookmarkItem item)
            _state.RemoveBookmark(item);
    }

    private void RefreshVault()
    {
        _credentials.Clear();
        foreach (var c in _state.Vault.LoadAll())
            _credentials.Add(c);
    }

    private void AddCredential_Clicked(object? sender, EventArgs e)
    {
        var defaultHost = UrlPrivacyService.IsSafeHttpUrl(_state.ActiveTab.Url)
            ? _state.ActiveTab.DisplayHost
            : string.Empty;

        var siteEntry = new Entry
        {
            Placeholder = "github.com",
            Text = defaultHost,
            FontSize = 15,
            HeightRequest = 44
        };
        var userEntry = new Entry
        {
            Placeholder = "Username or email",
            FontSize = 15,
            HeightRequest = 44
        };
        var passEntry = new Entry
        {
            Placeholder = "Password",
            IsPassword = true,
            FontSize = 15,
            HeightRequest = 44
        };

        var stack = new VerticalStackLayout { Padding = new Thickness(16, 12), Spacing = 10 };
        stack.Add(XerUi.WrapInput(siteEntry));
        stack.Add(XerUi.WrapInput(userEntry));
        stack.Add(XerUi.WrapInput(passEntry));

        var actions = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Star)
            },
            ColumnSpacing = 10,
            Margin = new Thickness(0, 6, 0, 0)
        };

        var cancelBtn = XerUi.CreateButton("Cancel", XerButtonVariant.Secondary);
        cancelBtn.Clicked += (_, _) => ModalHost.Dismiss();

        var saveBtn = XerUi.CreateButton("Save Login", XerButtonVariant.Primary);
        saveBtn.Clicked += async (_, _) =>
        {
            var site = siteEntry.Text?.Trim() ?? string.Empty;
            var user = userEntry.Text?.Trim() ?? string.Empty;
            var pass = passEntry.Text ?? string.Empty;
            if (string.IsNullOrWhiteSpace(site) || string.IsNullOrWhiteSpace(user) || string.IsNullOrEmpty(pass))
            {
                await ModalHost.ShowAlertAsync("Missing Fields", "Enter site host, username, and password.");
                return;
            }

            try
            {
                _state.Vault.AddOrUpdate(new VaultCredential
                {
                    SiteHost = site,
                    Username = user,
                    Password = pass
                });
                ModalHost.Dismiss();
                RefreshVault();
            }
            catch (Exception ex)
            {
                await ModalHost.ShowAlertAsync("Unable to Save", ex.Message);
            }
        };

        actions.Add(cancelBtn, 0, 0);
        actions.Add(saveBtn, 1, 0);
        stack.Add(actions);

        ModalHost.ShowContent("Save Login", stack, centerVertically: true);
    }

    private async void FillCredential_Clicked(object? sender, EventArgs e)
    {
        if (sender is not Button btn || btn.CommandParameter is not VaultCredential cred)
            return;

        var activeOrigin = PasswordVaultService.NormalizeCredentialOrigin(_state.ActiveTab.Url);
        if (!string.Equals(activeOrigin, cred.SiteHost, StringComparison.OrdinalIgnoreCase))
        {
            await ModalHost.ShowAlertAsync(
                "Origin Mismatch",
                $"This credential is scoped to {cred.SiteHost}. Navigate there before autofilling.");
            return;
        }

        _state.ExecuteScriptOnActiveTab(PasswordVaultService.GetAutofillScript(cred.Username, cred.Password));
        await Navigation.PopToRootAsync();
    }

    private async void DeleteCredential_Clicked(object? sender, EventArgs e)
    {
        if (sender is not XerIconButton btn || btn.CommandParameter is not VaultCredential cred)
            return;

        bool confirm = await ModalHost.ShowConfirmAsync(
            "Delete Credential",
            $"Delete login for {cred.Username} at {cred.SiteHost}?",
            "Delete",
            "Cancel",
            isDestructive: true);
        if (!confirm)
            return;

        _state.Vault.Delete(cred.Id);
        RefreshVault();
    }
}
