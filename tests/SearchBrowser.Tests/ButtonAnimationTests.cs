using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using System.Xml.Linq;
using Xunit;
using IoPath = System.IO.Path;

namespace SearchBrowser.Tests;

[Collection("WPF tests")]
public sealed class ButtonAnimationTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(IoPath.Combine(dir.FullName, "SearchBrowser.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate SearchBrowser.sln.");
    }

    [Fact]
    public void ControlTemplateTriggers_DoNotUseRelativeSourceSelf()
    {
        var root = FindRepoRoot();
        var xamlFiles = Directory.EnumerateFiles(IoPath.Combine(root, "src", "SearchBrowser"), "*.xaml", SearchOption.AllDirectories);

        foreach (var file in xamlFiles)
        {
            var doc = XDocument.Load(file);
            var templateTriggers = doc.Descendants().Where(e => e.Name.LocalName == "ControlTemplate.Triggers");
            foreach (var triggerBlock in templateTriggers)
            {
                var badBindings = triggerBlock
                    .Descendants()
                    .SelectMany(e => e.Attributes())
                    .Where(a => a.Value.Contains("RelativeSource Self", StringComparison.Ordinal))
                    .ToList();

                Assert.True(
                    badBindings.Count == 0,
                    $"{IoPath.GetFileName(file)} contains RelativeSource Self inside ControlTemplate.Triggers: {string.Join(", ", badBindings.Select(b => b.Value))}");
            }
        }
    }

    [Fact]
    public async Task SharedButtonStyles_UseMutablePerInstanceTransforms_AndAnimateOnPress()
    {
        await WpfTestHost.RunAsync(async app =>
        {
            string[] styleKeys =
            [
                "MinimalIconButtonStyle",
                "HeliumChromeIconButtonStyle",
                "PillButtonStyle",
                "PrimaryPillButtonStyle",
                "DangerPillButtonStyle",
                "SegmentedButtonStyle",
                "SettingsNavButtonStyle"
            ];

            var panel = new StackPanel();
            var buttons = new List<Button>();
            foreach (var key in styleKeys)
            {
                var btn = new Button
                {
                    Content = key,
                    Style = (Style)app.FindResource(key),
                    Width = 80,
                    Height = 30
                };
                buttons.Add(btn);
                panel.Children.Add(btn);
            }

            var win = new Window
            {
                Content = panel,
                Width = 200,
                Height = 300,
                Left = -10000,
                Top = -10000,
                ShowActivated = false,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None
            };

            try
            {
                win.Show();
                win.UpdateLayout();

                // Verify each button gets its own unfrozen TransformGroup.
                var seenGroups = new HashSet<TransformGroup>();
                foreach (var btn in buttons)
                {
                    var tg = Assert.IsType<TransformGroup>(btn.RenderTransform);
                    Assert.False(tg.IsFrozen, $"{btn.Content} RenderTransform must not be frozen.");
                    Assert.True(seenGroups.Add(tg), $"{btn.Content} should have a distinct TransformGroup instance.");
                    Assert.True(tg.Children.Count >= 4);
                    Assert.False(tg.Children[0].IsFrozen);
                    Assert.False(tg.Children[1].IsFrozen);
                }

                // Simulate pressing each button and verify both scale and ripple animate.
                var setIsPressed = typeof(ButtonBase).GetMethod("SetIsPressed", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.NotNull(setIsPressed);

                foreach (var btn in buttons)
                {
                    btn.ApplyTemplate();
                    setIsPressed!.Invoke(btn, [true]);
                }

                // Wait ~60ms so WPF storyboards advance past t=0.
                await Task.Delay(70);
                await Dispatcher.Yield(DispatcherPriority.Render);

                foreach (var btn in buttons)
                {
                    var tg = (TransformGroup)btn.RenderTransform;
                    var pressScale = (ScaleTransform)tg.Children[1];
                    Assert.True(
                        pressScale.ScaleX < 1.0,
                        $"{btn.Content} press scale animation did not run (ScaleX={pressScale.ScaleX}).");

                    var rippleScale = btn.Template.FindName("RippleScale", btn) as ScaleTransform;
                    var pressRipple = btn.Template.FindName("PressRipple", btn) as Ellipse;
                    Assert.NotNull(rippleScale);
                    Assert.NotNull(pressRipple);
                    Assert.True(
                        rippleScale!.ScaleX > 0.0 && pressRipple!.Opacity > 0.0,
                        $"{btn.Content} PressRipple animation did not run (ScaleX={rippleScale.ScaleX}, Opacity={pressRipple?.Opacity}).");
                }
            }
            finally
            {
                win.Close();
            }
        });
    }
}
