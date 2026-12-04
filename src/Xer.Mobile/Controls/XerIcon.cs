using Microsoft.Maui.Controls.Shapes;

namespace Xer.Mobile.Controls;

public enum XerIconKind
{
    None,
    Shield,
    ShieldCheck,
    Search,
    Lock,
    Unlock,
    Globe,
    Star,
    StarFilled,
    Refresh,
    Close,
    ArrowLeft,
    ArrowRight,
    Book,
    Plus,
    MoreVertical,
    Settings,
    Key,
    Bookmark,
    History,
    Download,
    Archive,
    Info,
    ChevronRight,
    Check,
    Trash,
    EyeOff,
    Sparkle,
    Briefcase,
    Layers,
    Zap,
    FileText,
    RotateCcw,
    Moon,
    Sun,
    Tabs
}

/// <summary>
/// Renders thin monochrome outline vector icons matching Xer Desktop's icon language.
/// </summary>
public sealed class XerIcon : ContentView
{
    private static readonly PathGeometryConverter GeometryConverter = new();

    private readonly Microsoft.Maui.Controls.Shapes.Path _path;

    public static readonly BindableProperty KindProperty = BindableProperty.Create(
        nameof(Kind),
        typeof(XerIconKind),
        typeof(XerIcon),
        XerIconKind.None,
        propertyChanged: (b, _, _) => ((XerIcon)b).UpdateVisual());

    public static readonly BindableProperty IconSizeProperty = BindableProperty.Create(
        nameof(IconSize),
        typeof(double),
        typeof(XerIcon),
        18.0,
        propertyChanged: (b, _, _) => ((XerIcon)b).UpdateVisual());

    public static readonly BindableProperty TintColorProperty = BindableProperty.Create(
        nameof(TintColor),
        typeof(Color),
        typeof(XerIcon),
        null,
        propertyChanged: (b, _, _) => ((XerIcon)b).UpdateTint());

    public static readonly BindableProperty StrokeWidthProperty = BindableProperty.Create(
        nameof(StrokeWidth),
        typeof(double),
        typeof(XerIcon),
        1.75,
        propertyChanged: (b, _, _) => ((XerIcon)b).UpdateVisual());

