using System.Collections.ObjectModel;

namespace SearchBrowser.Models;

/// <summary>
/// Persistent workspace session state (spaces, tabs, window bounds, adblock metrics).
/// </summary>
public sealed class SessionState
{
    public ObservableCollection<Space> Spaces { get; set; } = [];
    public string? ActiveSpaceId { get; set; }
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double WindowWidth { get; set; } = 1360;
    public double WindowHeight { get; set; } = 860;
    public bool WindowMaximized { get; set; }
    public long TotalAdsBlocked { get; set; }
}
