using Microsoft.Maui.Controls.Shapes;

namespace Xer.Mobile.Controls;

/// <summary>
/// Touch-first 48x48 minimum hit-target icon button with monochrome pressed state.
/// </summary>
public sealed class XerIconButton : Border
{
    private readonly XerIcon _icon;

    public static readonly BindableProperty IconKindProperty = BindableProperty.Create(
        nameof(IconKind),
        typeof(XerIconKind),
        typeof(XerIconButton),
        XerIconKind.None,
        propertyChanged: (b, _, v) => ((XerIconButton)b)._icon.Kind = (XerIconKind)v);

    public static readonly BindableProperty IconSizeProperty = BindableProperty.Create(
        nameof(IconSize),
        typeof(double),
        typeof(XerIconButton),
        18.0,
        propertyChanged: (b, _, v) => ((XerIconButton)b)._icon.IconSize = (double)v);

    public static readonly BindableProperty IconTintColorProperty = BindableProperty.Create(
        nameof(IconTintColor),
        typeof(Color),
        typeof(XerIconButton),
        null,
        propertyChanged: (b, _, v) => ((XerIconButton)b)._icon.TintColor = (Color?)v);

    public static readonly BindableProperty CommandParameterProperty = BindableProperty.Create(
        nameof(CommandParameter),
        typeof(object),
        typeof(XerIconButton));

    public XerIconKind IconKind
    {
        get => (XerIconKind)GetValue(IconKindProperty);
        set => SetValue(IconKindProperty, value);
    }

    public double IconSize
    {
        get => (double)GetValue(IconSizeProperty);
        set => SetValue(IconSizeProperty, value);
    }

    public Color? IconTintColor
    {
        get => (Color?)GetValue(IconTintColorProperty);
        set => SetValue(IconTintColorProperty, value);
    }

    public object? CommandParameter
    {
        get => GetValue(CommandParameterProperty);
        set => SetValue(CommandParameterProperty, value);
    }

    public event EventHandler? Clicked;

    public XerIconButton()
    {
        WidthRequest = 48;
        HeightRequest = 48;
        MinimumWidthRequest = 48;
        MinimumHeightRequest = 48;
        StrokeThickness = 0;
        StrokeShape = new RoundRectangle { CornerRadius = 8 };
        BackgroundColor = Colors.Transparent;
        HorizontalOptions = LayoutOptions.Center;
        VerticalOptions = LayoutOptions.Center;

        _icon = new XerIcon { IconSize = IconSize };
        Content = _icon;

        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) =>
        {
            if (!IsEnabled)
                return;

            SetDynamicResource(BackgroundColorProperty, "BgElevatedColor");
            Clicked?.Invoke(this, EventArgs.Empty);
            await Task.Delay(110);
            BackgroundColor = Colors.Transparent;
        };
        GestureRecognizers.Add(tap);

        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IsEnabled))
                Opacity = IsEnabled ? 1.0 : 0.38;
        };
    }
}
