using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SearchBrowser.Helpers;
using SearchBrowser.Models;
using SearchBrowser.Services;

namespace SearchBrowser.Views;

public partial class SpaceEditorDialog : Window
{
    private static readonly string[] Icons = ["✦", "⚡", "◎", "◈", "⌘", "▲", "●", "★", "⌂", "✎"];
    private static readonly string[] Accents = ["#A1A1AA", "#60A5FA", "#34D399", "#F59E0B", "#F472B6", "#A78BFA", "#F87171"];

    private string _selectedIcon = "✦";
    private string _selectedAccent = "#A1A1AA";

    public string SpaceName { get; private set; } = string.Empty;
    public string SpaceIcon { get; private set; } = "✦";
    public string SpaceAccent { get; private set; } = "#A1A1AA";
    public string SpaceProxy { get; private set; } = string.Empty;
    public bool DeleteRequested { get; private set; }

    public SpaceEditorDialog(Space? existing = null, bool canDelete = false)
    {
        InitializeComponent();

        if (existing != null)
        {
            HeaderTitle.Text = "Edit Space";
            NameBox.Text = existing.Name;
            ProxyBox.Text = existing.ProxyServer;
            _selectedIcon = existing.Icon;
            _selectedAccent = existing.AccentHex;
            SaveButton.Content = "Update";
            if (canDelete)
                DeleteButton.Visibility = Visibility.Visible;
        }
        else
        {
            HeaderTitle.Text = "New Space";
            SaveButton.Content = "Create";
        }

        CustomIconBox.Text = _selectedIcon;
        CustomIconBox.TextChanged += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(CustomIconBox.Text))
                _selectedIcon = CustomIconBox.Text.Trim();
        };

        BuildPickers();

        Loaded += (_, _) =>
        {
            AnimationHelper.AnimateEntrance(DialogCardBorder, fromY: 8, fromScale: 0.955, ms: 155);
            NameBox.Focus();
            NameBox.SelectAll();
        };
    }

    private void BuildPickers()
    {
        IconPanel.Children.Clear();
        foreach (var icon in Icons)
        {
            var btn = new Button
            {
                Content = icon,
                Width = 34,
                Height = 32,
                Margin = new Thickness(0, 0, 6, 6),
                FontSize = 14,
                Tag = icon
            };
            btn.SetResourceReference(StyleProperty, "MinimalIconButtonStyle");
            if (icon == _selectedIcon)
                btn.SetResourceReference(BackgroundProperty, "BgActiveTabBrush");

            btn.Click += (_, _) =>
            {
                _selectedIcon = icon;
                CustomIconBox.Text = icon;
                BuildPickers();
            };
            IconPanel.Children.Add(btn);
        }

        ColorPanel.Children.Clear();
        foreach (var hex in Accents)
        {
            var color = (Color)ColorConverter.ConvertFromString(hex);
            var isSelected = string.Equals(hex, _selectedAccent, StringComparison.OrdinalIgnoreCase);

            var swatch = new Button
            {
                Width = 24,
                Height = 24,
                Margin = new Thickness(0, 0, 8, 0),
                Cursor = Cursors.Hand,
                FocusVisualStyle = null,
                Template = CreateSwatchTemplate(new SolidColorBrush(color), isSelected)
            };
            swatch.SetResourceReference(StyleProperty, "ButtonInteractionStyle");
            swatch.Click += (_, _) =>
            {
                _selectedAccent = hex;
                BuildPickers();
            };
            ColorPanel.Children.Add(swatch);
        }
    }

    private static ControlTemplate CreateSwatchTemplate(Brush fill, bool selected)
    {
        var template = new ControlTemplate(typeof(Button));
        var outer = new FrameworkElementFactory(typeof(Border));
        outer.SetValue(Border.CornerRadiusProperty, new CornerRadius(12));
        outer.SetValue(Border.BackgroundProperty, fill);
        outer.SetValue(Border.BorderThicknessProperty, new Thickness(selected ? 2.5 : 0));
        outer.SetResourceReference(Border.BorderBrushProperty, "TextPrimaryBrush");
        template.VisualTree = outer;
        return template;
    }

    private void NameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Save();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            DialogResult = false;
            Close();
            e.Handled = true;
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e) => Save();

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        DeleteRequested = true;
        DialogResult = true;
        Close();
    }

    private void Save()
    {
        var name = NameBox.Text.Trim();
        if (string.IsNullOrEmpty(name))
        {
            AnimationHelper.ShakeHorizontal(NameBox);
            NameBox.Focus();
            return;
        }

        SpaceName = name;
        SpaceIcon = string.IsNullOrWhiteSpace(_selectedIcon) ? "✦" : _selectedIcon;
        SpaceAccent = _selectedAccent;
        SpaceProxy = PrivacyHeaderService.SanitizeProxyServer(ProxyBox.Text);
        DialogResult = true;
        Close();
    }
}
