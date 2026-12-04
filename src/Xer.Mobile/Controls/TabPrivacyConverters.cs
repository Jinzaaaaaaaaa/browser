using System.Globalization;
using Xer.Mobile.Controls;

namespace Xer.Mobile.Controls;

/// <summary>
/// Resolves whether a tab ID belongs to a Private tab for Tabs &amp; Spaces row rendering.
/// </summary>
public sealed class TabPrivacyIconConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool isPrivate = value is string tabId &&
                         Application.Current is App app &&
                         app.BrowserState.IsTabPrivate(tabId);
        return isPrivate ? XerIconKind.EyeOff : XerIconKind.Globe;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class TabPrivacyBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string tabId &&
        Application.Current is App app &&
        app.BrowserState.IsTabPrivate(tabId);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
