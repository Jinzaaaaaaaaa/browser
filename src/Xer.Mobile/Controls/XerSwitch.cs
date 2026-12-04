using Microsoft.Maui.Controls.Shapes;

namespace Xer.Mobile.Controls;

/// <summary>
/// Monochrome desktop-parity toggle switch inside a 48x48 accessible touch target.
/// </summary>
public sealed class XerSwitch : ContentView
{
    private readonly Border _track;
    private readonly Border _thumb;

    public static readonly BindableProperty IsToggledProperty = BindableProperty.Create(
        nameof(IsToggled),
        typeof(bool),
        typeof(XerSwitch),
        false,
        BindingMode.TwoWay,
        propertyChanged: (b, _, _) => ((XerSwitch)b).UpdateVisual(animate: true));

    public bool IsToggled
    {
        get => (bool)GetValue(IsToggledProperty);
        set => SetValue(IsToggledProperty, value);
    }

    public event EventHandler<ToggledEventArgs>? Toggled;

    public XerSwitch()
    {
        WidthRequest = 52;
        HeightRequest = 48;
        MinimumWidthRequest = 48;
        MinimumHeightRequest = 48;
        HorizontalOptions = LayoutOptions.End;
        VerticalOptions = LayoutOptions.Center;

        _thumb = new Border
        {
            WidthRequest = 16,
            HeightRequest = 16,
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 8 },
            HorizontalOptions = LayoutOptions.Start,
            VerticalOptions = LayoutOptions.Center,
            Margin = new Thickness(3, 0)
        };

        _track = new Border
        {
            WidthRequest = 42,
            HeightRequest = 24,
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 12 },
            HorizontalOptions = LayoutOptions.End,
            VerticalOptions = LayoutOptions.Center,
            Content = _thumb
        };

        Content = _track;

        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) =>
        {
            if (!IsEnabled)
                return;
            IsToggled = !IsToggled;
            Toggled?.Invoke(this, new ToggledEventArgs(IsToggled));
        };
        GestureRecognizers.Add(tap);

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        UpdateVisual(animate: false);
    }

    private void OnLoaded(object? sender, EventArgs e)
    {
        Services.XerThemeManager.ThemeChanged += OnThemeChanged;
        UpdateVisual(animate: false);
    }

    private void OnUnloaded(object? sender, EventArgs e)
    {
        Services.XerThemeManager.ThemeChanged -= OnThemeChanged;
    }

    private void OnThemeChanged() =>
        MainThread.BeginInvokeOnMainThread(() => UpdateVisual(animate: false));

    private void UpdateVisual(bool animate)
    {
        if (IsToggled)
        {
            _track.SetDynamicResource(BackgroundColorProperty, "SwitchTrackOnColor");
            _track.SetDynamicResource(Border.StrokeProperty, "SwitchTrackOnColor");
            _thumb.SetDynamicResource(BackgroundColorProperty, "SwitchThumbOnColor");
        }
        else
        {
            _track.SetDynamicResource(BackgroundColorProperty, "SwitchTrackOffColor");
            _track.SetDynamicResource(Border.StrokeProperty, "BorderStrongColor");
            _thumb.SetDynamicResource(BackgroundColorProperty, "SwitchThumbColor");
        }

        double targetX = IsToggled ? 18 : 0;
        if (animate)
            _thumb.TranslateToAsync(targetX, 0, 140, Easing.CubicOut);
        else
            _thumb.TranslationX = targetX;
    }
}
