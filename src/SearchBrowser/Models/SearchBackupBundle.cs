using System.Text.Json.Serialization;

namespace SearchBrowser.Models;

/// <summary>
/// Encrypted single-file backup containing Search Browser settings, shortcuts, bangs, spaces, pinned items, and tabs.
/// </summary>
public sealed class SearchBackupBundle
{
    public int SchemaVersion { get; set; } = 1;
    public DateTime ExportedUtc { get; set; } = DateTime.UtcNow;
    public string AppVersion { get; set; } = "1.0.0";
    public AppSettings Settings { get; set; } = new();
    public List<Space> Spaces { get; set; } = [];
    public string? ActiveSpaceId { get; set; }
    public List<BookmarkItem>? Bookmarks { get; set; }

    [JsonIgnore]
    public bool WasEncrypted { get; set; }
}
