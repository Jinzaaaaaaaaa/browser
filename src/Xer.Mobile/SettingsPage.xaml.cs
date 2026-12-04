using System.IO;
using SearchBrowser.Models;
using SearchBrowser.Services;
using Xer.Mobile.Services;

namespace Xer.Mobile;

public partial class SettingsPage : ContentPage
{
    private readonly MobileBrowserState _state;
    private bool _loading = true;

    public SettingsPage(MobileBrowserState state)
    {
        InitializeComponent();
        _state = state;

        EnginePicker.ItemsSource = SearchEngineService.Engines.Keys.ToList();
        DefaultShieldPicker.ItemsSource = Enum.GetNames<SiteShieldMode>().ToList();
        FingerprintPicker.ItemsSource = Enum.GetNames<FingerprintProtectionMode>().ToList();

        LoadFromState();
        _loading = false;
    }

    private void LoadFromState()
    {
        var s = _state.Settings;
        EnginePicker.SelectedItem = SearchEngineService.Engines.Keys
            .FirstOrDefault(k => string.Equals(k, s.SearchEngine, StringComparison.OrdinalIgnoreCase)) ?? "DuckDuckGo";
        SuggestionsSwitch.IsToggled = s.EnableSearchSuggestions;
        BangsSummaryLabel.Text = $"{s.SiteSearchBangs.Count} !bang shortcut(s) active";

        AdBlockSwitch.IsToggled = s.AdBlockEnabled;
        TrackerSwitch.IsToggled = s.TrackerBlockEnabled;
        HttpsOnlySwitch.IsToggled = s.HttpsOnlyMode;
        StripParamsSwitch.IsToggled = s.StripTrackingParams;
        ThirdPartyCookieSwitch.IsToggled = !string.Equals(s.TrackingPreventionLevel, "None", StringComparison.OrdinalIgnoreCase);
        GpcSwitch.IsToggled = s.SendGlobalPrivacyControl;
        CookieBannerSwitch.IsToggled = s.BlockCookieBanners;

        DefaultShieldPicker.SelectedItem = s.DefaultShieldMode.ToString();
        FingerprintPicker.SelectedItem = s.FingerprintProtectionMode.ToString();

        var enabledCount = s.FilterListSubscriptions.Count(sub => sub.Enabled);
        FilterStatusLabel.Text = $"{enabledCount} enabled · {_state.FilterLists.Compiled.TotalRuleCount:N0} compiled rules";
        VersionFooterLabel.Text = $"Xer Mobile v{AppVersionInfo.CurrentVersion} · Shared SearchBrowser.Core + Rust AdBlock";
    }

    private void EnginePicker_Changed(object? sender, EventArgs e)
    {
        if (_loading || EnginePicker.SelectedItem is not string engine)
            return;
        _state.Settings.SearchEngine = engine;
        _state.SaveSettings();
    }

    private void ShieldPicker_Changed(object? sender, EventArgs e)
    {
        if (_loading || DefaultShieldPicker.SelectedItem is not string raw)
            return;
        if (Enum.TryParse<SiteShieldMode>(raw, out var mode))
        {
            _state.Settings.DefaultShieldMode = mode;
            _state.SaveSettings();
        }
    }

    private void FingerprintPicker_Changed(object? sender, EventArgs e)
    {
        if (_loading || FingerprintPicker.SelectedItem is not string raw)
            return;
        if (Enum.TryParse<FingerprintProtectionMode>(raw, out var mode))
        {
            _state.Settings.FingerprintProtectionMode = mode;
            _state.SaveSettings();
        }
    }

    private void SettingSwitch_Toggled(object? sender, ToggledEventArgs e)
    {
        if (_loading)
            return;

        var s = _state.Settings;
        s.EnableSearchSuggestions = SuggestionsSwitch.IsToggled;
        s.AdBlockEnabled = AdBlockSwitch.IsToggled;
        s.TrackerBlockEnabled = TrackerSwitch.IsToggled;
        s.HttpsOnlyMode = HttpsOnlySwitch.IsToggled;
        s.StripTrackingParams = StripParamsSwitch.IsToggled;
        s.TrackingPreventionLevel = ThirdPartyCookieSwitch.IsToggled ? "Strict" : "None";
        s.SendGlobalPrivacyControl = GpcSwitch.IsToggled;
        s.BlockCookieBanners = CookieBannerSwitch.IsToggled;
        _state.SaveSettings();
    }

