using Microsoft.Maui.Controls.Shapes;

namespace Xer.Mobile.Controls;

public enum XerButtonVariant
{
    Primary,
    Secondary,
    Danger
}

/// <summary>
/// Shared component builders enforcing desktop-parity tokens, 8dp radii, 1dp borders, and 48dp touch targets.
/// </summary>
public static class XerUi
{
    public static Button CreateButton(string text, XerButtonVariant variant, double height = 48)
    {
        var btn = new Button
        {
            Text = text,
            FontSize = 14.5,
            FontAttributes = variant == XerButtonVariant.Primary ? FontAttributes.Bold : FontAttributes.None,
            CornerRadius = 8,
            MinimumHeightRequest = Math.Max(48, height),
            Padding = new Thickness(14, 10),
            LineBreakMode = LineBreakMode.WordWrap
        };

        switch (variant)
        {
            case XerButtonVariant.Primary:
                btn.SetDynamicResource(Button.BackgroundColorProperty, "PrimaryActionBgColor");
                btn.SetDynamicResource(Button.TextColorProperty, "PrimaryActionTextColor");
                btn.BorderWidth = 0;
                break;
            case XerButtonVariant.Danger:
                btn.SetDynamicResource(Button.BackgroundColorProperty, "DangerSoftColor");
                btn.SetDynamicResource(Button.TextColorProperty, "DangerColor");
                btn.SetDynamicResource(Button.BorderColorProperty, "DangerColor");
                btn.BorderWidth = 1;
                break;
            default:
                btn.SetDynamicResource(Button.BackgroundColorProperty, "BgElevatedColor");
                btn.SetDynamicResource(Button.TextColorProperty, "TextPrimaryColor");
                btn.SetDynamicResource(Button.BorderColorProperty, "BorderStrongColor");
                btn.BorderWidth = 1;
                break;
        }

        return btn;
    }

