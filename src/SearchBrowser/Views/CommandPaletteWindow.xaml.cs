using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using SearchBrowser.Helpers;
using SearchBrowser.Models;
using SearchBrowser.Services;

namespace SearchBrowser.Views;

public enum PaletteItemKind
{
    Navigate,
    Tab,
    History,
    Suggestion,
    Command
}

public sealed class PaletteItem
{
    public PaletteItemKind Kind { get; init; }
    public string Icon { get; init; } = "→";
    public string Title { get; init; } = string.Empty;
    public string Subtitle { get; init; } = string.Empty;
    public string Badge { get; init; } = string.Empty;
    public string? Url { get; init; }
    public string? SpaceId { get; init; }
    public string? TabId { get; init; }
    public string? CommandId { get; init; }
}

public partial class CommandPaletteWindow : Window
{
    private readonly App _app;
    private readonly Space? _privateSpace;
    private readonly List<PaletteItem> _commands;
    private CancellationTokenSource? _suggestCts;
    private bool _isClosing;

    public event EventHandler<PaletteItem>? ItemSelected;

    public CommandPaletteWindow(App app, Window owner, string? initialQuery = null, Space? privateSpace = null)
    {
        InitializeComponent();
        _app = app;
        _privateSpace = privateSpace;
        Owner = owner;

        _commands =
        [
            new() { Kind = PaletteItemKind.Command, Icon = "◫", Title = "Toggle Reading Mode", Subtitle = "Distraction-free article view", Badge = ShortcutService.GetEffectiveGesture("ReadingMode", _app.Settings), CommandId = "reader" },
            new() { Kind = PaletteItemKind.Command, Icon = "⧉", Title = "Picture-in-Picture", Subtitle = "Pop out video or page floating window", Badge = ShortcutService.GetEffectiveGesture("PictureInPicture", _app.Settings), CommandId = "pip" },
            new() { Kind = PaletteItemKind.Command, Icon = "⊘", Title = "Zap / Hide Element", Subtitle = "Click page elements to hide them persistently", Badge = ShortcutService.GetEffectiveGesture("ElementZapper", _app.Settings), CommandId = "zapper" },
            new() { Kind = PaletteItemKind.Command, Icon = "▥", Title = "Split View (Add Pane)", Subtitle = "View up to 4 panes side-by-side", Badge = ShortcutService.GetEffectiveGesture("SplitView", _app.Settings), CommandId = "split" },
            new() { Kind = PaletteItemKind.Command, Icon = "⎙", Title = "Print Page", Subtitle = "Print or save page as PDF", Badge = ShortcutService.GetEffectiveGesture("PrintPage", _app.Settings), CommandId = "print" },
            new() { Kind = PaletteItemKind.Command, Icon = "💾", Title = "Save Page As", Subtitle = "Save webpage HTML to disk", Badge = ShortcutService.GetEffectiveGesture("SavePageAs", _app.Settings), CommandId = "save-as" },
            new() { Kind = PaletteItemKind.Command, Icon = "<>", Title = "View Page Source", Subtitle = "Inspect raw HTML source in a new tab", Badge = ShortcutService.GetEffectiveGesture("ViewSource", _app.Settings), CommandId = "view-source" },
            new() { Kind = PaletteItemKind.Command, Icon = "📊", Title = "Task Manager & Memory Monitor", Subtitle = "Inspect tab RAM usage and sleep inactive tabs", Badge = ShortcutService.GetEffectiveGesture("TaskManager", _app.Settings), CommandId = "task-manager" },
            new() { Kind = PaletteItemKind.Command, Icon = "☾", Title = "Sleep Background Tabs", Subtitle = "Suspend inactive tabs to free RAM immediately", Badge = "Memory", CommandId = "sleep-tabs" },
            new() { Kind = PaletteItemKind.Command, Icon = "◧", Title = "Toggle Sidebar", Subtitle = "Show or hide vertical sidebar", Badge = ShortcutService.GetEffectiveGesture("ToggleSidebar", _app.Settings), CommandId = "sidebar" },
            new() { Kind = PaletteItemKind.Command, Icon = "⊟", Title = "Switch Layout (Sidebar / Top Bar)", Subtitle = "Alternate between vertical sidebar and top strip", Badge = ShortcutService.GetEffectiveGesture("SwitchLayout", _app.Settings), CommandId = "layout" },
            new() { Kind = PaletteItemKind.Command, Icon = "⌘", Title = "New Window", Subtitle = "Open an additional browser window", Badge = ShortcutService.GetEffectiveGesture("NewWindow", _app.Settings), CommandId = "new-window" },
            new() { Kind = PaletteItemKind.Command, Icon = "🕶", Title = "New Private Window", Subtitle = "InPrivate window with isolated memory session", Badge = ShortcutService.GetEffectiveGesture("NewPrivateWindow", _app.Settings), CommandId = "new-private" },
            new() { Kind = PaletteItemKind.Command, Icon = "🔑", Title = "Autofill Password from Vault", Subtitle = "Fill saved DPAPI credentials into active page", Badge = ShortcutService.GetEffectiveGesture("AutofillVault", _app.Settings), CommandId = "autofill" },
            new() { Kind = PaletteItemKind.Command, Icon = "◐", Title = "Toggle Theme (Dark / Light)", Subtitle = "Switch browser appearance", Badge = "Theme", CommandId = "theme" },
            new() { Kind = PaletteItemKind.Command, Icon = "✦", Title = "New Space", Subtitle = "Create an isolated workspace", Badge = "Space", CommandId = "new-space" },
            new() { Kind = PaletteItemKind.Command, Icon = "▤", Title = "New Folder", Subtitle = "Create a pinned folder in current Space", Badge = "Folder", CommandId = "new-folder" },
            new() { Kind = PaletteItemKind.Command, Icon = "🧩", Title = "Extensions", Subtitle = "Manage Chromium WebView2 extensions", Badge = "Settings", CommandId = "extensions" },
            new() { Kind = PaletteItemKind.Command, Icon = "🔐", Title = "Passwords & Vault", Subtitle = "Manage local encrypted logins", Badge = "Settings", CommandId = "passwords" },
            new() { Kind = PaletteItemKind.Command, Icon = "⇄", Title = "Import Bookmarks / Backup", Subtitle = "Import from Chrome/Edge/Brave/Arc or export backup", Badge = "Settings", CommandId = "import" },
            new() { Kind = PaletteItemKind.Command, Icon = "◷", Title = "History", Subtitle = "Browse visited pages", Badge = ShortcutService.GetEffectiveGesture("History", _app.Settings), CommandId = "history" },
            new() { Kind = PaletteItemKind.Command, Icon = "↓", Title = "Downloads", Subtitle = "Inspect active and completed downloads", Badge = ShortcutService.GetEffectiveGesture("Downloads", _app.Settings), CommandId = "downloads" },
            new() { Kind = PaletteItemKind.Command, Icon = "⚙", Title = "Settings", Subtitle = "Search engine, ad blocker, shortcuts, and more", Badge = ShortcutService.GetEffectiveGesture("Settings", _app.Settings), CommandId = "settings" },
            new() { Kind = PaletteItemKind.Command, Icon = "⌘", Title = "Developer Tools", Subtitle = "Open WebView2 DevTools for active pane", Badge = ShortcutService.GetEffectiveGesture("DevTools", _app.Settings), CommandId = "devtools" }
        ];

        PositionOverOwner(owner);

        if (!string.IsNullOrWhiteSpace(initialQuery) && !initialQuery.Equals("search://newtab", StringComparison.OrdinalIgnoreCase))
        {
            InputBox.Text = initialQuery;
        }

        RebuildResults(InputBox.Text);

        Loaded += (_, _) =>
        {
            Win32WindowHelper.ApplyWindowChromeEffects(this, _app.IsDarkTheme);
            InputBox.Focus();
            InputBox.SelectAll();

            if (MotionSettings.IsMotionEnabled())
            {
                PaletteTranslate.Y = -12;
                PaletteRootBorder.Opacity = 0;
                var daY = new DoubleAnimation(-12, 0, new Duration(TimeSpan.FromMilliseconds(160)))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                var daO = new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(160)))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                PaletteTranslate.BeginAnimation(TranslateTransform.YProperty, daY);
                PaletteRootBorder.BeginAnimation(OpacityProperty, daO);
            }
            else
            {
                PaletteTranslate.Y = 0;
                PaletteRootBorder.Opacity = 1;
            }
        };

        Deactivated += (_, _) => SafeClose();
    }

    private void PositionOverOwner(Window owner)
    {
        if (owner.WindowState == WindowState.Maximized)
        {
            var workArea = SystemParameters.WorkArea;
            Left = workArea.Left + (workArea.Width - Width) / 2;
            Top = workArea.Top + Math.Max(48, workArea.Height * 0.14);
        }
        else
        {
            Left = owner.Left + (owner.Width - Width) / 2;
            Top = owner.Top + Math.Max(48, owner.Height * 0.14);
        }
    }

    private void InputBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        PlaceholderText.Visibility = string.IsNullOrEmpty(InputBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;

        RebuildResults(InputBox.Text);
    }

    private void RebuildResults(string rawQuery)
    {
        _suggestCts?.Cancel();
        _suggestCts?.Dispose();
        _suggestCts = null;

        var query = (rawQuery ?? string.Empty).Trim();
        var items = new List<PaletteItem>();

        var tabSourceSpaces = _privateSpace != null ? [_privateSpace] : _app.Session.Spaces.AsEnumerable();
        var candidateUrls = tabSourceSpaces
            .SelectMany(s => s.Tabs.Select(t => t.Url))
            .Concat(_privateSpace == null ? _app.History.Select(h => h.Url) : []);

        if (query.StartsWith('>'))
        {
            var cmdFilter = query[1..].Trim();
            var matchedCmds = string.IsNullOrEmpty(cmdFilter)
                ? _commands
                : _commands.Where(c =>
                    c.Title.Contains(cmdFilter, StringComparison.OrdinalIgnoreCase) ||
                    c.Subtitle.Contains(cmdFilter, StringComparison.OrdinalIgnoreCase));
            items.AddRange(matchedCmds);
        }
        else if (query.StartsWith('@') || query.StartsWith('!'))
        {
            if (SearchEngineService.TryMatchBang(query, _app.Settings, out var matchedBang, out var bangQuery) && matchedBang != null)
            {
                var resolved = SearchEngineService.ResolveInput(query, _app.Settings);
                items.Add(new PaletteItem
                {
                    Kind = PaletteItemKind.Navigate,
                    Icon = "⚡",
                    Title = string.IsNullOrEmpty(bangQuery)
                        ? $"Open {matchedBang.Name}"
                        : $"Search {matchedBang.Name} for \"{bangQuery}\"",
                    Subtitle = resolved,
                    Badge = $"@{matchedBang.Keyword}",
                    Url = resolved
                });
            }

            var partial = query[1..].Split(' ', 2)[0];
            var bangs = _app.Settings.SiteSearchBangs is { Count: > 0 }
                ? _app.Settings.SiteSearchBangs
                : SearchEngineService.CreateDefaultBangs();

            foreach (var b in bangs.Where(b =>
                         string.IsNullOrEmpty(partial) ||
                         b.Keyword.StartsWith(partial, StringComparison.OrdinalIgnoreCase) ||
                         b.Name.Contains(partial, StringComparison.OrdinalIgnoreCase)))
            {
                if (matchedBang != null && string.Equals(b.Keyword, matchedBang.Keyword, StringComparison.OrdinalIgnoreCase))
                    continue;

                items.Add(new PaletteItem
                {
                    Kind = PaletteItemKind.Navigate,
                    Icon = "⚡",
                    Title = $"Search {b.Name}",
                    Subtitle = $"Type @{b.Keyword} <query>",
                    Badge = $"@{b.Keyword}",
                    Url = SearchEngineService.ResolveInput($"@{b.Keyword}", _app.Settings)
                });
            }
        }
        else
        {
            if (!string.IsNullOrEmpty(query))
            {
                var resolved = SearchEngineService.ResolveInput(query, _app.Settings);
                bool looksLikeUrl = SearchSuggestionService.IsLikelyNavigationInput(query, _app.Settings);
                items.Add(new PaletteItem
                {
                    Kind = PaletteItemKind.Navigate,
                    Icon = looksLikeUrl ? "↗" : "⌕",
                    Title = looksLikeUrl ? $"Go to {resolved}" : $"Search {_app.Settings.SearchEngine} for \"{query}\"",
                    Subtitle = resolved,
                    Badge = looksLikeUrl ? "Open URL" : _app.Settings.SearchEngine,
                    Url = resolved
                });
            }

            // Open tabs across current private window or all spaces
            var tabMatches = tabSourceSpaces
                .SelectMany(s => s.Tabs.Select(t => (Space: s, Tab: t)))
                .Where(x => string.IsNullOrEmpty(query) ||
                            x.Tab.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                            x.Tab.Url.Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(x => x.Tab.IsPinned)
                .ThenByDescending(x => x.Tab.LastActiveUtc)
                .Take(6);

            foreach (var (space, tab) in tabMatches)
            {
                items.Add(new PaletteItem
                {
                    Kind = PaletteItemKind.Tab,
                    Icon = tab.IsPinned ? "★" : "◻",
                    Title = tab.Title,
                    Subtitle = tab.IsNewTabPage ? "search://newtab" : tab.Url,
                    Badge = $"{space.Icon} {space.Name}",
                    SpaceId = space.Id,
                    TabId = tab.Id
                });
            }

            // Matching history (omitted in Private window, excludes noisy auth URLs)
            if (_privateSpace == null)
            {
                var historyMatches = _app.History
                    .Where(h => !string.IsNullOrWhiteSpace(h.Url) &&
                                !h.Url.StartsWith("search://", StringComparison.OrdinalIgnoreCase) &&
                                !SearchSuggestionService.IsNoisyAuthUrl(h.Url) &&
                                (string.IsNullOrEmpty(query) ||
                                 h.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                                 h.Url.Contains(query, StringComparison.OrdinalIgnoreCase)))
                    .DistinctBy(h => h.Url, StringComparer.OrdinalIgnoreCase)
                    .Take(6);

                foreach (var h in historyMatches)
                {
                    items.Add(new PaletteItem
                    {
                        Kind = PaletteItemKind.History,
                        Icon = "◷",
                        Title = string.IsNullOrWhiteSpace(h.Title) ? h.Url : h.Title,
                        Subtitle = h.Url,
                        Badge = "History",
                        Url = h.Url
                    });
                }
            }

            // Matching commands
            var cmdMatches = string.IsNullOrEmpty(query)
                ? _commands.Take(4)
                : _commands.Where(c =>
                    c.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    c.Subtitle.Contains(query, StringComparison.OrdinalIgnoreCase)).Take(4);

            items.AddRange(cmdMatches);
        }

        ResultsList.ItemsSource = items;
        if (items.Count > 0)
            ResultsList.SelectedIndex = 0;

        if (SearchSuggestionService.ShouldQueryRemoteSuggestions(query, _app.Settings, _privateSpace != null))
        {
            var cts = new CancellationTokenSource();
            _suggestCts = cts;
            _ = FetchRemoteSuggestionsAsync(query, items, cts.Token);
        }
    }

    private async Task FetchRemoteSuggestionsAsync(string query, List<PaletteItem> baseItems, CancellationToken ct)
    {
        try
        {
            await Task.Delay(160, ct);
            var suggestions = await SearchSuggestionService.FetchSuggestionsAsync(query, _app.Settings, ct, isPrivate: _privateSpace != null);
            if (ct.IsCancellationRequested || _isClosing || suggestions.Count == 0)
                return;

            if (!string.Equals(InputBox.Text.Trim(), query, StringComparison.Ordinal))
                return;

            var merged = new List<PaletteItem>(baseItems);
            var seenTitles = new HashSet<string>(
                merged.Select(m => m.Title),
                StringComparer.OrdinalIgnoreCase);

            foreach (var s in suggestions)
            {
                if (!seenTitles.Add(s) || string.Equals(s, query, StringComparison.OrdinalIgnoreCase))
                    continue;

                merged.Add(new PaletteItem
                {
                    Kind = PaletteItemKind.Suggestion,
                    Icon = "⌕",
                    Title = s,
                    Subtitle = $"Search {_app.Settings.SearchEngine}",
                    Badge = "Suggest",
                    Url = SearchEngineService.BuildSearchUrl(s, _app.Settings)
                });
            }

            int prevIdx = ResultsList.SelectedIndex;
            ResultsList.ItemsSource = merged;
            if (merged.Count > 0)
                ResultsList.SelectedIndex = Math.Clamp(prevIdx >= 0 ? prevIdx : 0, 0, merged.Count - 1);
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer keystroke
        }
    }

    private void InputBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            SafeClose();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Down)
        {
            if (ResultsList.Items.Count > 0)
            {
                ResultsList.SelectedIndex = (ResultsList.SelectedIndex + 1) % ResultsList.Items.Count;
                ResultsList.ScrollIntoView(ResultsList.SelectedItem);
            }
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Up)
        {
            if (ResultsList.Items.Count > 0)
            {
                ResultsList.SelectedIndex = ResultsList.SelectedIndex <= 0
                    ? ResultsList.Items.Count - 1
                    : ResultsList.SelectedIndex - 1;
                ResultsList.ScrollIntoView(ResultsList.SelectedItem);
            }
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter)
        {
            ExecuteSelected();
            e.Handled = true;
        }
    }

    private void ResultsList_MouseClick(object sender, MouseButtonEventArgs e) => ExecuteSelected();

    private void ResultsList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (ResultsList.SelectedItem != null)
            ExecuteSelected();
    }

    private void ExecuteSelected()
    {
        if (ResultsList.SelectedItem is PaletteItem item)
        {
            ItemSelected?.Invoke(this, item);
            SafeClose();
            return;
        }

        var raw = InputBox.Text.Trim();
        if (!string.IsNullOrEmpty(raw))
        {
            var resolved = SearchEngineService.ResolveInput(raw, _app.Settings);
            ItemSelected?.Invoke(this, new PaletteItem
            {
                Kind = PaletteItemKind.Navigate,
                Title = resolved,
                Url = resolved
            });
            SafeClose();
        }
    }

    private void SafeClose()
    {
        if (_isClosing)
            return;
        _isClosing = true;
        _suggestCts?.Cancel();
        _suggestCts?.Dispose();
        _suggestCts = null;

        if (!MotionSettings.IsMotionEnabled())
        {
            try { Close(); } catch { }
            return;
        }

        var daY = new DoubleAnimation(0, -8, new Duration(TimeSpan.FromMilliseconds(110)))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        var daO = new DoubleAnimation(1, 0, new Duration(TimeSpan.FromMilliseconds(110)))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        daO.Completed += (_, _) =>
        {
            try { Close(); } catch { }
        };
        PaletteTranslate.BeginAnimation(TranslateTransform.YProperty, daY);
        PaletteRootBorder.BeginAnimation(OpacityProperty, daO);
    }
}
