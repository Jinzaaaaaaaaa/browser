using System.IO;
using Microsoft.Maui.Controls.Shapes;
using SearchBrowser.Models;
using SearchBrowser.Services;
using Xer.Mobile.Controls;
using Xer.Mobile.Services;

namespace Xer.Mobile;

public partial class SettingsPage : ContentPage
{
    private sealed record CategorySpec(string Key, string Title, XerIconKind Icon, bool OpensLibrary = false);

    private sealed record SearchEntry(
        string Title,
        string Description,
        string CategoryKey,
        string CategoryTitle,
        string Keywords);

    private static readonly CategorySpec[] Categories =
    [
        new("General", "General", XerIconKind.Settings),
        new("Search", "Search Engine", XerIconKind.Search),
        new("Privacy", "Privacy & Security", XerIconKind.Shield),
        new("Vault", "Vault", XerIconKind.Key, OpensLibrary: true),
        new("Bookmarks", "Bookmarks", XerIconKind.Bookmark, OpensLibrary: true),
        new("History", "History", XerIconKind.History, OpensLibrary: true),
        new("Downloads", "Downloads", XerIconKind.Download, OpensLibrary: true),
        new("Import", "Import & Backup", XerIconKind.Archive),
        new("Updates", "Check for updates", XerIconKind.Download),
        new("About", "About", XerIconKind.Info)
    ];

    private static readonly SearchEntry[] SearchIndex =
    [
        new("Theme", "Follow the system or choose Dark and Light surfaces", "General", "General", "theme system dark light appearance color"),
        new("Show clock & greeting on New Tab", "Display live clock and greeting on the New Tab page", "General", "General", "clock greeting new tab time"),
        new("Greeting name", "Optional name displayed in New Tab greeting", "General", "General", "greeting name personalization"),
        new("Show bookmarks on New Tab", "Display saved bookmarks grid below the clock", "General", "General", "bookmarks new tab grid"),
        new("Default Search Engine", "Google, DuckDuckGo, Bing, Brave, Kagi, or Custom", "Search", "Search Engine", "search engine provider google duckduckgo bing brave kagi custom"),
        new("Live Search Suggestions", "Autocomplete suggestions while typing", "Search", "Search Engine", "suggestions autocomplete search"),
        new("Site Search Bangs", "Manage @bang and !bang shortcuts", "Search", "Search Engine", "bangs shortcuts @gh !g !yt"),
        new("AdBlock (Rust Engine)", "Native network & cosmetic ad blocking", "Privacy", "Privacy & Security", "adblock rust shield ads"),
        new("Tracker Blocking", "Block analytics and cross-site trackers", "Privacy", "Privacy & Security", "tracker privacy analytics"),
        new("HTTPS-Only Mode", "Upgrade plain HTTP connections to HTTPS", "Privacy", "Privacy & Security", "https ssl tls security"),
        new("Strip URL Tracking Params", "Remove utm_*, fbclid, gclid tracking tags", "Privacy", "Privacy & Security", "utm tracking parameters clean url"),
        new("Block Third-Party Cookies", "Restrict cross-site cookie storage", "Privacy", "Privacy & Security", "cookies third party tracking prevention"),
        new("Global Privacy Control (GPC)", "Send Sec-GPC signal to websites", "Privacy", "Privacy & Security", "gpc global privacy control"),
        new("Block Cookie Banners", "Hide cookie consent banners automatically", "Privacy", "Privacy & Security", "cookie banners consent"),
        new("Default Shield Mode", "Standard, Aggressive, Compatible, or Off", "Privacy", "Privacy & Security", "shield mode aggressive compatible"),
        new("Fingerprint Protection", "Disabled, Balanced, or Strict readback protection", "Privacy", "Privacy & Security", "fingerprint canvas webgl"),
        new("AdBlock Filter Lists", "Update EasyList, EasyPrivacy, and filter rules", "Privacy", "Privacy & Security", "filter lists easylist update rules"),
        new("Vault", "Android Keystore encrypted logins", "Vault", "Vault", "passwords vault credentials autofill"),
        new("Bookmarks", "View and open saved bookmarks", "Bookmarks", "Bookmarks", "bookmarks favorites"),
        new("History", "Search or clear browsing history", "History", "History", "history visited pages"),
        new("Downloads", "View downloaded files", "Downloads", "Downloads", "downloads files"),
        new("Import & Backup", "Export or import encrypted .xerbackup bundles", "Import", "Import & Backup", "export import backup xerbackup desktop sync"),
        new("Check for updates", "Check official Android releases", "Updates", "App Updates", "updates check version apk release"),
        new("About Xer Mobile & Updates", "Check version and GitHub Releases for app updates", "About", "About", "about version updates check github release apk core rust telemetry")
    ];

    private readonly MobileBrowserState _state;
    private string? _activeCategory;
    private string? _initialLibraryRoute;
    private bool _isTwoPane;
    private bool _loading;

    // Live UI refs updated after async operations or selectors
    private Label? _themeValueLabel;
    private Label? _greetingNameValueLabel;
    private Label? _engineValueLabel;
    private Border? _customTemplateCard;
    private Label? _bangsSummaryLabel;
    private VerticalStackLayout? _bangsListHost;
    private Label? _shieldModeValueLabel;
    private Label? _fingerprintValueLabel;
    private Label? _filterStatusLabel;
    private Button? _updateFiltersBtn;
    private Label? _updateStatusLabel;
    private Button? _checkUpdatesBtn;
    private Button? _cancelUpdateBtn;
    private Button? _allowInstallBtn;
    private Label? _updateVersionsLabel;
    private Label? _updateLastCheckLabel;
    private ReleaseNotesView? _releaseNotesView;
    private ProgressBar? _downloadProgress;
    private ActivityIndicator? _updateActivity;

    public SettingsPage(MobileBrowserState state, string? initialSection = null)
    {
        InitializeComponent();
        _state = state;

        HeaderBar.BackClicked += async (_, _) => await HandleBackNavigationAsync();
        SizeChanged += (_, _) => UpdateResponsiveLayout();

        if (!string.IsNullOrWhiteSpace(initialSection) &&
            Categories.Any(c => string.Equals(c.Key, initialSection, StringComparison.OrdinalIgnoreCase)))
        {
            var initial = Categories.First(c => string.Equals(c.Key, initialSection, StringComparison.OrdinalIgnoreCase));
            if (initial.OpensLibrary) _initialLibraryRoute = initial.Key;
            else _activeCategory = initial.Key;
        }

        BuildCategoryIndex();
        UpdateResponsiveLayout();
    }