    private async void AddBang_Clicked(object? sender, EventArgs e)
    {
        var keyword = await DisplayPromptAsync("Custom !Bang (1/3)", "Shortcut keyword without ! (e.g. arch):", "Next", "Cancel");
        if (string.IsNullOrWhiteSpace(keyword))
            return;
        keyword = keyword.Trim().TrimStart('!', '@');

        var name = await DisplayPromptAsync("Custom !Bang (2/3)", "Display name:", "Next", "Cancel", initialValue: keyword);
        if (string.IsNullOrWhiteSpace(name))
            return;

        var template = await DisplayPromptAsync("Custom !Bang (3/3)", "Search URL with {query}:", "Save", "Cancel",
            placeholder: "https://wiki.archlinux.org/index.php?search={query}");
        if (string.IsNullOrWhiteSpace(template) || !template.Contains("{query}", StringComparison.OrdinalIgnoreCase))
        {
            await DisplayAlertAsync("Invalid Template", "URL template must contain {query}.", "OK");
            return;
        }

        _state.Settings.SiteSearchBangs.RemoveAll(b => string.Equals(b.Keyword, keyword, StringComparison.OrdinalIgnoreCase));
        _state.Settings.SiteSearchBangs.Add(new SiteSearchBang
        {
            Keyword = keyword,
            Name = name.Trim(),
            UrlTemplate = template.Trim()
        });
        _state.SaveSettings();
        BangsSummaryLabel.Text = $"{_state.Settings.SiteSearchBangs.Count} !bang shortcut(s) active";
    }

    private async void UpdateFilters_Clicked(object? sender, EventArgs e)
    {
        UpdateFiltersBtn.IsEnabled = false;
        FilterStatusLabel.Text = "Downloading and compiling filter lists...";
        try
        {
            var progress = new Progress<string>(msg =>
                MainThread.BeginInvokeOnMainThread(() => FilterStatusLabel.Text = msg));
            var (updated, errors) = await _state.UpdateFilterListsAsync(progress);
            FilterStatusLabel.Text = errors.Count == 0
                ? $"Updated {updated} list(s) · {_state.FilterLists.Compiled.TotalRuleCount:N0} rules"
                : $"Updated {updated} list(s), {errors.Count} warning(s)";
        }
        finally
        {
            UpdateFiltersBtn.IsEnabled = true;
        }
    }

    private async void ExportBackup_Clicked(object? sender, EventArgs e)
    {
        var passphrase = await DisplayPromptAsync(
            "Export Encrypted Backup",
            "Enter a passphrase (min 12 chars) to encrypt your .xerbackup bundle:",
            "Export",
            "Cancel");
        if (string.IsNullOrEmpty(passphrase))
            return;

        try
        {
            var bytes = _state.ExportPortableBackupBytes(passphrase);
            var fileName = $"XerBackup-{DateTime.UtcNow:yyyyMMdd-HHmm}.xerbackup";
            var tempPath = Path.Combine(FileSystem.CacheDirectory, fileName);
            await File.WriteAllBytesAsync(tempPath, bytes);

            await Share.Default.RequestAsync(new ShareFileRequest
            {
                Title = "Export Xer Backup",
                File = new ShareFile(tempPath)
            });
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Export Failed", ex.Message, "OK");
        }
    }

    private async void ImportBackup_Clicked(object? sender, EventArgs e)
    {
        try
        {
            var picked = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = "Select a .xerbackup file"
            });
            if (picked == null)
                return;

            var passphrase = await DisplayPromptAsync(
                "Decrypt Portable Backup",
                "Enter the backup passphrase:",
                "Import",
                "Cancel");
            if (string.IsNullOrEmpty(passphrase))
                return;

            using var stream = await picked.OpenReadAsync();
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms);

            _state.ImportPortableBackupBytes(ms.ToArray(), passphrase);
            await _state.ReloadFilterListsAsync();
            LoadFromState();
            await DisplayAlertAsync("Import Complete", "Settings, Spaces, Tabs, and Bookmarks restored.", "OK");
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Import Failed", ex.Message, "OK");
        }
    }
}