    public XerIconKind Kind
    {
        get => (XerIconKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public double IconSize
    {
        get => (double)GetValue(IconSizeProperty);
        set => SetValue(IconSizeProperty, value);
    }

    public Color? TintColor
    {
        get => (Color?)GetValue(TintColorProperty);
        set => SetValue(TintColorProperty, value);
    }

    public double StrokeWidth
    {
        get => (double)GetValue(StrokeWidthProperty);
        set => SetValue(StrokeWidthProperty, value);
    }

    public XerIcon()
    {
        InputTransparent = true;
        HorizontalOptions = LayoutOptions.Center;
        VerticalOptions = LayoutOptions.Center;

        _path = new Microsoft.Maui.Controls.Shapes.Path
        {
            Aspect = Stretch.Uniform,
            StrokeLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            InputTransparent = true
        };
        _path.SetDynamicResource(Shape.StrokeProperty, "TextPrimaryBrush");

        Content = _path;
        UpdateVisual();
    }

    private void UpdateVisual()
    {
        double size = Math.Max(8, IconSize);
        WidthRequest = size;
        HeightRequest = size;
        _path.WidthRequest = size;
        _path.HeightRequest = size;
        _path.StrokeThickness = StrokeWidth;

        var data = GetPathData(Kind);
        if (string.IsNullOrEmpty(data))
        {
            _path.Data = null;
            return;
        }

        _path.Data = GeometryConverter.ConvertFromInvariantString(data) as Geometry;
        UpdateTint();
    }

    private void UpdateTint()
    {
        bool filled = Kind is XerIconKind.StarFilled or XerIconKind.MoreVertical;

        if (TintColor is { } color)
        {
            var brush = new SolidColorBrush(color);
            _path.Stroke = brush;
            _path.Fill = filled ? brush : Brush.Transparent;
        }
        else
        {
            _path.SetDynamicResource(Shape.StrokeProperty, "TextPrimaryBrush");
            if (filled)
                _path.SetDynamicResource(Shape.FillProperty, "TextPrimaryBrush");
            else
                _path.Fill = Brush.Transparent;
        }
    }

    private static string GetPathData(XerIconKind kind) => kind switch
    {
        XerIconKind.Shield => "M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z",
        XerIconKind.ShieldCheck => "M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z M9 12l2 2 4-4",
        XerIconKind.Search => "M11 3a8 8 0 1 0 0 16 8 8 0 1 0 0-16z M21 21l-4.35-4.35",
        XerIconKind.Lock => "M5 11h14a2 2 0 0 1 2 2v7a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-7a2 2 0 0 1 2-2z M7 11V7a5 5 0 0 1 10 0v4",
        XerIconKind.Unlock => "M5 11h14a2 2 0 0 1 2 2v7a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-7a2 2 0 0 1 2-2z M7 11V7a5 5 0 0 1 9.9-1",
        XerIconKind.Globe => "M12 2a10 10 0 1 0 0 20 10 10 0 1 0 0-20z M2 12h20 M12 2a15.3 15.3 0 0 1 4 10 15.3 15.3 0 0 1-4 10 15.3 15.3 0 0 1-4-10 15.3 15.3 0 0 1 4-10z",
        XerIconKind.Star or XerIconKind.StarFilled => "M12 2l3.09 6.26L22 9.27l-5 4.87 1.18 6.88L12 17.77l-6.18 3.25L7 14.14 2 9.27l6.91-1.01L12 2z",
        XerIconKind.Refresh => "M21 12a9 9 0 1 1-2.64-6.36 M21 3v6h-6",
        XerIconKind.Close => "M18 6L6 18 M6 6l12 12",
        XerIconKind.ArrowLeft => "M19 12H5 M12 19l-7-7 7-7",
        XerIconKind.ArrowRight => "M5 12h14 M12 5l7 7-7 7",
        XerIconKind.Book => "M2 3h6a4 4 0 0 1 4 4v14a3 3 0 0 0-3-3H2z M22 3h-6a4 4 0 0 0-4 4v14a3 3 0 0 1 3-3h7z",
        XerIconKind.Plus => "M12 5v14 M5 12h14",
        XerIconKind.MoreVertical => "M12 5a1.2 1.2 0 1 0 0.01 0z M12 12a1.2 1.2 0 1 0 0.01 0z M12 19a1.2 1.2 0 1 0 0.01 0z",
        XerIconKind.Settings => "M12 9a3 3 0 1 0 0 6 3 3 0 1 0 0-6z M19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 1 1-2.83 2.83l-.06-.06a1.65 1.65 0 0 0-1.82-.33 1.65 1.65 0 0 0-1 1.51V21a2 2 0 1 1-4 0v-.09A1.65 1.65 0 0 0 9 19.4a1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 1 1-2.83-2.83l.06-.06a1.65 1.65 0 0 0 .33-1.82 1.65 1.65 0 0 0-1.51-1H3a2 2 0 1 1 0-4h.09A1.65 1.65 0 0 0 4.6 9a1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 1 1 2.83-2.83l.06.06a1.65 1.65 0 0 0 1.82.33H9a1.65 1.65 0 0 0 1-1.51V3a2 2 0 1 1 4 0v.09a1.65 1.65 0 0 0 1 1.51 1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 1 1 2.83 2.83l-.06.06a1.65 1.65 0 0 0-.33 1.82V9a1.65 1.65 0 0 0 1.51 1H21a2 2 0 1 1 0 4h-.09a1.65 1.65 0 0 0-1.51 1z",
        XerIconKind.Key => "M21 2l-2 2m-7.61 7.61a5.5 5.5 0 1 1-7.778 7.778 5.5 5.5 0 0 1 7.777-7.777zm0 0L15.5 7.5m0 0l3 3L22 7l-3-3m-3.5 3.5L19 4",
        XerIconKind.Bookmark => "M19 21l-7-5-7 5V5a2 2 0 0 1 2-2h10a2 2 0 0 1 2 2z",
        XerIconKind.History => "M3 12a9 9 0 1 0 3-6.7L3 8 M3 3v5h5 M12 7v5l4 2",
        XerIconKind.Download => "M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4 M7 10l5 5 5-5 M12 15V3",
        XerIconKind.Archive => "M21 8v13H3V8 M1 3h22v5H1z M10 12h4",
        XerIconKind.Info => "M12 2a10 10 0 1 0 0 20 10 10 0 1 0 0-20z M12 16v-4 M12 8h.01",
        XerIconKind.ChevronRight => "M9 18l6-6-6-6",
        XerIconKind.Check => "M20 6L9 17l-5-5",
        XerIconKind.Trash => "M3 6h18 M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6m3 0V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2",
        XerIconKind.EyeOff => "M17.94 17.94A10.07 10.07 0 0 1 12 20c-7 0-11-8-11-8a18.45 18.45 0 0 1 5.06-5.94 M9.9 4.24A9.12 9.12 0 0 1 12 4c7 0 11 8 11 8a18.5 18.5 0 0 1-2.16 3.19 m-6.72-1.07a3 3 0 1 1-4.24-4.24 M1 1l22 22",
        XerIconKind.Sparkle => "M12 2l2.4 7.6L22 12l-7.6 2.4L12 22l-2.4-7.6L2 12l7.6-2.4z",
        XerIconKind.Briefcase => "M4 7h16a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V9a2 2 0 0 1 2-2z M16 20V5a2 2 0 0 0-2-2h-4a2 2 0 0 0-2 2v15",
        XerIconKind.Layers => "M12 2L2 7l10 5 10-5-10-5z M2 17l10 5 10-5 M2 12l10 5 10-5",
        XerIconKind.Zap => "M13 2L3 14h9l-1 8 10-12h-9l1-8z",
        XerIconKind.FileText => "M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z M14 2v6h6 M16 13H8 M16 17H8 M10 9H8",
        XerIconKind.RotateCcw => "M3 12a9 9 0 1 0 3-6.7L3 8 M3 3v5h5",
        XerIconKind.Moon => "M21 12.79A9 9 0 1 1 11.21 3 7 7 0 0 0 21 12.79z",
        XerIconKind.Sun => "M12 7a5 5 0 1 0 0 10 5 5 0 1 0 0-10z M12 1v2 M12 21v2 M4.22 4.22l1.42 1.42 M18.36 18.36l1.42 1.42 M1 12h2 M21 12h2 M4.22 19.78l1.42-1.42 M18.36 5.64l1.42-1.42",
        XerIconKind.Tabs => "M4 6h16a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2z M8 2h8",
        _ => string.Empty
    };
}