    protected override bool OnBackButtonPressed()
    {
        if (ModalHost.DismissIfOpen())
            return true;

        if (!_isTwoPane && _activeCategory != null)
        {
            ShowIndexPhone();
            return true;
        }

        return base.OnBackButtonPressed();
    }

    private async Task HandleBackNavigationAsync()
    {
        if (ModalHost.DismissIfOpen()) return;
        if (!_isTwoPane && _activeCategory != null)
        {
            ShowIndexPhone();
            return;
        }
        await Navigation.PopAsync();
    }

    private void UpdateResponsiveLayout()
    {
        bool twoPane = Width >= 720;
        if (twoPane == _isTwoPane && DetailScrollView.IsVisible == (twoPane || _activeCategory != null))
            return;

        _isTwoPane = twoPane;

        if (_isTwoPane)
        {
            Grid.SetColumn(DetailScrollView, 2);
            SidebarColumn.Width = new GridLength(280);
            DividerColumn.Width = new GridLength(1);
            DetailColumn.Width = GridLength.Star;
            IndexPane.IsVisible = true;
            PaneDivider.IsVisible = true;
            DetailScrollView.IsVisible = true;

            _activeCategory ??= "General";
            HeaderBar.Title = "Settings";
            BuildCategoryIndex();
            RenderCategoryDetail(_activeCategory);
        }
        else
        {
            Grid.SetColumn(DetailScrollView, 0);
            SidebarColumn.Width = GridLength.Star;
            DividerColumn.Width = new GridLength(0);
            DetailColumn.Width = new GridLength(0);
            PaneDivider.IsVisible = false;

            if (_activeCategory != null)
            {
                IndexPane.IsVisible = false;
                DetailScrollView.IsVisible = true;
                var cat = Categories.FirstOrDefault(c => c.Key == _activeCategory);
                HeaderBar.Title = cat?.Title ?? "Settings";
                RenderCategoryDetail(_activeCategory);
            }
            else
            {
                IndexPane.IsVisible = true;
                DetailScrollView.IsVisible = false;
                HeaderBar.Title = "Settings";
            }
        }
    }

    private void ShowIndexPhone()
    {
        _activeCategory = null;
        IndexPane.IsVisible = true;
        DetailScrollView.IsVisible = false;
        HeaderBar.Title = "Settings";
        BuildCategoryIndex();
    }

    private async void OpenCategory(string categoryKey)
    {
        var spec = Categories.FirstOrDefault(c => string.Equals(c.Key, categoryKey, StringComparison.OrdinalIgnoreCase));
        if (spec == null)
            return;

        if (spec.OpensLibrary)
        {
            await Navigation.PushAsync(spec.Key == "History" ? new HistoryPage(_state) : new LibraryPage(_state, spec.Key));
            return;
        }

        _activeCategory = spec.Key;
        if (_isTwoPane)
        {
            BuildCategoryIndex();
            RenderCategoryDetail(spec.Key);
        }
        else
        {
            IndexPane.IsVisible = false;
            DetailScrollView.IsVisible = true;
            HeaderBar.Title = spec.Title;
            RenderCategoryDetail(spec.Key);
            await DetailScrollView.ScrollToAsync(0, 0, false);
        }
    }

    private void BuildCategoryIndex()
    {
        CategoryListContainer.Children.Clear();

        foreach (var cat in Categories)
        {
            bool isSelected = _isTwoPane && string.Equals(_activeCategory, cat.Key, StringComparison.Ordinal);

            var card = new Border
            {
                StrokeThickness = 1,
                StrokeShape = new RoundRectangle { CornerRadius = 10 },
                Padding = new Thickness(16, 14),
                MinimumHeightRequest = 56
            };
            card.SetDynamicResource(BackgroundColorProperty, isSelected ? "BgActiveTabColor" : "BgCardColor");
            card.SetDynamicResource(Border.StrokeProperty, isSelected ? "BorderStrongColor" : "BorderHairlineColor");

            var grid = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition(GridLength.Auto),
                    new ColumnDefinition(GridLength.Star),
                    new ColumnDefinition(GridLength.Auto)
                },
                ColumnSpacing = 14
            };

            var icon = new XerIcon { Kind = cat.Icon, IconSize = 18 };
            icon.SetDynamicResource(XerIcon.TintColorProperty, isSelected ? "TextPrimaryColor" : "TextSecondaryColor");

            var label = new Label
            {
                Text = cat.Title,
                FontSize = 15,
                FontAttributes = isSelected ? FontAttributes.Bold : FontAttributes.None,
                VerticalOptions = LayoutOptions.Center,
                LineBreakMode = LineBreakMode.TailTruncation
            };
            label.SetDynamicResource(Label.TextColorProperty, "TextPrimaryColor");

            var chevron = new XerIcon { Kind = XerIconKind.ChevronRight, IconSize = 16 };
            chevron.SetDynamicResource(XerIcon.TintColorProperty, "TextMutedColor");

            grid.Add(icon, 0, 0);
            grid.Add(label, 1, 0);
            grid.Add(chevron, 2, 0);
            card.Content = grid;

            var capturedKey = cat.Key;
            var tap = new TapGestureRecognizer();
            tap.Tapped += async (_, _) =>
            {
                card.SetDynamicResource(BackgroundColorProperty, "BgElevatedColor");
                OpenCategory(capturedKey);
                await Task.Delay(90);
                card.SetDynamicResource(BackgroundColorProperty, isSelected ? "BgActiveTabColor" : "BgCardColor");
            };
            card.GestureRecognizers.Add(tap);
            SemanticProperties.SetDescription(card, cat.Title);

