using System.Windows;
using System.Windows.Controls;

namespace SearchBrowser.Helpers;

/// <summary>
/// Attached hints for Fluent WPF styles (placeholders, subtitles, Fluent glyphs, selection state, PasswordBox empty tracking).
/// </summary>
public static class ControlHints
{
    public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.RegisterAttached(
        "Placeholder",
        typeof(string),
        typeof(ControlHints),
        new PropertyMetadata(string.Empty));

    public static string GetPlaceholder(DependencyObject obj) => (string)obj.GetValue(PlaceholderProperty);
    public static void SetPlaceholder(DependencyObject obj, string value) => obj.SetValue(PlaceholderProperty, value);

    public static readonly DependencyProperty SubtitleProperty = DependencyProperty.RegisterAttached(
        "Subtitle",
        typeof(string),
        typeof(ControlHints),
        new PropertyMetadata(string.Empty));

    public static string GetSubtitle(DependencyObject obj) => (string)obj.GetValue(SubtitleProperty);
    public static void SetSubtitle(DependencyObject obj, string value) => obj.SetValue(SubtitleProperty, value);

    public static readonly DependencyProperty IconGlyphProperty = DependencyProperty.RegisterAttached(
        "IconGlyph",
        typeof(string),
        typeof(ControlHints),
        new PropertyMetadata(string.Empty));

    public static string GetIconGlyph(DependencyObject obj) => (string)obj.GetValue(IconGlyphProperty);
    public static void SetIconGlyph(DependencyObject obj, string value) => obj.SetValue(IconGlyphProperty, value);

    public static readonly DependencyProperty IsSelectedProperty = DependencyProperty.RegisterAttached(
        "IsSelected",
        typeof(bool),
        typeof(ControlHints),
        new PropertyMetadata(false));

    public static bool GetIsSelected(DependencyObject obj) => (bool)obj.GetValue(IsSelectedProperty);
    public static void SetIsSelected(DependencyObject obj, bool value) => obj.SetValue(IsSelectedProperty, value);

    public static readonly DependencyProperty HasPasswordProperty = DependencyProperty.RegisterAttached(
        "HasPassword",
        typeof(bool),
        typeof(ControlHints),
        new PropertyMetadata(false));

    public static bool GetHasPassword(DependencyObject obj) => (bool)obj.GetValue(HasPasswordProperty);
    public static void SetHasPassword(DependencyObject obj, bool value) => obj.SetValue(HasPasswordProperty, value);

    public static readonly DependencyProperty AttachPasswordMonitorProperty = DependencyProperty.RegisterAttached(
        "AttachPasswordMonitor",
        typeof(bool),
        typeof(ControlHints),
        new PropertyMetadata(false, OnAttachPasswordMonitorChanged));

    public static bool GetAttachPasswordMonitor(DependencyObject obj) => (bool)obj.GetValue(AttachPasswordMonitorProperty);
    public static void SetAttachPasswordMonitor(DependencyObject obj, bool value) => obj.SetValue(AttachPasswordMonitorProperty, value);

    private static void OnAttachPasswordMonitorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not PasswordBox pb)
            return;

        pb.PasswordChanged -= OnPasswordChanged;
        if (e.NewValue is true)
        {
            pb.PasswordChanged += OnPasswordChanged;
            SetHasPassword(pb, !string.IsNullOrEmpty(pb.Password));
        }
    }

    private static void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (sender is PasswordBox pb)
            SetHasPassword(pb, !string.IsNullOrEmpty(pb.Password));
    }
}
