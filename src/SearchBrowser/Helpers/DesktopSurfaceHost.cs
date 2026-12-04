using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shell;
using SearchBrowser.Controls;
using SearchBrowser.Services;

namespace SearchBrowser.Helpers;

public static class DesktopSurfaceHost
{
    public static void Configure(Window window, string title)
    {
        AttachHighContrast(window);
        window.WindowStyle = WindowStyle.None;
        window.ShowInTaskbar = false;
        window.ResizeMode = ResizeMode.CanResize;
        void LimitSize()
        {
            var workArea = Win32WindowHelper.GetMonitorWorkAreaPixels(window);
            var scale = PresentationSource.FromVisual(window)?.CompositionTarget?.TransformToDevice.M22 ?? 1;
            double width = Math.Max(1, workArea.Width / scale - 16), height = Math.Max(1, workArea.Height / scale - 16);
            window.MinWidth = Math.Min(window.MinWidth, width); window.MinHeight = Math.Min(window.MinHeight, height);
            window.MaxWidth = width; window.MaxHeight = height;
            window.Width = Math.Min(window.Width, width); window.Height = Math.Min(window.Height, height);
        }
        window.SourceInitialized += (_, _) => LimitSize();
        window.DpiChanged += (_, _) => LimitSize();
        WindowChrome.SetWindowChrome(window, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0) });
        var content = window.Content;
        window.Content = null;
        var layout = new DockPanel();
        var header = new Grid { Height = 60, Margin = new Thickness(20, 0, 14, 0), Background = System.Windows.Media.Brushes.Transparent };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock { Text = title, FontSize = 21, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        var close = new Button { Name = "SurfaceCloseButton", Content = new SurfaceIcon { Kind = SurfaceIconKind.Close }, Width = 32, Height = 32, ToolTip = $"Close {title.ToLowerInvariant()}" };
        close.SetResourceReference(FrameworkElement.StyleProperty, "MinimalIconButtonStyle");
        AutomationProperties.SetName(close, close.ToolTip.ToString());
        close.Click += (_, e) => { if (!DesktopDownloadActions.IsFileDragActive) window.Close(); e.Handled = true; };
        if (NameScope.GetNameScope(window) == null) NameScope.SetNameScope(window, new NameScope());
        window.RegisterName(close.Name, close);
        Grid.SetColumn(close, 1); header.Children.Add(close);
        header.MouseLeftButtonDown += (_, e) => { if (UiShellHelper.FindAncestor<Button>(e.OriginalSource as DependencyObject) == null && e.ButtonState == MouseButtonState.Pressed) { window.DragMove(); e.Handled = true; } };
        DockPanel.SetDock(header, Dock.Top); layout.Children.Add(header);
        layout.Children.Add(new ContentPresenter { Content = content });
        var border = new Border { BorderThickness = new Thickness(1), Child = layout };
        border.SetResourceReference(Border.BorderBrushProperty, "BorderHairlineBrush");
        border.SetResourceReference(Border.BackgroundProperty, "BgCanvasBrush");
        window.Content = border;
        IInputElement? origin = null;
        bool restoreFocus = false;
        window.Loaded += (_, _) => { if (window.Owner is { } owner) origin = FocusManager.GetFocusedElement(owner); };
        window.Closing += (_, e) => { if (DesktopDownloadActions.IsFileDragActive) e.Cancel = true; restoreFocus = window.IsActive; };
        window.Closed += (_, _) =>
        {
            if (!restoreFocus || window.Owner is not { } owner) return;
            owner.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
            {
                if (owner.IsActive && origin is UIElement { IsVisible: true, IsEnabled: true } element) element.Focus();
            });
        };
        window.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && !DesktopDownloadActions.IsFileDragActive) { window.Close(); e.Handled = true; } };
    }

    public static void AttachHighContrast(FrameworkElement element)
    {
        string[] background = ["BgCanvasBrush", "BgCardBrush", "BgElevatedBrush", "BgHoverBrush"];
        string[] foreground = ["TextPrimaryBrush", "TextSecondaryBrush", "TextMutedBrush", "BorderHairlineBrush", "BorderStrongBrush", "FocusRingBrush"];
        void Apply()
        {
            foreach (var key in background.Concat(foreground))
            {
                if (SystemParameters.HighContrast) element.Resources[key] = background.Contains(key) ? SystemColors.WindowBrush : SystemColors.WindowTextBrush;
                else element.Resources.Remove(key);
            }
        }
        System.ComponentModel.PropertyChangedEventHandler changed = (_, e) => { if (e.PropertyName == nameof(SystemParameters.HighContrast)) element.Dispatcher.BeginInvoke(Apply); };
        element.Loaded += (_, _) => { Apply(); SystemParameters.StaticPropertyChanged += changed; };
        element.Unloaded += (_, _) => SystemParameters.StaticPropertyChanged -= changed;
        Apply();
    }
}