            CategoryListContainer.Add(card);
        }
    }

    private void SettingsSearchEntry_TextChanged(object? sender, TextChangedEventArgs e)
    {
        var query = e.NewTextValue?.Trim() ?? string.Empty;
        ClearSearchBtn.IsVisible = !string.IsNullOrEmpty(e.NewTextValue);

        if (string.IsNullOrWhiteSpace(query))
        {
            CategoryListContainer.IsVisible = true;
            SearchResultsContainer.IsVisible = false;
            SearchResultsContainer.Children.Clear();
            return;
        }

        CategoryListContainer.IsVisible = false;
        SearchResultsContainer.IsVisible = true;
        SearchResultsContainer.Children.Clear();

        var matches = SearchIndex.Where(item =>
            item.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            item.Description.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            item.CategoryTitle.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            item.Keywords.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        if (matches.Count == 0)
        {
            var empty = new Label
            {
                Text = "No matching settings found.",
                FontSize = 14,
                Margin = new Thickness(4, 12)
            };
            empty.SetDynamicResource(Label.TextColorProperty, "TextMutedColor");
            SearchResultsContainer.Add(empty);
            return;
        }

        foreach (var match in matches)
        {
            var card = new Border
            {
                StrokeThickness = 1,
                StrokeShape = new RoundRectangle { CornerRadius = 10 },
                Padding = new Thickness(14, 12),
                MinimumHeightRequest = 56
            };
            card.SetDynamicResource(BackgroundColorProperty, "BgCardColor");
            card.SetDynamicResource(Border.StrokeProperty, "BorderHairlineColor");

            var grid = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition(GridLength.Star),
                    new ColumnDefinition(GridLength.Auto)
                },
                ColumnSpacing = 10
            };

            var stack = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
            var title = new Label
            {
                Text = match.Title,
                FontSize = 14.5,
                FontAttributes = FontAttributes.Bold,
                LineBreakMode = LineBreakMode.WordWrap
            };
            title.SetDynamicResource(Label.TextColorProperty, "TextPrimaryColor");
            var desc = new Label
            {
                Text = match.Description,
                FontSize = 12.5,
                LineBreakMode = LineBreakMode.WordWrap
            };
            desc.SetDynamicResource(Label.TextColorProperty, "TextMutedColor");
            stack.Add(title);
            stack.Add(desc);

            var badge = new Border
            {
                StrokeThickness = 1,
                StrokeShape = new RoundRectangle { CornerRadius = 6 },
                Padding = new Thickness(8, 4),
                VerticalOptions = LayoutOptions.Center,
                Content = new Label { Text = match.CategoryTitle, FontSize = 11.5 }
            };
            badge.SetDynamicResource(BackgroundColorProperty, "BgElevatedColor");
            badge.SetDynamicResource(Border.StrokeProperty, "BorderHairlineColor");
            ((Label)badge.Content).SetDynamicResource(Label.TextColorProperty, "TextSecondaryColor");

            grid.Add(stack, 0, 0);
            grid.Add(badge, 1, 0);
            card.Content = grid;

            var targetCat = match.CategoryKey;
            var tap = new TapGestureRecognizer();
            tap.Tapped += (_, _) => OpenCategory(targetCat);
            card.GestureRecognizers.Add(tap);
            SearchResultsContainer.Add(card);
        }
    }

    private void ClearSearch_Clicked(object? sender, EventArgs e)
    {
        SettingsSearchEntry.Text = string.Empty;
    }

    private void RenderCategoryDetail(string category)
    {
        _loading = true;
        DetailHost.Children.Clear();
        try
        {
            switch (category)
            {
                case "General":
                    BuildGeneralSection();
                    break;
                case "Search":
                    BuildSearchSection();
                    break;
                case "Privacy":
                    BuildPrivacySection();
                    break;
                case "Import":
                    BuildImportSection();
                    break;
                case "Updates":
                    BuildUpdatesSection();
                    break;
                case "About":
                    BuildAboutSection();
                    break;
            }
        }
        catch (Exception)
        {
            DetailHost.Children.Clear();
            DetailHost.Add(new Label { Text = "This settings page could not be loaded. Your preferences are unchanged.", TextColor = XerThemeManager.IsDarkTheme ? Colors.White : Colors.Black, FontSize = 15 });
            var retry = XerUi.CreateButton("Retry", XerButtonVariant.Secondary);
            retry.Clicked += (_, _) => RenderCategoryDetail(category);
            DetailHost.Add(retry);
        }
        finally
        {
            _loading = false;
        }
    }

    private void BuildGeneralSection()
    {
        var s = _state.Settings;
        DetailHost.Add(XerUi.CreateSectionHeader("Appearance"));

        _themeValueLabel = new Label { Text = s.Theme is "Light" or "System" ? s.Theme : "Dark" };
        var themeRow = XerUi.CreateSelectorRow(
            "Theme",
            "Switch between monochrome dark and light surfaces",
            _themeValueLabel,
            async () =>
            {
                var current = _state.Settings.Theme is "Light" or "System" ? _state.Settings.Theme : "Dark";
                var picked = await ModalHost.ShowSelectionAsync("Theme", ["System", "Dark", "Light"], current);
                if (picked != null)
                {
                    _state.Settings.Theme = picked;
                    _state.SaveSettings();
                    XerThemeManager.ApplyTheme(picked);
                    _themeValueLabel.Text = picked;
                }
            });

        DetailHost.Add(XerUi.CreateCardGroup(themeRow));

        DetailHost.Add(XerUi.CreateSectionHeader("New Tab"));

        var clockSwitch = new XerSwitch { IsToggled = s.ShowNewTabClock };
        var clockRow = XerUi.CreateSwitchRow(
            "Show clock & greeting on New Tab",
            "Display the live clock and time-dependent greeting on blank tabs",
            clockSwitch,
            val =>
            {
                if (_loading) return;
                _state.Settings.ShowNewTabClock = val;
                _state.SaveSettings();
            });

        var currentGreetingName = Preferences.Default.Get(MainPage.PrefGreetingName, string.Empty).Trim();
        _greetingNameValueLabel = new Label { Text = string.IsNullOrEmpty(currentGreetingName) ? "Default" : currentGreetingName };
        var greetingRow = XerUi.CreateSelectorRow(
            "Greeting name",
            "Optional name appended to the time-dependent greeting",
            _greetingNameValueLabel,
            async () =>
            {
                var existing = Preferences.Default.Get(MainPage.PrefGreetingName, string.Empty);
                var next = await ModalHost.ShowPromptAsync(
                    "Greeting Name",
                    "Leave blank for a generic greeting (e.g. Good evening).",
                    confirmText: "Save",
                    cancelText: "Cancel",
                    placeholder: "Optional name",
                    initialValue: existing);
                if (next == null)
                    return;
                var clean = next.Trim();
                Preferences.Default.Set(MainPage.PrefGreetingName, clean);
                _greetingNameValueLabel.Text = string.IsNullOrEmpty(clean) ? "Default" : clean;
            });

        var bmSwitch = new XerSwitch { IsToggled = Preferences.Default.Get(MainPage.PrefShowNewTabBookmarks, false) };
        var bmRow = XerUi.CreateSwitchRow(
            "Show bookmarks on New Tab",
            "Optional quick bookmark tiles below the New Tab clock",
            bmSwitch,
            val =>
            {
                if (_loading) return;
                Preferences.Default.Set(MainPage.PrefShowNewTabBookmarks, val);
            });

        DetailHost.Add(XerUi.CreateCardGroup(clockRow, greetingRow, bmRow));
    }

    private void BuildSearchSection()
    {
        var s = _state.Settings;
        DetailHost.Add(XerUi.CreateSectionHeader("Search Provider"));

        var engineOptions = SearchEngineService.Engines.Keys.Append("Custom").ToList();
        var selectedEngine = engineOptions.FirstOrDefault(k =>
            string.Equals(k, s.SearchEngine, StringComparison.OrdinalIgnoreCase)) ?? "DuckDuckGo";

        _engineValueLabel = new Label { Text = SearchEngineService.GetDisplayName(selectedEngine) };
        var engineRow = XerUi.CreateSelectorRow(
            "Default Search Engine",
            "Used for omnibox queries",
            _engineValueLabel,
            async () =>
            {
                var current = engineOptions.FirstOrDefault(k =>
                    string.Equals(k, _state.Settings.SearchEngine, StringComparison.OrdinalIgnoreCase)) ?? "DuckDuckGo";
                var picked = await ModalHost.ShowSelectionAsync("Default Search Engine", engineOptions, current);
                if (picked != null)
                {
                    _state.Settings.SearchEngine = picked;
                    _state.SaveSettings();
                    _engineValueLabel.Text = SearchEngineService.GetDisplayName(picked);
                    if (_customTemplateCard != null)
                        _customTemplateCard.IsVisible = string.Equals(picked, "Custom", StringComparison.OrdinalIgnoreCase);
                }
            });

        var suggestionsSwitch = new XerSwitch { IsToggled = s.EnableSearchSuggestions };
        var suggestionsRow = XerUi.CreateSwitchRow(
            "Live Search Suggestions",
            "When enabled, typed queries are sent to the suggestion provider. Always off in Private tabs.",
            suggestionsSwitch,
            val =>
            {
                if (_loading) return;
                _state.Settings.EnableSearchSuggestions = val;
                _state.Settings.SearchSuggestionConsentVersion = Math.Max(1, _state.Settings.SearchSuggestionConsentVersion);
                _state.SaveSettings();
            });

        DetailHost.Add(XerUi.CreateCardGroup(engineRow, suggestionsRow));

        // Custom search template card (visible when Custom is selected)
        var customEntry = new Entry
        {
            Placeholder = "https://example.com/?q={query}",
            Text = s.CustomSearchUrlTemplate,
            FontSize = 14,
            HeightRequest = 44
        };
        var saveCustomBtn = XerUi.CreateButton("Save Template", XerButtonVariant.Secondary, height: 44);
        saveCustomBtn.Clicked += async (_, _) =>
        {
            var tmpl = customEntry.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(tmpl) || !tmpl.Contains("{query}", StringComparison.OrdinalIgnoreCase))
            {
                await ModalHost.ShowAlertAsync("Invalid Template", "URL template must include {query}.");
                return;
            }
            _state.Settings.CustomSearchUrlTemplate = tmpl;
            _state.SaveSettings();
            await ModalHost.ShowAlertAsync("Saved", "Custom search engine template updated.");
        };

        var customStack = new VerticalStackLayout { Padding = new Thickness(16, 14), Spacing = 10 };
        var customTitle = new Label { Text = "Custom Search URL Template", FontSize = 14.5, FontAttributes = FontAttributes.Bold };
        customTitle.SetDynamicResource(Label.TextColorProperty, "TextPrimaryColor");
        var customHint = new Label { Text = "Include {query} where the search terms should be inserted.", FontSize = 12.5 };
        customHint.SetDynamicResource(Label.TextColorProperty, "TextMutedColor");
        customStack.Add(customTitle);
        customStack.Add(customHint);
        customStack.Add(XerUi.WrapInput(customEntry));
        customStack.Add(saveCustomBtn);

        _customTemplateCard = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 10 },
            IsVisible = string.Equals(selectedEngine, "Custom", StringComparison.OrdinalIgnoreCase),
            Content = customStack
        };
        _customTemplateCard.SetDynamicResource(BackgroundColorProperty, "BgCardColor");
        _customTemplateCard.SetDynamicResource(Border.StrokeProperty, "BorderHairlineColor");
        DetailHost.Add(_customTemplateCard);

        // Site Search Bangs
        DetailHost.Add(XerUi.CreateSectionHeader("Site Search Shortcuts"));

        _bangsSummaryLabel = new Label
        {
            FontSize = 13,
            VerticalOptions = LayoutOptions.Center
        };
        _bangsSummaryLabel.SetDynamicResource(Label.TextColorProperty, "TextMutedColor");

        var addBangBtn = XerUi.CreateButton("+ Add Bang", XerButtonVariant.Primary, height: 44);
        addBangBtn.Clicked += (_, _) => ShowAddBangDialog();

        var resetBangBtn = XerUi.CreateButton("Reset Defaults", XerButtonVariant.Secondary, height: 44);
        resetBangBtn.Clicked += async (_, _) =>
        {
            bool confirm = await ModalHost.ShowConfirmAsync(
                "Reset Bangs",
                "Restore the default site search shortcuts?",
                "Reset",
                "Cancel");
            if (!confirm) return;
            _state.Settings.SiteSearchBangs = SearchEngineService.CreateDefaultBangs();
            _state.SaveSettings();
            RefreshBangsListUi();
        };

        var bangHeaderStack = new VerticalStackLayout { Padding = new Thickness(16, 14), Spacing = 10 };
        var bangTitle = new Label { Text = "Quick Site Bangs", FontSize = 15, FontAttributes = FontAttributes.Bold };
        bangTitle.SetDynamicResource(Label.TextColorProperty, "TextPrimaryColor");
        var bangDesc = new Label
        {
            Text = "Use !keyword query or @keyword query in the omnibox (e.g., !gh or @gh).",
            FontSize = 12.5,
            LineBreakMode = LineBreakMode.WordWrap
        };
        bangDesc.SetDynamicResource(Label.TextColorProperty, "TextMutedColor");
        var bangButtons = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star) },
            ColumnSpacing = 10
        };
        bangButtons.Add(addBangBtn, 0, 0);
        bangButtons.Add(resetBangBtn, 1, 0);

        bangHeaderStack.Add(bangTitle);
        bangHeaderStack.Add(bangDesc);
        bangHeaderStack.Add(_bangsSummaryLabel);
        bangHeaderStack.Add(bangButtons);

        _bangsListHost = new VerticalStackLayout { Spacing = 0 };

        var bangCardStack = new VerticalStackLayout { Spacing = 0 };
        bangCardStack.Add(bangHeaderStack);
        bangCardStack.Add(XerUi.CreateHairline());
        bangCardStack.Add(_bangsListHost);

        var bangsCard = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 10 },
            Content = bangCardStack
        };
        bangsCard.SetDynamicResource(BackgroundColorProperty, "BgCardColor");
        bangsCard.SetDynamicResource(Border.StrokeProperty, "BorderHairlineColor");
        DetailHost.Add(bangsCard);

        RefreshBangsListUi();
    }

    private void RefreshBangsListUi()
    {
        if (_bangsSummaryLabel == null || _bangsListHost == null)
            return;

        var bangs = _state.Settings.SiteSearchBangs;
        _bangsSummaryLabel.Text = $"{bangs.Count} shortcut(s) active (supports !bang and @bang)";
        _bangsListHost.Children.Clear();

        for (int i = 0; i < bangs.Count; i++)
        {
            var bang = bangs[i];
            var row = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition(GridLength.Auto),
                    new ColumnDefinition(GridLength.Star),
                    new ColumnDefinition(GridLength.Auto)
                },
                ColumnSpacing = 10,
                Padding = new Thickness(16, 10),
                MinimumHeightRequest = 52
            };

            var kwBadge = new Border
            {
                StrokeThickness = 1,
                StrokeShape = new RoundRectangle { CornerRadius = 6 },
                Padding = new Thickness(8, 4),
                VerticalOptions = LayoutOptions.Center,
                MinimumWidthRequest = 52
            };
            kwBadge.SetDynamicResource(BackgroundColorProperty, "BgElevatedColor");
            kwBadge.SetDynamicResource(Border.StrokeProperty, "BorderHairlineColor");
            var kwLabel = new Label
            {
                Text = $"!{bang.Keyword}",
                FontFamily = "monospace",
                FontSize = 12.5,
                HorizontalTextAlignment = TextAlignment.Center
            };
            kwLabel.SetDynamicResource(Label.TextColorProperty, "TextPrimaryColor");
            kwBadge.Content = kwLabel;

            var textStack = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
            var nameLbl = new Label { Text = bang.Name, FontSize = 14, LineBreakMode = LineBreakMode.TailTruncation };
            nameLbl.SetDynamicResource(Label.TextColorProperty, "TextPrimaryColor");
            var urlLbl = new Label { Text = bang.UrlTemplate, FontSize = 11.5, LineBreakMode = LineBreakMode.TailTruncation };
            urlLbl.SetDynamicResource(Label.TextColorProperty, "TextMutedColor");
            textStack.Add(nameLbl);
            textStack.Add(urlLbl);

            var delBtn = new XerIconButton
            {
                IconKind = XerIconKind.Close,
                IconSize = 15,
                WidthRequest = 44,
                HeightRequest = 44
            };
            delBtn.SetDynamicResource(XerIconButton.IconTintColorProperty, "TextMutedColor");
            SemanticProperties.SetDescription(delBtn, $"Remove {bang.Name} shortcut");
            var capturedKw = bang.Keyword;
            delBtn.Clicked += (_, _) =>
            {
                _state.Settings.SiteSearchBangs.RemoveAll(b =>
                    string.Equals(b.Keyword, capturedKw, StringComparison.OrdinalIgnoreCase));
                _state.SaveSettings();
                RefreshBangsListUi();
            };

            row.Add(kwBadge, 0, 0);
            var edit = new TapGestureRecognizer();
            edit.Tapped += (_, _) => ShowAddBangDialog(bang);
            textStack.GestureRecognizers.Add(edit);
            SemanticProperties.SetDescription(textStack, $"Edit {bang.Name} shortcut and URL template");
            row.Add(textStack, 1, 0);
            row.Add(delBtn, 2, 0);
            _bangsListHost.Add(row);

            if (i < bangs.Count - 1)
                _bangsListHost.Add(XerUi.CreateHairline());
        }
    }

    private void ShowAddBangDialog(SiteSearchBang? existing = null)
    {
        var kwEntry = new Entry { Placeholder = "arch (without ! or @)", FontSize = 14.5, HeightRequest = 44 };
        var nameEntry = new Entry { Placeholder = "Display name (e.g. Arch Wiki)", FontSize = 14.5, HeightRequest = 44 };
        var tmplEntry = new Entry { Placeholder = "https://wiki.archlinux.org/index.php?search={query}", FontSize = 14, HeightRequest = 44 };

        kwEntry.Text = existing?.Keyword;
        nameEntry.Text = existing?.Name;
        tmplEntry.Text = existing?.UrlTemplate;
        var stack = new VerticalStackLayout { Padding = new Thickness(16, 12), Spacing = 10 };
        stack.Add(XerUi.WrapInput(kwEntry));
        stack.Add(XerUi.WrapInput(nameEntry));
        stack.Add(XerUi.WrapInput(tmplEntry));

        var actions = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star) },
            ColumnSpacing = 10,
            Margin = new Thickness(0, 6, 0, 0)
        };
        var cancelBtn = XerUi.CreateButton("Cancel", XerButtonVariant.Secondary);
        cancelBtn.Clicked += (_, _) => ModalHost.Dismiss();

        var saveBtn = XerUi.CreateButton("Save Bang", XerButtonVariant.Primary);
        saveBtn.Clicked += async (_, _) =>
        {
            var kw = (kwEntry.Text ?? string.Empty).Trim().TrimStart('!', '@');
            var name = string.IsNullOrWhiteSpace(nameEntry.Text) ? kw : nameEntry.Text.Trim();
            var template = (tmplEntry.Text ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(kw) || string.IsNullOrWhiteSpace(template) ||
                !template.Contains("{query}", StringComparison.OrdinalIgnoreCase))
            {
                await ModalHost.ShowAlertAsync("Invalid Shortcut", "Enter a keyword and a URL template containing {query}.");
                return;
            }

            _state.Settings.SiteSearchBangs.RemoveAll(b => string.Equals(b.Keyword, kw, StringComparison.OrdinalIgnoreCase) ||
                (existing != null && string.Equals(b.Keyword, existing.Keyword, StringComparison.OrdinalIgnoreCase)));
            _state.Settings.SiteSearchBangs.Add(new SiteSearchBang
            {
                Keyword = kw,
                Name = name,
                UrlTemplate = template
            });
            _state.SaveSettings();
            ModalHost.Dismiss();
            RefreshBangsListUi();
        };

        actions.Add(cancelBtn, 0, 0);
        actions.Add(saveBtn, 1, 0);
        stack.Add(actions);
        ModalHost.ShowContent(existing == null ? "Add Site Bang" : "Edit Site Bang", stack, centerVertically: true);
    }

    private void BuildPrivacySection()
    {
        var s = _state.Settings;

        // Shield Summary Banner
        var summaryGrid = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) },
            ColumnSpacing = 12,
            Padding = new Thickness(16, 14)
        };
        var shieldBadge = new Border
        {
            WidthRequest = 40,
            HeightRequest = 40,
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 8 },
            Content = new XerIcon { Kind = XerIconKind.ShieldCheck, IconSize = 18 }
        };
        shieldBadge.SetDynamicResource(BackgroundColorProperty, "BadgeGreenSoftColor");
        shieldBadge.SetDynamicResource(Border.StrokeProperty, "BadgeGreenColor");
        ((XerIcon)shieldBadge.Content).SetDynamicResource(XerIcon.TintColorProperty, "BadgeGreenColor");

        var summaryText = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
        var summaryTitle = new Label { Text = "Ad & Tracker Shield", FontSize = 15, FontAttributes = FontAttributes.Bold };
        summaryTitle.SetDynamicResource(Label.TextColorProperty, "TextPrimaryColor");
        var summaryCount = new Label
        {
            Text = $"{_state.Session.TotalAdsBlocked:N0} ads & trackers blocked · {_state.StatusMessage}",
            FontSize = 12.5,
            LineBreakMode = LineBreakMode.WordWrap
        };
        summaryCount.SetDynamicResource(Label.TextColorProperty, "BadgeGreenColor");
        summaryText.Add(summaryTitle);
        summaryText.Add(summaryCount);
        summaryGrid.Add(shieldBadge, 0, 0);
        summaryGrid.Add(summaryText, 1, 0);

        var adBlockSw = new XerSwitch { IsToggled = s.AdBlockEnabled };
        var adBlockRow = XerUi.CreateSwitchRow("AdBlock (Rust Engine)", "Native network & cosmetic filtering", adBlockSw, val =>
        {
            if (_loading) return;
            _state.Settings.AdBlockEnabled = val;
            _state.SaveSettings();
        });

        var trackerSw = new XerSwitch { IsToggled = s.TrackerBlockEnabled };
        var trackerRow = XerUi.CreateSwitchRow("Tracker Blocking", "Block analytics, beacons, and cross-site trackers", trackerSw, val =>
        {
            if (_loading) return;
            _state.Settings.TrackerBlockEnabled = val;
            _state.SaveSettings();
        });

        var httpsSw = new XerSwitch { IsToggled = s.HttpsOnlyMode };
        var httpsRow = XerUi.CreateSwitchRow("HTTPS-Only Mode", "Upgrade plain HTTP connections automatically", httpsSw, val =>
        {
            if (_loading) return;
            _state.Settings.HttpsOnlyMode = val;
            _state.SaveSettings();
        });

        var paramsSw = new XerSwitch { IsToggled = s.StripTrackingParams };
        var paramsRow = XerUi.CreateSwitchRow("Strip URL Tracking Params", "Clean utm_*, fbclid, gclid, and referral tags", paramsSw, val =>
        {
            if (_loading) return;
            _state.Settings.StripTrackingParams = val;
            _state.SaveSettings();
        });

        var cookie3pSw = new XerSwitch { IsToggled = !string.Equals(s.TrackingPreventionLevel, "None", StringComparison.OrdinalIgnoreCase) };
        var cookie3pRow = XerUi.CreateSwitchRow("Block Third-Party Cookies", "Restrict third-party storage across sites", cookie3pSw, val =>
        {
            if (_loading) return;
            _state.Settings.TrackingPreventionLevel = val ? "Strict" : "None";
            _state.SaveSettings();
        });

        var gpcSw = new XerSwitch { IsToggled = s.SendGlobalPrivacyControl };
        var gpcRow = XerUi.CreateSwitchRow("Global Privacy Control (GPC)", "Send Sec-GPC signal and navigator.globalPrivacyControl", gpcSw, val =>
        {
            if (_loading) return;
            _state.Settings.SendGlobalPrivacyControl = val;
            _state.SaveSettings();
        });

        var bannerSw = new XerSwitch { IsToggled = s.BlockCookieBanners };
        var bannerRow = XerUi.CreateSwitchRow("Block Cookie Banners", "Hide cookie consent prompts automatically", bannerSw, val =>
        {
            if (_loading) return;
            _state.Settings.BlockCookieBanners = val;
            _state.SaveSettings();
        });

        var shieldModes = Enum.GetNames<SiteShieldMode>().ToList();
        _shieldModeValueLabel = new Label { Text = s.DefaultShieldMode.ToString() };
        var shieldModeRow = XerUi.CreateSelectorRow("Default Shield Mode", "Applied to sites without a custom override", _shieldModeValueLabel, async () =>
        {
            var picked = await ModalHost.ShowSelectionAsync("Default Shield Mode", shieldModes, _state.Settings.DefaultShieldMode.ToString());
            if (picked != null && Enum.TryParse<SiteShieldMode>(picked, out var mode))
            {
                _state.Settings.DefaultShieldMode = mode;
                _state.SaveSettings();
                _shieldModeValueLabel.Text = mode.ToString();
            }
        });

        var fpModes = Enum.GetNames<FingerprintProtectionMode>().ToList();
        _fingerprintValueLabel = new Label { Text = s.FingerprintProtectionMode.ToString() };
        var fpRow = XerUi.CreateSelectorRow("Fingerprint Protection", "Canvas and WebGL readback hardening", _fingerprintValueLabel, async () =>
        {
            var picked = await ModalHost.ShowSelectionAsync("Fingerprint Protection", fpModes, _state.Settings.FingerprintProtectionMode.ToString());
            if (picked != null && Enum.TryParse<FingerprintProtectionMode>(picked, out var mode))
            {
                _state.Settings.FingerprintProtectionMode = mode;
                _state.SaveSettings();
                _fingerprintValueLabel.Text = mode.ToString();
            }
        });

        DetailHost.Add(XerUi.CreateSectionHeader("Shields & Hardening"));
        DetailHost.Add(XerUi.CreateCardGroup(
            summaryGrid,
            adBlockRow,
            trackerRow,
            httpsRow,
            paramsRow,
            cookie3pRow,
            gpcRow,
            bannerRow,
            shieldModeRow,
            fpRow));

        // Filter Lists Card
        DetailHost.Add(XerUi.CreateSectionHeader("AdBlock Filter Lists"));
        var enabledCount = s.FilterListSubscriptions.Count(sub => sub.Enabled);
        var filterStack = new VerticalStackLayout { Padding = new Thickness(16, 14), Spacing = 10 };
        _filterStatusLabel = new Label
        {
            Text = $"{enabledCount} enabled · {_state.FilterLists.Compiled.TotalRuleCount:N0} compiled rules",
            FontSize = 13,
            LineBreakMode = LineBreakMode.WordWrap
        };
        _filterStatusLabel.SetDynamicResource(Label.TextColorProperty, "TextSecondaryColor");

        _updateFiltersBtn = XerUi.CreateButton("Update Filter Lists Now", XerButtonVariant.Secondary);
        _updateFiltersBtn.Clicked += UpdateFilters_Clicked;

        filterStack.Add(_filterStatusLabel);
        filterStack.Add(_updateFiltersBtn);

        var filterCard = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 10 },
            Content = filterStack
        };
        filterCard.SetDynamicResource(BackgroundColorProperty, "BgCardColor");
        filterCard.SetDynamicResource(Border.StrokeProperty, "BorderHairlineColor");
        DetailHost.Add(filterCard);
    }

    private void BuildImportSection()
    {
        DetailHost.Add(XerUi.CreateSectionHeader("Portable Encrypted Backup"));

        var stack = new VerticalStackLayout { Padding = new Thickness(16, 14), Spacing = 12 };
        var title = new Label
        {
            Text = "Desktop Compatibility (.xerbackup)",
            FontSize = 15,
            FontAttributes = FontAttributes.Bold
        };
        title.SetDynamicResource(Label.TextColorProperty, "TextPrimaryColor");

        var desc = new Label
        {
            Text = "Export or import AES-256-GCM .xerbackup bundles compatible with Xer Desktop. Includes settings, Spaces, tabs, and bookmarks.",
            FontSize = 13,
            LineBreakMode = LineBreakMode.WordWrap
        };
        desc.SetDynamicResource(Label.TextColorProperty, "TextMutedColor");

        var exportBtn = XerUi.CreateButton("Export .xerbackup", XerButtonVariant.Primary);
        exportBtn.Clicked += ExportBackup_Clicked;

        var importBtn = XerUi.CreateButton("Import .xerbackup", XerButtonVariant.Secondary);
        importBtn.Clicked += ImportBackup_Clicked;

        stack.Add(title);
        stack.Add(desc);
        stack.Add(exportBtn);
        stack.Add(importBtn);

        var card = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 10 },
            Content = stack
        };
        card.SetDynamicResource(BackgroundColorProperty, "BgCardColor");
        card.SetDynamicResource(Border.StrokeProperty, "BorderHairlineColor");
        DetailHost.Add(card);
    }

    private void BuildAboutSection()
    {
        DetailHost.Add(XerUi.CreateSectionHeader("Application"));

        var headerGrid = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) },
            ColumnSpacing = 14,
            Padding = new Thickness(16, 16)
        };
        var logo = new Image
        {
            Source = "logo.png",
            WidthRequest = 40,
            HeightRequest = 40,
            VerticalOptions = LayoutOptions.Center
        };
        var titleStack = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
        var verLabel = new Label
        {
            Text = $"Xer Mobile {_state.Updates.InstalledVersion}",
            FontSize = 16,
            FontAttributes = FontAttributes.Bold
        };
        verLabel.SetDynamicResource(Label.TextColorProperty, "TextPrimaryColor");
        var archLabel = new Label
        {
            Text = "Shared SearchBrowser.Core + Rust AdBlock",
            FontSize = 13,
            LineBreakMode = LineBreakMode.WordWrap
        };
        archLabel.SetDynamicResource(Label.TextColorProperty, "TextMutedColor");
        titleStack.Add(verLabel);
        titleStack.Add(archLabel);
        headerGrid.Add(logo, 0, 0);
        headerGrid.Add(titleStack, 1, 0);

        var statusRow = CreateInfoRow("AdBlock Engine", _state.StatusMessage);
        var privacyRow = CreateInfoRow("Telemetry", "Local-first · Zero Telemetry");

        DetailHost.Add(XerUi.CreateCardGroup(headerGrid, statusRow, privacyRow));

        BuildUpdatesSection();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (_initialLibraryRoute is { } route)
        {
            _initialLibraryRoute = null;
            Dispatcher.Dispatch(async () => await Navigation.PushAsync(route == "History" ? new HistoryPage(_state) : new LibraryPage(_state, route)));
        }
        _state.Updates.PropertyChanged += Updates_PropertyChanged;
        RefreshUpdateUi();
    }

    protected override void OnDisappearing()
    {
        _state.Updates.PropertyChanged -= Updates_PropertyChanged;
        base.OnDisappearing();
    }

    private void Updates_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) =>
        MainThread.BeginInvokeOnMainThread(RefreshUpdateUi);

    public Task StartUpdateAsync() => _state.Updates.CheckAndUpdateAsync(size =>
        ModalHost.ShowConfirmAsync("Mobile data", $"The update needs to download an APK ({size / 1048576d:F1} MB) to verify its Android version code. Continue using mobile data?", "Continue", "Cancel"));

    private void BuildUpdatesSection()
    {
        DetailHost.Add(XerUi.CreateSectionHeader("App Updates"));
        _updateVersionsLabel = new Label { FontSize = 15, LineBreakMode = LineBreakMode.WordWrap };
        _updateStatusLabel = new Label { FontSize = 14, LineBreakMode = LineBreakMode.WordWrap };
        _updateLastCheckLabel = new Label { FontSize = 13 };
        _releaseNotesView = new ReleaseNotesView();
        foreach (var label in new[] { _updateVersionsLabel, _updateStatusLabel, _updateLastCheckLabel })
            label.SetDynamicResource(Label.TextColorProperty, "TextPrimaryColor");
        _downloadProgress = new ProgressBar();
        _downloadProgress.SetDynamicResource(ProgressBar.ProgressColorProperty, "TextPrimaryColor");
        _updateActivity = new ActivityIndicator();
        _updateActivity.SetDynamicResource(ActivityIndicator.ColorProperty, "TextPrimaryColor");
        _checkUpdatesBtn = XerUi.CreateButton("Check for updates", XerButtonVariant.Secondary);
        _checkUpdatesBtn.Clicked += async (_, _) => await StartUpdateAsync();
        _cancelUpdateBtn = XerUi.CreateButton("Cancel", XerButtonVariant.Secondary);
        _cancelUpdateBtn.Clicked += (_, _) => _state.Updates.Cancel();
        _allowInstallBtn = XerUi.CreateButton("Allow installation", XerButtonVariant.Secondary);
        _allowInstallBtn.Clicked += (_, _) => _state.Updates.OpenInstallPermission();
        var updateStack = new VerticalStackLayout { Padding = new Thickness(16), Spacing = 12 };
        updateStack.Add(_updateVersionsLabel);
        updateStack.Add(_updateStatusLabel);
        updateStack.Add(_updateLastCheckLabel);
        updateStack.Add(_updateActivity);
        updateStack.Add(_downloadProgress);
        updateStack.Add(_checkUpdatesBtn);
        updateStack.Add(_cancelUpdateBtn);
        updateStack.Add(_allowInstallBtn);
        DetailHost.Add(XerUi.CreateCardGroup(updateStack));
        DetailHost.Add(XerUi.CreateSectionHeader("What's new"));
        DetailHost.Add(_releaseNotesView);
        RefreshUpdateUi();
    }

    private void RefreshUpdateUi()
    {
        if (_updateStatusLabel == null || _checkUpdatesBtn == null) return;
        var update = _state.Updates;
        _updateStatusLabel.Text = update.Message;
        _updateVersionsLabel!.Text = $"Installed: {update.InstalledVersion}" +
            (update.LatestVersion == null ? "" : $"\nLatest compatible: {update.LatestVersion}");
        _updateLastCheckLabel!.Text = update.LastSuccessfulCheck is { } last
            ? $"Last successful check: {last.ToLocalTime():g}" : "Never checked";
        _releaseNotesView!.SetNotes(update.ReleaseNotes);
        _downloadProgress!.Progress = update.Progress;
        _downloadProgress.IsVisible = update.Status == AppUpdateStatus.Downloading;
        _updateActivity!.IsRunning = update.IsBusy;
        _updateActivity.IsVisible = update.IsBusy;
        _checkUpdatesBtn.IsEnabled = !update.IsBusy;
        _checkUpdatesBtn.Text = update.Status is AppUpdateStatus.Error or AppUpdateStatus.Cancelled ? "Retry" : "Check for updates";
        _cancelUpdateBtn!.IsVisible = update.CanCancel || update.NeedsInstallPermission;
        _allowInstallBtn!.IsVisible = update.NeedsInstallPermission;
    }

    private static View CreateInfoRow(string labelText, string valueText)
    {
        var grid = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) },
            ColumnSpacing = 12,
            Padding = new Thickness(16, 12),
            MinimumHeightRequest = 48
        };
        var lbl = new Label { Text = labelText, FontSize = 14, VerticalOptions = LayoutOptions.Center };
        lbl.SetDynamicResource(Label.TextColorProperty, "TextSecondaryColor");
        var val = new Label
        {
            Text = valueText,
            FontSize = 13.5,
            HorizontalTextAlignment = TextAlignment.End,
            VerticalOptions = LayoutOptions.Center,
            LineBreakMode = LineBreakMode.WordWrap
        };
        val.SetDynamicResource(Label.TextColorProperty, "TextMutedColor");
        grid.Add(lbl, 0, 0);
        grid.Add(val, 1, 0);
        return grid;
    }

    private async void UpdateFilters_Clicked(object? sender, EventArgs e)
    {
        if (_updateFiltersBtn == null || _filterStatusLabel == null)
            return;

        _updateFiltersBtn.IsEnabled = false;
        _filterStatusLabel.Text = "Downloading and compiling filter lists...";
        try
        {
            var progress = new Progress<string>(msg =>
                MainThread.BeginInvokeOnMainThread(() => _filterStatusLabel.Text = msg));
            var (updated, errors) = await _state.UpdateFilterListsAsync(progress);
            var enabledCount = _state.Settings.FilterListSubscriptions.Count(sub => sub.Enabled);
            _filterStatusLabel.Text = errors.Count == 0
                ? $"Updated {updated} list(s) · {enabledCount} enabled · {_state.FilterLists.Compiled.TotalRuleCount:N0} rules"
                : $"Updated {updated} list(s), {errors.Count} warning(s) · {_state.FilterLists.Compiled.TotalRuleCount:N0} rules";
        }
        finally
        {
            _updateFiltersBtn.IsEnabled = true;
        }
    }

    private async void ExportBackup_Clicked(object? sender, EventArgs e)
    {
        var passphrase = await ModalHost.ShowPromptAsync(
            "Export Encrypted Backup",
            "Enter a passphrase (minimum 12 characters) to encrypt your .xerbackup bundle:",
            confirmText: "Export",
            cancelText: "Cancel",
            placeholder: "Passphrase (12+ characters)",
            isPassword: true);
        if (string.IsNullOrEmpty(passphrase))
            return;

        try
        {
            var bytes = _state.ExportPortableBackupBytes(passphrase);
            var fileName = $"XerBackup-{DateTime.UtcNow:yyyyMMdd-HHmm}.xerbackup";
            var tempPath = System.IO.Path.Combine(FileSystem.CacheDirectory, fileName);
            await File.WriteAllBytesAsync(tempPath, bytes);

            await Share.Default.RequestAsync(new ShareFileRequest
            {
                Title = "Export Xer Backup",
                File = new ShareFile(tempPath)
            });
        }
        catch (Exception ex)
        {
            await ModalHost.ShowAlertAsync("Export Failed", ex.Message);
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

            var passphrase = await ModalHost.ShowPromptAsync(
                "Decrypt Portable Backup",
                "Enter the backup passphrase:",
                confirmText: "Import",
                cancelText: "Cancel",
                placeholder: "Passphrase",
                isPassword: true);
            if (string.IsNullOrEmpty(passphrase))
                return;

            using var stream = await picked.OpenReadAsync();
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms);

            _state.ImportPortableBackupBytes(ms.ToArray(), passphrase);
            await _state.ReloadFilterListsAsync();

            if (_activeCategory != null)
                RenderCategoryDetail(_activeCategory);

            await ModalHost.ShowAlertAsync("Import Complete", "Settings, Spaces, Tabs, and Bookmarks restored.");
        }
        catch (Exception ex)
        {
            await ModalHost.ShowAlertAsync("Import Failed", ex.Message);
        }
    }
}
