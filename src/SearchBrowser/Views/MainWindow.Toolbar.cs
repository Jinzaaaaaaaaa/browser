using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using SearchBrowser.Models;

namespace SearchBrowser.Views;

public partial class MainWindow
{
    private Dictionary<string, Button>? _toolbarButtons;
    private ToolbarCustomizationWindow? _toolbarCustomizer;
    private bool _applyingToolbar;

    // Call once after InitializeComponent and assigning _app.
    private void InitializeToolbarCustomization()
    {
        if (_toolbarButtons != null) return;
        _toolbarButtons = new()
        {
            ["bookmark"] = BookmarkStarBtn, ["shield"] = ShieldBtn, ["split"] = SplitBtn,
            ["reader"] = ReaderBtn, ["extensions"] = ExtensionsBtn,
            ["downloads"] = DownloadsBtn, ["spaces"] = TopSpaceBadgeBtn
        };
        foreach (var (id, button) in _toolbarButtons)
        {
            AutomationProperties.SetName(button, DesktopToolbarPolicy.Commands.First(c => c.Id == id).Name);
            DependencyPropertyDescriptor.FromProperty(VisibilityProperty, typeof(Button)).AddValueChanged(button, ToolbarVisibilityChanged);
        }
        SizeChanged += ToolbarSizeChanged;
        TopToolbarBorder.PreviewMouseRightButtonUp += (_, e) =>
        {
            if (SearchBrowser.Helpers.UiShellHelper.FindAncestor<System.Windows.Controls.Primitives.TextBoxBase>(e.OriginalSource as DependencyObject) != null) return;
            var button = SearchBrowser.Helpers.UiShellHelper.FindAncestor<Button>(e.OriginalSource as DependencyObject);
            if (button == ShieldBtn || button == SplitBtn || button == TopSpaceBadgeBtn) return;
            var menu = new ContextMenu();
            var customize = new MenuItem { Header = "Customize toolbar..." };
            customize.Click += (_, _) => OpenToolbarCustomization();
            menu.Items.Add(customize);
            menu.PlacementTarget = TopToolbarBorder;
            menu.IsOpen = true;
            e.Handled = true;
        };
        Closed += ToolbarCustomizationClosed;
        ApplyToolbarPreferences();
    }

    private void ToolbarVisibilityChanged(object? sender, EventArgs e)
    {
        if (!_applyingToolbar) ApplyToolbarPreferences();
    }
    private void ToolbarSizeChanged(object sender, SizeChangedEventArgs e) => ApplyToolbarPreferences();
    private void ToolbarCustomizationClosed(object? sender, EventArgs e)
    {
        SizeChanged -= ToolbarSizeChanged;
        if (_toolbarButtons != null)
            foreach (var button in _toolbarButtons.Values)
                DependencyPropertyDescriptor.FromProperty(VisibilityProperty, typeof(Button)).RemoveValueChanged(button, ToolbarVisibilityChanged);
        _toolbarCustomizer?.Close();
    }

    private void ApplyToolbarPreferences()
    {
        if (_toolbarButtons == null || _applyingToolbar) return;
        _applyingToolbar = true;
        try
        {
            var preferences = DesktopToolbarPolicy.Normalize(_app.Settings.DesktopToolbar);
            // Automatic overflow does not modify the saved visibility choices.
            double reserved = _app.Settings.LayoutMode == BrowserLayoutMode.Sidebar ? 420 : 310;
            double budget = Math.Max(38, ActualWidth - reserved);
            var visible = preferences.Order.Where(id => !preferences.Hidden.Contains(id) &&
                (id != "bookmark" || _activeTab?.IsNewTabPage == false) && (id != "spaces" || !_isPrivate)).ToList();
            while (visible.Count * 38 > budget)
            {
                var remove = visible.LastOrDefault(id => id != "shield");
                if (remove == null) break;
                visible.Remove(remove);
            }
            int index = 0;
            foreach (var id in preferences.Order)
            {
                var button = _toolbarButtons[id];
                if (TopRightCluster.Children.IndexOf(button) != index)
                {
                    TopRightCluster.Children.Remove(button);
                    TopRightCluster.Children.Insert(index, button);
                }
                index++;
                button.Visibility = visible.Contains(id) ? Visibility.Visible : Visibility.Collapsed;
                button.Focusable = button.Visibility == Visibility.Visible;
            }
            MoreMenuBtn.Visibility = Visibility.Visible;
        }
        finally { _applyingToolbar = false; }
    }

    // Call when building the main overflow menu. Every optional action stays discoverable here.
    private void AddToolbarCustomizationMenuItems(ContextMenu menu)
    {
        var shortcuts = new MenuItem { Header = "Toolbar actions" };
        foreach (var command in DesktopToolbarPolicy.Commands.Where(c => c.CanHide))
        {
            if (command.Id == "spaces" && _isPrivate) continue;
            var item = new MenuItem { Header = command.Name };
            item.IsEnabled = command.Id is not ("bookmark" or "reader") || _activeTab?.IsNewTabPage == false;
            if (command.Id == "spaces")
            {
                foreach (var space in _app.Session.Spaces)
                {
                    var spaceItem = new MenuItem { Header = space.Name, IsCheckable = true, IsChecked = space.Id == _activeSpace.Id };
                    spaceItem.Click += (_, _) => SwitchToSpace(space);
                    item.Items.Add(spaceItem);
                }
                var create = new MenuItem { Header = "New Space" };
                create.Click += (_, _) => CreateNewSpace(); item.Items.Add(create);
            }
            else item.Click += (_, _) => ExecuteToolbarAction(command.Id);
            shortcuts.Items.Add(item);
        }
        menu.Items.Add(shortcuts);
        var customize = new MenuItem { Header = "Customize toolbar..." };
        customize.Click += (_, _) => OpenToolbarCustomization();
        menu.Items.Add(customize);
    }

    private void ExecuteToolbarAction(string id)
    {
        // Route through the original handlers, preserving the underlying feature and permission policy.
        switch (id)
        {
            case "bookmark": BookmarkStarBtn_Click(BookmarkStarBtn, new RoutedEventArgs()); break;
            case "split": SplitBtn_Click(SplitBtn, new RoutedEventArgs()); break;
            case "reader": ReaderBtn_Click(ReaderBtn, new RoutedEventArgs()); break;
            case "extensions": ExtensionsBtn_Click(ExtensionsBtn, new RoutedEventArgs()); break;
            case "downloads": OpenSettings("Downloads"); break;
        }
    }

    private void OpenToolbarCustomization()
    {
        if (_toolbarCustomizer != null) { _toolbarCustomizer.Activate(); return; }
        _toolbarCustomizer = new ToolbarCustomizationWindow(_app.Settings.DesktopToolbar, SaveToolbarPreferences) { Owner = this };
        _toolbarCustomizer.Closed += (_, _) => _toolbarCustomizer = null;
        _toolbarCustomizer.Show();
    }

    private bool SaveToolbarPreferences(DesktopToolbarPreferences value)
    {
        var previous = _app.Settings.DesktopToolbar;
        _app.Settings.DesktopToolbar = DesktopToolbarPolicy.Normalize(value);
        if (!_app.Storage.SaveSettings(_app.Settings))
        {
            _app.Settings.DesktopToolbar = previous;
            return false;
        }
        foreach (var window in _app.Windows.OfType<MainWindow>())
        {
            window.ApplyToolbarPreferences();
            window._toolbarCustomizer?.RefreshPreferences(_app.Settings.DesktopToolbar);
        }
        return true;
    }
}
