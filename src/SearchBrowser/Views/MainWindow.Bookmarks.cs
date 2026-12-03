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
    private void BookmarkStarBtn_Click(object sender, RoutedEventArgs e) => ToggleBookmarkActiveTab();

    private void ToggleBookmarkActiveTab()
    {
        if (_activeTab == null || _activeTab.IsNewTabPage) return;

        var existing = _app.Bookmarks.FirstOrDefault(b => string.Equals(b.Url, _activeTab.Url, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            _app.Bookmarks.Remove(existing);
            _app.SaveBookmarks();
        }
        else
        {
            var title = string.IsNullOrWhiteSpace(_activeTab.Title) ? _activeTab.DisplayHost : _activeTab.Title;
            var bm = new BookmarkItem
            {
                Title = title,
                Url = _activeTab.Url,
                Folder = "Bookmarks Bar"
            };
            _app.Bookmarks.Add(bm);
            _app.SaveBookmarks();
            AnimationHelper.PopElement(BookmarkStarBtn, 1.4, 15, 450);
        }
        UpdateActiveTabChrome();
    }

    private void ToggleBookmarksBar()
    {
        _app.Settings.ShowBookmarksBar = !_app.Settings.ShowBookmarksBar;
        AnimationHelper.AnimateHeightToggle(BookmarksBar, 32, _app.Settings.ShowBookmarksBar, 220);
        _app.Storage.SaveSettings(_app.Settings);
        if (_app.Settings.ShowBookmarksBar)
        {
            RefreshBookmarksBar();
        }
    }

    private void HideBookmarksBarBtn_Click(object sender, RoutedEventArgs e)
    {
        _app.Settings.ShowBookmarksBar = false;
        AnimationHelper.AnimateHeightToggle(BookmarksBar, 32, show: false, ms: 220);
        _app.Storage.SaveSettings(_app.Settings);
    }

    private void BookmarksBar_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        var menu = new ContextMenu();
        menu.Items.Add(CreateMenuItem("Hide bookmarks bar", "\uE711", Gesture("ToggleBookmarksBar"), (_, _) => ToggleBookmarksBar()));
        menu.Items.Add(new Separator());
        menu.Items.Add(CreateMenuItem("Bookmarks manager", "\uE8D4", Gesture("Bookmarks"), (_, _) => OpenSettings("Bookmarks")));
        menu.PlacementTarget = BookmarksBar;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private void RefreshBookmarksBar()
    {
        var items = _app.Bookmarks
            .Where(b => b.Folder == "Bookmarks Bar" || string.IsNullOrEmpty(b.Folder))
            .ToList();

        foreach (var item in items)
        {
            if (item.FaviconImage == null)
            {
                var cached = _app.Favicons.TryGetCached(item.DisplayHost);
                if (cached != null)
                {
                    item.FaviconImage = cached;
                }
                else if (!_isPrivate && _app.Settings.EnableRemoteFavicons && !string.IsNullOrWhiteSpace(item.Url))
                {
                    _ = LoadBookmarkFaviconAsync(item);
                }
            }
        }

        BookmarksBarList.ItemsSource = items;
    }

    private async Task LoadBookmarkFaviconAsync(BookmarkItem item)
    {
        if (_isPrivate || !_app.Settings.EnableRemoteFavicons)
            return;

        try
        {
            var host = item.DisplayHost;
            if (string.IsNullOrWhiteSpace(host) || host == "New Tab")
                return;

            var googleUrl = $"https://www.google.com/s2/favicons?domain={Uri.EscapeDataString(host)}&sz=64";
            var img = await _app.Favicons.FetchAndCacheAsync(host, googleUrl);
            if (img != null)
            {
                _ = Dispatcher.BeginInvoke(() => item.FaviconImage = img);
                return;
            }

            var ddgUrl = $"https://icons.duckduckgo.com/ip3/{Uri.EscapeDataString(host)}.ico";
            var ddgImg = await _app.Favicons.FetchAndCacheAsync(host, ddgUrl);
            if (ddgImg != null)
            {
                _ = Dispatcher.BeginInvoke(() => item.FaviconImage = ddgImg);
                return;
            }

        }
        catch
        {
            // Monogram fallback
        }
    }

    private void BookmarksManagerBtn_Click(object sender, RoutedEventArgs e) => OpenSettings("Bookmarks");

    private void BookmarkItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: BookmarkItem item } && !string.IsNullOrWhiteSpace(item.Url))
        {
            if (_activeTab != null && _activeTab.IsNewTabPage)
            {
                NavigateTab(_activeTab, item.Url);
            }
            else
            {
                OpenNewTab(item.Url, switchToTab: true);
            }
        }
    }

    private void BookmarkItem_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: BookmarkItem item }) return;

        var menu = new ContextMenu();
        menu.Items.Add(CreateMenuItem("Open in new tab", "\uE710", string.Empty, (_, _) => OpenNewTab(item.Url, switchToTab: true)));
        menu.Items.Add(CreateMenuItem("Open in split view", "\uE749", string.Empty, (_, _) =>
        {
            var tab = OpenNewTab(item.Url, switchToTab: false);
            OpenTabInSplitView(tab);
        }));
        menu.Items.Add(new Separator());
        menu.Items.Add(CreateMenuItem("Copy URL", "\uE8C8", string.Empty, (_, _) =>
        {
            try { Clipboard.SetText(item.Url); } catch { }
        }));
        menu.Items.Add(CreateMenuItem("Edit bookmark...", "\uE70F", string.Empty, (_, _) =>
        {
            var dlg = new SimpleInputDialog("Edit Bookmark", item.Title, "Save") { Owner = this };
            if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.Value))
            {
                item.Title = dlg.Value.Trim();
                _app.SaveBookmarks();
                RefreshBookmarksBar();
            }
        }));
        menu.Items.Add(CreateMenuItem("Delete bookmark", "\uE74D", string.Empty, (_, _) =>
        {
            _app.Bookmarks.Remove(item);
            _app.SaveBookmarks();
            UpdateActiveTabChrome();
        }));
        menu.Items.Add(new Separator());
        menu.Items.Add(CreateMenuItem("Hide bookmarks bar", "\uE711", Gesture("ToggleBookmarksBar"), (_, _) => ToggleBookmarksBar()));

        menu.PlacementTarget = sender as UIElement;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
        e.Handled = true;
    }

}