    public static Border WrapInput(Entry entry, XerIconKind leadingIcon = XerIconKind.None)
    {
        var border = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 8 },
            Padding = new Thickness(12, 2),
            MinimumHeightRequest = 48
        };
        border.SetDynamicResource(VisualElement.BackgroundColorProperty, "BgOmniboxColor");
        border.SetDynamicResource(Border.StrokeProperty, "OmniboxBorderColor");

        var grid = new Grid { ColumnSpacing = 8 };
        if (leadingIcon != XerIconKind.None)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));

            var icon = new XerIcon { Kind = leadingIcon, IconSize = 16 };
            icon.SetDynamicResource(XerIcon.TintColorProperty, "TextMutedColor");
            grid.Add(icon, 0, 0);
            grid.Add(entry, 1, 0);
        }
        else
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            grid.Add(entry, 0, 0);
        }

        entry.Focused += (_, _) =>
        {
            border.SetDynamicResource(Border.StrokeProperty, "OmniboxFocusBorderColor");
            border.SetDynamicResource(VisualElement.BackgroundColorProperty, "BgOmniboxFocusColor");
        };
        entry.Unfocused += (_, _) =>
        {
            border.SetDynamicResource(Border.StrokeProperty, "OmniboxBorderColor");
            border.SetDynamicResource(VisualElement.BackgroundColorProperty, "BgOmniboxColor");
        };

        border.Content = grid;
        return border;
    }

    public static BoxView CreateHairline()
    {
        var line = new BoxView { HeightRequest = 1 };
        line.SetDynamicResource(BoxView.ColorProperty, "BorderHairlineColor");
        return line;
    }

    public static Border CreateCardGroup(params View[] rows)
    {
        var stack = new VerticalStackLayout { Spacing = 0 };
        for (int i = 0; i < rows.Length; i++)
        {
            stack.Add(rows[i]);
            if (i < rows.Length - 1)
                stack.Add(CreateHairline());
        }

        var card = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 10 },
            Padding = 0,
            Content = stack
        };
        card.SetDynamicResource(VisualElement.BackgroundColorProperty, "BgCardColor");
        card.SetDynamicResource(Border.StrokeProperty, "BorderHairlineColor");
        return card;
    }

    public static Label CreateSectionHeader(string title)
    {
        var label = new Label
        {
            Text = title.ToUpperInvariant(),
            FontSize = 11.5,
            FontAttributes = FontAttributes.Bold,
            CharacterSpacing = 0.6,
            Margin = new Thickness(4, 4, 4, 6)
        };
        label.SetDynamicResource(Label.TextColorProperty, "TextMutedColor");
        return label;
    }

    public static View CreateSwitchRow(
        string title,
        string? description,
        XerSwitch toggle,
        Action<bool>? onChanged = null)
    {
        var grid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 12,
            Padding = new Thickness(16, 12),
            MinimumHeightRequest = 56
        };

        var textStack = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
        var titleLabel = new Label
        {
            Text = title,
            FontSize = 15,
            FontAttributes = FontAttributes.None,
            LineBreakMode = LineBreakMode.WordWrap
        };
        titleLabel.SetDynamicResource(Label.TextColorProperty, "TextPrimaryColor");
        textStack.Add(titleLabel);

        if (!string.IsNullOrWhiteSpace(description))
        {
            var descLabel = new Label
            {
                Text = description,
                FontSize = 12.5,
                LineBreakMode = LineBreakMode.WordWrap
            };
            descLabel.SetDynamicResource(Label.TextColorProperty, "TextMutedColor");
            textStack.Add(descLabel);
        }

        SemanticProperties.SetDescription(toggle, title);
        if (onChanged != null)
            toggle.Toggled += (_, e) => onChanged(e.Value);

        var rowTap = new TapGestureRecognizer();
        rowTap.Tapped += (_, _) =>
        {
            if (!toggle.IsEnabled)
                return;
            toggle.IsToggled = !toggle.IsToggled;
            onChanged?.Invoke(toggle.IsToggled);
        };
        grid.GestureRecognizers.Add(rowTap);

        grid.Add(textStack, 0, 0);
        grid.Add(toggle, 1, 0);
        return grid;
    }

    public static View CreateSelectorRow(
        string title,
        string? description,
        Label valueLabel,
        Action onTapped)
    {
        var grid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 8,
            Padding = new Thickness(16, 12),
            MinimumHeightRequest = 56
        };

        var textStack = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
        var titleLabel = new Label
        {
            Text = title,
            FontSize = 15,
            LineBreakMode = LineBreakMode.WordWrap
        };
        titleLabel.SetDynamicResource(Label.TextColorProperty, "TextPrimaryColor");
        textStack.Add(titleLabel);

        if (!string.IsNullOrWhiteSpace(description))
        {
            var descLabel = new Label
            {
                Text = description,
                FontSize = 12.5,
                LineBreakMode = LineBreakMode.WordWrap
            };
            descLabel.SetDynamicResource(Label.TextColorProperty, "TextMutedColor");
            textStack.Add(descLabel);
        }

        valueLabel.FontSize = 13.5;
        valueLabel.VerticalOptions = LayoutOptions.Center;
        valueLabel.LineBreakMode = LineBreakMode.TailTruncation;
        valueLabel.MaximumWidthRequest = 130;
        valueLabel.SetDynamicResource(Label.TextColorProperty, "TextSecondaryColor");

        var chevron = new XerIcon { Kind = XerIconKind.ChevronRight, IconSize = 16 };
        chevron.SetDynamicResource(XerIcon.TintColorProperty, "TextMutedColor");

        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => onTapped();
        grid.GestureRecognizers.Add(tap);
        SemanticProperties.SetDescription(grid, title);

        grid.Add(textStack, 0, 0);
        grid.Add(valueLabel, 1, 0);
        grid.Add(chevron, 2, 0);
        return grid;
    }

    public static View CreateNavigationRow(
        XerIconKind iconKind,
        string title,
        string? description,
        Action onTapped)
    {
        var grid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 14,
            Padding = new Thickness(16, 14),
            MinimumHeightRequest = 56
        };

        var icon = new XerIcon { Kind = iconKind, IconSize = 19 };
        icon.SetDynamicResource(XerIcon.TintColorProperty, "TextSecondaryColor");

        var textStack = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
        var titleLabel = new Label
        {
            Text = title,
            FontSize = 15,
            FontAttributes = FontAttributes.None,
            LineBreakMode = LineBreakMode.WordWrap
        };
        titleLabel.SetDynamicResource(Label.TextColorProperty, "TextPrimaryColor");
        textStack.Add(titleLabel);

        if (!string.IsNullOrWhiteSpace(description))
        {
            var descLabel = new Label
            {
                Text = description,
                FontSize = 12.5,
                LineBreakMode = LineBreakMode.WordWrap
            };
            descLabel.SetDynamicResource(Label.TextColorProperty, "TextMutedColor");
            textStack.Add(descLabel);
        }

        var chevron = new XerIcon { Kind = XerIconKind.ChevronRight, IconSize = 16 };
        chevron.SetDynamicResource(XerIcon.TintColorProperty, "TextMutedColor");

        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) =>
        {
            grid.SetDynamicResource(VisualElement.BackgroundColorProperty, "BgElevatedColor");
            onTapped();
            await Task.Delay(110);
            grid.BackgroundColor = Colors.Transparent;
        };
        grid.GestureRecognizers.Add(tap);
        SemanticProperties.SetDescription(grid, title);

        grid.Add(icon, 0, 0);
        grid.Add(textStack, 1, 0);
        grid.Add(chevron, 2, 0);
        return grid;
    }

    public static View CreateMenuRow(XerIconKind iconKind, string labelText, Action onTapped)
    {
        var grid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star)
            },
            ColumnSpacing = 14,
            Padding = new Thickness(16, 12),
            MinimumHeightRequest = 48
        };

        var icon = new XerIcon { Kind = iconKind, IconSize = 18 };
        icon.SetDynamicResource(XerIcon.TintColorProperty, "TextSecondaryColor");

        var label = new Label
        {
            Text = labelText,
            FontSize = 15,
            VerticalOptions = LayoutOptions.Center,
            LineBreakMode = LineBreakMode.TailTruncation
        };
        label.SetDynamicResource(Label.TextColorProperty, "TextPrimaryColor");

        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) =>
        {
            grid.SetDynamicResource(VisualElement.BackgroundColorProperty, "BgElevatedColor");
            onTapped();
            await Task.Delay(90);
            grid.BackgroundColor = Colors.Transparent;
        };
        grid.GestureRecognizers.Add(tap);
        SemanticProperties.SetDescription(grid, labelText);

        grid.Add(icon, 0, 0);
        grid.Add(label, 1, 0);
        return grid;
    }
}
