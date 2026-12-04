using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Threading;
using SearchBrowser.Controls;
using SearchBrowser.Models;
using SearchBrowser.Views;
using Xunit;

namespace SearchBrowser.Tests;

[Collection("WPF tests")]
public sealed class DesktopSurfaceTests
{
    [Fact]
    public async Task NewTabUpdateButtonStartsUpdateRequestAndShowsBusyState()
    {
        await WpfTestHost.RunAsync(app =>
        {
            var view = new NewTabView();
            try
            {
                var release = new SearchBrowser.Services.AppUpdateService.ReleaseCheckResult(true, true, false, "Fixture", "v1.4.11");
                view.UpdateReleaseState(release);
                var button = (Button)view.FindName("UpdatePillActionBtn");
                Assert.Equal("Update", button.Content);
                int requests = 0;
                view.UpdateActionRequested += (_, requested) => { Assert.Same(release, requested); requests++; };
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, requests);
                view.SetUpdateActionStatus("Downloading update…");
                Assert.False(button.IsEnabled);
                view.SetUpdateActionStatus("Update");
                Assert.True(button.IsEnabled);
            }
            finally { view.Dispose(); }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task SurfaceTextMeetsContrastOnDarkAndLightInputHoverAndSelection()
    {
        await WpfTestHost.RunAsync(app =>
        {
            foreach (string theme in new[] { "Dark", "Light" })
            {
                var resources = new ResourceDictionary { Source = new Uri($"/Xer;component/Themes/{theme}Theme.xaml", UriKind.Relative) };
                Color ColorOf(string key) => ((SolidColorBrush)resources[key]).Color;
                double Luminance(Color color)
                {
                    double Channel(byte value) { double c = value / 255d; return c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4); }
                    return .2126 * Channel(color.R) + .7152 * Channel(color.G) + .0722 * Channel(color.B);
                }
                double Contrast(string foreground, string background)
                {
                    double a = Luminance(ColorOf(foreground)), b = Luminance(ColorOf(background));
                    return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
                }
                Assert.True(Contrast("TextMutedBrush", "BgCardBrush") >= 4.5, $"{theme} search placeholder");
                foreach (string background in new[] { "BgCanvasBrush", "BgElevatedBrush", "BgHoverBrush" })
                    Assert.True(Contrast("TextSecondaryBrush", background) >= 4.5, $"{theme} metadata on {background}");
            }
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData("README.MD", SurfaceIconKind.Document)]
    [InlineData("drawing.SVG", SurfaceIconKind.Image)]
    [InlineData("photo.png", SurfaceIconKind.Image)]
    [InlineData("clip.mp4", SurfaceIconKind.Video)]
    [InlineData("backup.tar.xz", SurfaceIconKind.Archive)]
    [InlineData("setup.MSI", SurfaceIconKind.Package)]
    [InlineData("unknown.extension", SurfaceIconKind.Document)]
    public void FileTypeVectorsUseSafeExtensionFallback(string filename, SurfaceIconKind expected) => Assert.Equal(expected, SurfaceIcon.ForFile(filename));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ToolbarTogglePreviewAndOrderFollowSavedState(bool saveSucceeds)
    {
        await WpfTestHost.RunAsync(app =>
        {
            DesktopToolbarPreferences? saved = null;
            var window = new ToolbarCustomizationWindow(null, value => { saved = value; return saveSucceeds; });
            try
            {
                window.Show(); window.UpdateLayout();
                CheckBox Toggle() => Descendants<CheckBox>(window).Single(c => AutomationProperties.GetName(c) == "Downloads");
                Assert.Equal(6, Descendants<CheckBox>(window).Count());
                var check = Toggle(); check.IsChecked = false; check.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Contains("downloads", saved!.Hidden);
                Assert.Equal(!saveSucceeds, Toggle().IsChecked);
                var preview = (StackPanel)window.FindName("ToolbarPreview");
                Assert.Equal(!saveSucceeds, preview.Children.OfType<SurfaceIcon>().Any(icon => icon.Kind == SurfaceIconKind.Download));
                var down = Descendants<Button>(window).Single(b => AutomationProperties.GetName(b) == "Move Bookmark this page down");
                down.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal("shield", saved!.Order[0]);
                if (saveSucceeds) Assert.Equal(SurfaceIconKind.Shield, ((SurfaceIcon)preview.Children[0]).Kind);
                else Assert.Equal(SurfaceIconKind.Bookmark, ((SurfaceIcon)preview.Children[0]).Kind);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        });
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
    [Fact]
    public async Task AuxiliarySurfacesHaveOneCustomHeaderAndNoTaskbarCaption()
    {
        await WpfTestHost.RunAsync(app =>
        {
            var owner = new Window();
            owner.Show();
            Window[] surfaces = [new HistoryWindow(app, owner), new DownloadsWindow(app), new ToolbarCustomizationWindow(null, _ => true)];
            try
            {
                foreach (var surface in surfaces)
                {
                    Assert.Equal(WindowStyle.None, surface.WindowStyle);
                    Assert.False(surface.ShowInTaskbar);
                    Assert.NotNull(surface.FindName("SurfaceCloseButton"));
                }
            }
            finally { foreach (var surface in surfaces) surface.Close(); owner.Close(); }
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData(WindowState.Normal)]
    [InlineData(WindowState.Maximized)]
    public async Task ClosingCustomSurfaceRepeatedlyNeverClosesOrChangesOwnerState(WindowState state)
    {
        await WpfTestHost.RunAsync(async app =>
        {
            var owner = new Window { Width = 600, Height = 400, ShowActivated = false, ShowInTaskbar = false };
            int closing = 0, stateChanges = 0;
            owner.Show(); owner.WindowState = state;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            owner.Closing += (_, _) => closing++;
            owner.StateChanged += (_, _) => stateChanges++;
            try
            {
                for (int i = 0; i < 30; i++)
                {
                    var surface = new ToolbarCustomizationWindow(null, _ => true) { Owner = owner, ShowActivated = false };
                    surface.Show();
                    ((Button)surface.FindName("SurfaceCloseButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Assert.Equal(state, owner.WindowState);
                    Assert.True(owner.IsVisible);
                }
                Assert.Equal(0, closing);
                Assert.Equal(0, stateChanges);
            }
            finally { owner.Close(); }
        });
    }
}
