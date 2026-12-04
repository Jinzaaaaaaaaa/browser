using Microsoft.Maui.Controls.Shapes;

namespace Xer.Mobile.Controls;

/// <summary>
/// Full-width top header bar for secondary mobile pages with a 48x48 back button and hairline divider.
/// </summary>
public sealed class XerPageHeader : ContentView
{
    private readonly Label _titleLabel;
    private readonly XerIconButton _backButton;
    private readonly ContentView _trailingHost;

    public static readonly BindableProperty TitleProperty = BindableProperty.Create(
        nameof(Title),
        typeof(string),
        typeof(XerPageHeader),
        string.Empty,
        propertyChanged: (b, _, v) => ((XerPageHeader)b)._titleLabel.Text = (string?)v ?? string.Empty);

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public View? TrailingContent
    {
        get => _trailingHost.Content;
        set => _trailingHost.Content = value;
    }

    public event EventHandler? BackClicked;

    public XerPageHeader()
    {
        _backButton = new XerIconButton
        {
            IconKind = XerIconKind.ArrowLeft,
            IconSize = 20
        };
        SemanticProperties.SetDescription(_backButton, "Navigate back");
        _backButton.Clicked += (_, _) => BackClicked?.Invoke(this, EventArgs.Empty);

        _titleLabel = new Label
        {
            FontSize = 19,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center,
            LineBreakMode = LineBreakMode.TailTruncation
        };
        _titleLabel.SetDynamicResource(Label.TextColorProperty, "TextPrimaryColor");

        _trailingHost = new ContentView
        {
            VerticalOptions = LayoutOptions.Center,
            HorizontalOptions = LayoutOptions.End
        };

        var row = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            Padding = new Thickness(4, 4, 12, 4),
            MinimumHeightRequest = 56
        };
        row.SetDynamicResource(BackgroundColorProperty, "BgSidebarColor");
        row.Add(_backButton, 0, 0);
        row.Add(_titleLabel, 1, 0);
        row.Add(_trailingHost, 2, 0);

        var divider = new BoxView { HeightRequest = 1 };
        divider.SetDynamicResource(BoxView.ColorProperty, "BorderHairlineColor");

        var stack = new VerticalStackLayout { Spacing = 0 };
        stack.Add(row);
        stack.Add(divider);
        Content = stack;
    }
}
