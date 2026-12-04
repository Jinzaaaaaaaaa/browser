using System.IO;
using System.Windows;
using System.Windows.Controls;
using SearchBrowser.Models;
using SearchBrowser.Services;
using SearchBrowser.Views;
using Xunit;

namespace SearchBrowser.Tests;

[Collection("WPF tests")]
public sealed class StartupLayoutTests
{
    [Theory]
    [InlineData(BrowserLayoutMode.TopBar, false, false)]
    [InlineData(BrowserLayoutMode.Sidebar, false, true)]
    [InlineData(BrowserLayoutMode.Sidebar, true, false)]
    public async Task SavedLayout_IsAppliedBeforeWindowIsShown(BrowserLayoutMode mode, bool collapsed, bool showBookmarks)
    {
        await WpfTestHost.RunAsync(app =>
        {
            var directory = Path.Combine(Path.GetTempPath(), $"StartupLayout_{Guid.NewGuid():N}");
            var storage = new StorageService(directory);
            var settings = new AppSettings
            {
                LayoutMode = mode, SidebarCollapsed = collapsed, SidebarWidth = 300,
                ShowBookmarksBar = showBookmarks, AutoUpdateFilterLists = false
            };
            var filters = new FilterListService(storage);
            void Set(string name, object value) => typeof(App).GetProperty(name)!.SetValue(app, value);
            Set(nameof(App.Storage), storage);
            Set(nameof(App.Settings), settings);
            Set(nameof(App.Session), storage.LoadSession());
            Set(nameof(App.FilterLists), filters);
            Set(nameof(App.AdBlock), new AdBlockService(filters));
            Set(nameof(App.EnvironmentManager), new WebViewEnvironmentManager(storage, () => settings));
            Set(nameof(App.Favicons), new FaviconService(storage));
            var window = new MainWindow(app);
            try
            {
                Assert.False(window.IsLoaded);
                var topStrip = (Border)window.FindName("TopBarModeStrip");
                var sidebar = (ColumnDefinition)window.FindName("SidebarCol");
                var bookmarks = (FrameworkElement)window.FindName("BookmarksBar");
                Assert.Equal(mode == BrowserLayoutMode.TopBar ? Visibility.Visible : Visibility.Collapsed, topStrip.Visibility);
                Assert.Equal(mode == BrowserLayoutMode.Sidebar && !collapsed ? 300 : 0, sidebar.Width.Value);
                Assert.Equal(showBookmarks ? Visibility.Visible : Visibility.Collapsed, bookmarks.Visibility);
            }
            finally
            {
                window.Close();
                Directory.Delete(directory, recursive: true);
            }
            return Task.CompletedTask;
        });
    }
}
