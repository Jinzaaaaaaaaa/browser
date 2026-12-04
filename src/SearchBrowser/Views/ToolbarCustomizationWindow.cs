using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using SearchBrowser.Models;
using SearchBrowser.Controls;
using SearchBrowser.Helpers;

namespace SearchBrowser.Views;

public sealed class ToolbarCustomizationWindow : Window
{
    private DesktopToolbarPreferences _preferences;
    private readonly Func<DesktopToolbarPreferences, bool> _save;
    private readonly StackPanel _rows = new();
    private readonly StackPanel _preview = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private Point _dragStart;
    private string? _dragId;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };

    public ToolbarCustomizationWindow(DesktopToolbarPreferences? preferences, Func<DesktopToolbarPreferences, bool> save)
    {
        _preferences = DesktopToolbarPolicy.Normalize(preferences); _save = save;
        Title = "Customize toolbar"; Width = 620; Height = 700; MinWidth = 540; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "BgCanvasBrush");
        SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        var layout = new DockPanel { Margin = new Thickness(20) }; Content = layout;
        SetResourceReference(FontFamilyProperty, "UiFont");
        var introduction = new TextBlock { Text = "Choose which shortcuts appear beside the address bar.", Margin = new Thickness(0, 0, 0, 14), TextWrapping = TextWrapping.Wrap };
        introduction.SetResourceReference(ForegroundProperty, "TextSecondaryBrush");
        DockPanel.SetDock(introduction, Dock.Top); layout.Children.Add(introduction);
        var previewLayout = new DockPanel { Margin = new Thickness(10) };
        var previewTitle = new TextBlock { Text = "Live preview", FontSize = 12, Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(previewTitle, Dock.Top); previewLayout.Children.Add(previewTitle);
        DockPanel.SetDock(_preview, Dock.Right); previewLayout.Children.Add(_preview);
        var address = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 8, 0), Child = new TextBlock { Text = "Address bar", FontSize = 12 } };
        address.SetResourceReference(BackgroundProperty, "BgElevatedBrush"); previewLayout.Children.Add(address);
        var previewBorder = new Border { Child = previewLayout, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 12) };
        previewBorder.SetResourceReference(BackgroundProperty, "BgCardBrush"); DockPanel.SetDock(previewBorder, Dock.Top); layout.Children.Add(previewBorder);
        var footer = new StackPanel(); DockPanel.SetDock(footer, Dock.Bottom); layout.Children.Add(footer);
        footer.Children.Add(new TextBlock { Text = "Drag a grip or use the arrow buttons to reorder. Hidden shortcuts stay in the main menu.", FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) });
        footer.Children.Add(_status);
        var reset = CreateButton("Reset toolbar", "Restore original toolbar order and visibility");
        reset.HorizontalAlignment = HorizontalAlignment.Left;
        reset.Click += (_, _) => Save(new DesktopToolbarPreferences()); footer.Children.Add(reset);
        layout.Children.Add(new ScrollViewer { Content = _rows, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        RenderRows();
        DesktopSurfaceHost.Configure(this, "Customize toolbar");
        RegisterName("ToolbarPreview", _preview);
    }
    public void RefreshPreferences(DesktopToolbarPreferences? value)
    {
        _preferences = DesktopToolbarPolicy.Normalize(value); RenderRows();
    }
    private static Button CreateButton(string text, string label)
    {
        var button = new Button { Content = text, MinWidth = 32, MinHeight = 32, Margin = new Thickness(3), Padding = new Thickness(7, 3, 7, 3), ToolTip = label };
        button.SetResourceReference(StyleProperty, "PillButtonStyle");
        AutomationProperties.SetName(button, label); return button;
    }
    private void RenderRows()
    {
        string? focusedName = Keyboard.FocusedElement is DependencyObject focused ? AutomationProperties.GetName(focused) : null;
        _rows.Children.Clear();
        _preview.Children.Clear();
        foreach (var visible in _preferences.Order.Where(id => !_preferences.Hidden.Contains(id)))
            _preview.Children.Add(new SurfaceIcon { Kind = SurfaceIcon.ForCommand(visible), Margin = new Thickness(4), ToolTip = DesktopToolbarPolicy.Commands.First(c => c.Id == visible).Name });
        _preview.Children.Add(new SurfaceIcon { Kind = SurfaceIconKind.More, Margin = new Thickness(4), ToolTip = "Main menu (always available)" });
        foreach (var id in _preferences.Order)
        {
            var command = DesktopToolbarPolicy.Commands.First(c => c.Id == id);
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3), MinHeight = 42, AllowDrop = true };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(66) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var handle = new SurfaceIcon { Kind = SurfaceIconKind.Grip, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.SizeAll, ToolTip = "Drag to reorder" };
            handle.PreviewMouseLeftButtonDown += (_, e) => { _dragStart = e.GetPosition(this); _dragId = id; };
            handle.MouseMove += (_, e) =>
            {
                var now = e.GetPosition(this);
                if (_dragId != id || e.LeftButton != MouseButtonState.Pressed ||
                    (Math.Abs(now.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(now.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance)) return;
                try { DragDrop.DoDragDrop(handle, new DataObject("Xer.ToolbarCommand", id), DragDropEffects.Move); }
                finally { _dragId = null; }
            };
            row.Children.Add(handle);
            row.DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent("Xer.ToolbarCommand") ? DragDropEffects.Move : DragDropEffects.None; e.Handled = true; };
            row.Drop += (_, e) => { if (e.Data.GetData("Xer.ToolbarCommand") is string from && _preferences.Order.Contains(from)) Move(from, _preferences.Order.IndexOf(id)); e.Handled = true; };
            var icon = new SurfaceIcon { Kind = SurfaceIcon.ForCommand(id), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(icon, 1); row.Children.Add(icon);
            var label = new TextBlock { Text = command.Name.Replace(" (always visible)", ""), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = command.Name, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(label, 2); row.Children.Add(label);
            var check = new CheckBox { IsChecked = !_preferences.Hidden.Contains(id), VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(4), MinHeight = 36, ToolTip = $"Show {command.Name}" };
            check.SetResourceReference(StyleProperty, "DesktopToolbarSwitchStyle");
            AutomationProperties.SetName(check, command.Name); Grid.SetColumn(check, 3);
            if (command.CanHide) row.Children.Add(check);
            else
            {
                var locked = new SurfaceIcon { Kind = SurfaceIconKind.Lock, ToolTip = "Always on: security indicators remain visible", VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(locked, "Shield always on"); Grid.SetColumn(locked, 3); row.Children.Add(locked);
            }
            check.Click += (_, _) =>
            {
                var next = DesktopToolbarPolicy.Normalize(_preferences);
                next.Hidden.Remove(id); if (check.IsChecked != true) next.Hidden.Add(id); Save(next);
            };
            for (int direction = -1; direction <= 1; direction += 2)
            {
                int delta = direction;
                var move = CreateButton("", $"Move {command.Name} {(direction < 0 ? "up" : "down")}");
                move.Content = new SurfaceIcon { Kind = direction < 0 ? SurfaceIconKind.Up : SurfaceIconKind.Down, Width = 16, Height = 16 };
                move.IsEnabled = _preferences.Order.IndexOf(id) + delta >= 0 && _preferences.Order.IndexOf(id) + delta < _preferences.Order.Count;
                Grid.SetColumn(move, direction < 0 ? 4 : 5); row.Children.Add(move);
                move.Click += (_, _) => Move(id, _preferences.Order.IndexOf(id) + delta);
            }
            _rows.Children.Add(row);
        }
        if (!string.IsNullOrEmpty(focusedName))
            foreach (var row in _rows.Children.OfType<Grid>())
                foreach (var target in row.Children.OfType<Control>())
                    if (target.IsEnabled && AutomationProperties.GetName(target) == focusedName) target.Focus();
    }
    private void Move(string id, int index)
    {
        var next = DesktopToolbarPolicy.Normalize(_preferences); next.Order.Remove(id); next.Order.Insert(index, id); Save(next);
    }
    private void Save(DesktopToolbarPreferences value)
    {
        var normalized = DesktopToolbarPolicy.Normalize(value);
        if (_save(normalized)) { _preferences = normalized; _status.Text = "Changes saved"; }
        else _status.Text = "Unable to save toolbar preferences. Your previous layout is unchanged.";
        RenderRows();
    }
}
