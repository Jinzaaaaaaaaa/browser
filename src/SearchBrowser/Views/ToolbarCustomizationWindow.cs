using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using SearchBrowser.Models;

namespace SearchBrowser.Views;

public sealed class ToolbarCustomizationWindow : Window
{
    private DesktopToolbarPreferences _preferences;
    private readonly Func<DesktopToolbarPreferences, bool> _save;
    private readonly StackPanel _rows = new();
    private Point _dragStart;
    private string? _dragId;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };

    public ToolbarCustomizationWindow(DesktopToolbarPreferences? preferences, Func<DesktopToolbarPreferences, bool> save)
    {
        _preferences = DesktopToolbarPolicy.Normalize(preferences); _save = save;
        Title = "Customize toolbar"; Width = 550; Height = 560; MinWidth = 440; MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "BgCanvasBrush");
        SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        var layout = new DockPanel { Margin = new Thickness(20) }; Content = layout;
        var header = new TextBlock { Text = "Customize toolbar", FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 16) };
        DockPanel.SetDock(header, Dock.Top); layout.Children.Add(header);
        var footer = new StackPanel(); DockPanel.SetDock(footer, Dock.Bottom); layout.Children.Add(footer);
        footer.Children.Add(new TextBlock { Text = "Main menu, navigation and security indicators stay available. Drag handles or use Move up / Move down to reorder.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) });
        footer.Children.Add(_status);
        var reset = CreateButton("Reset toolbar", "Restore original toolbar order and visibility");
        reset.HorizontalAlignment = HorizontalAlignment.Left;
        reset.Click += (_, _) => Save(new DesktopToolbarPreferences()); footer.Children.Add(reset);
        layout.Children.Add(new ScrollViewer { Content = _rows, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        RenderRows();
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
        foreach (var id in _preferences.Order)
        {
            var command = DesktopToolbarPolicy.Commands.First(c => c.Id == id);
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3), MinHeight = 42, AllowDrop = true };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var handle = new TextBlock { Text = "\u22EE\u22EE", VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.SizeAll, ToolTip = "Drag to reorder" };
            handle.PreviewMouseLeftButtonDown += (_, e) => { _dragStart = e.GetPosition(this); _dragId = id; };
            handle.MouseMove += (_, e) =>
            {
                var now = e.GetPosition(this);
                if (_dragId != id || e.LeftButton != MouseButtonState.Pressed ||
                    (Math.Abs(now.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(now.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance)) return;
                DragDrop.DoDragDrop(handle, new DataObject("Xer.ToolbarCommand", id), DragDropEffects.Move); _dragId = null;
            };
            row.Children.Add(handle);
            row.DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent("Xer.ToolbarCommand") ? DragDropEffects.Move : DragDropEffects.None; e.Handled = true; };
            row.Drop += (_, e) => { if (e.Data.GetData("Xer.ToolbarCommand") is string from && _preferences.Order.Contains(from)) Move(from, _preferences.Order.IndexOf(id)); e.Handled = true; };
            var check = new CheckBox { Content = new TextBlock { Text = command.Name, TextWrapping = TextWrapping.Wrap }, IsChecked = !_preferences.Hidden.Contains(id), IsEnabled = command.CanHide, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4), VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(check, command.Name); Grid.SetColumn(check, 1); row.Children.Add(check);
            check.Click += (_, _) =>
            {
                var next = DesktopToolbarPolicy.Normalize(_preferences);
                next.Hidden.Remove(id); if (check.IsChecked != true) next.Hidden.Add(id); Save(next);
            };
            for (int direction = -1; direction <= 1; direction += 2)
            {
                int delta = direction;
                var move = CreateButton(direction < 0 ? "Up" : "Down", $"Move {command.Name} {(direction < 0 ? "up" : "down")}");
                move.IsEnabled = _preferences.Order.IndexOf(id) + delta >= 0 && _preferences.Order.IndexOf(id) + delta < _preferences.Order.Count;
                Grid.SetColumn(move, direction < 0 ? 2 : 3); row.Children.Add(move);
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
        if (_save(normalized)) { _preferences = normalized; _status.Text = "Toolbar saved."; }
        else _status.Text = "Unable to save toolbar preferences. Your previous layout is unchanged.";
        RenderRows();
    }
}
