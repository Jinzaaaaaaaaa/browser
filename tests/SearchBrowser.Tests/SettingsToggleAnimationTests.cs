using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using SearchBrowser.Helpers;
using Xunit;

namespace SearchBrowser.Tests;

[Collection("WPF tests")]
public sealed class SettingsToggleAnimationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SettingsSwitch_AnimatesBothDirections_AndKeepsInstancesIndependent(bool animationsEnabled)
    {
        await WpfTestHost.RunAsync(async app =>
        {
            var style = (Style)app.FindResource("SettingsToggleRowCheckBoxStyle");
            var toggle = new CheckBox { Style = style };
            var other = new CheckBox { Style = style };
            MotionSettings.SetAnimationsEnabled(toggle, animationsEnabled);
            var panel = new StackPanel();
            panel.Children.Add(toggle);
            panel.Children.Add(other);
            var window = new Window
            {
                Content = panel, Width = 300, Height = 200, Left = -10000, Top = -10000,
                ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None
            };
            try
            {
                window.Show();
                window.UpdateLayout();
                await Task.Delay(400);
                var thumb = (Border)toggle.Template.FindName("Thumb", toggle);
                var overlay = (Border)toggle.Template.FindName("TrackActiveOverlay", toggle);
                double ThumbX() => ((TranslateTransform)((TransformGroup)thumb.RenderTransform).Children[1]).X;
                toggle.IsChecked = true;
                await Task.Delay(100);
                await Dispatcher.Yield(DispatcherPriority.Render);
                if (animationsEnabled) Assert.InRange(ThumbX(), 0.1, 15.4);
                else Assert.Equal(15.5, ThumbX(), 2);
                await Task.Delay(350);
                Assert.Equal(15.5, ThumbX(), 2);
                Assert.Equal(1, overlay.Opacity, 2);
                var otherThumb = (Border)other.Template.FindName("Thumb", other);
                Assert.Equal(0, ((TranslateTransform)((TransformGroup)otherThumb.RenderTransform).Children[1]).X);
                toggle.IsChecked = false;
                await Task.Delay(100);
                await Dispatcher.Yield(DispatcherPriority.Render);
                if (animationsEnabled) Assert.InRange(ThumbX(), 0.1, 15.4);
                else Assert.Equal(0, ThumbX(), 2);
                await Task.Delay(350);
                Assert.Equal(0, ThumbX(), 2);
                Assert.Equal(0, overlay.Opacity, 2);
                toggle.IsChecked = true;
                await Task.Delay(50);
                toggle.IsChecked = false;
                await Task.Delay(50);
                toggle.IsChecked = true;
                await Task.Delay(400);
                Assert.Equal(15.5, ThumbX(), 2);
                Assert.Equal(1, overlay.Opacity, 2);
            }
            finally { window.Close(); }
        });
    }
}
