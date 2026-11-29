using System.Windows.Media;

namespace SearchBrowser.Models;

public sealed class OmniboxSuggestionItem
{
    public string Icon { get; init; } = "🔍";
    public Brush IconBrush { get; init; } = Brushes.SlateGray;
    public string Title { get; init; } = string.Empty;
    public string Subtitle { get; init; } = string.Empty;
    public string TargetUrl { get; init; } = string.Empty;

    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? TargetUrl : Title;
    public string DisplaySubtitle =>
        string.Equals(DisplayTitle, Subtitle, StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : Subtitle;
    public string DisplaySeparator =>
        !string.IsNullOrWhiteSpace(DisplaySubtitle) &&
        !string.Equals(DisplayTitle, DisplaySubtitle, StringComparison.OrdinalIgnoreCase)
            ? " — "
            : string.Empty;

    public bool HasSubtitle => !string.IsNullOrWhiteSpace(Subtitle);
    public bool CanRemove { get; init; }
    public string Badge { get; init; } = string.Empty;
    public bool HasBadge => !string.IsNullOrWhiteSpace(Badge);
    public Brush BadgeBgBrush { get; init; } = Brushes.Transparent;
    public Brush BadgeBorderBrush { get; init; } = Brushes.Transparent;
    public Brush BadgeFgBrush { get; init; } = Brushes.LightSlateGray;
}
