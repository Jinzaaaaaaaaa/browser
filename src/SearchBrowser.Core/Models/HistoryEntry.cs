namespace SearchBrowser.Models;

/// <summary>
/// A visited page recorded in local history.
/// </summary>
public sealed class HistoryEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Url { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public DateTime VisitedUtc { get; set; } = DateTime.UtcNow;
    public string SpaceId { get; set; } = string.Empty;
}
