namespace SearchBrowser.Models;

public sealed class BrowserSyncConfig
{
    public string FolderPath { get; set; } = string.Empty;
    public string? LastSharedFingerprint { get; set; }
    public bool RememberPassphrase { get; set; }
    public string? ProtectedPassphrase { get; set; }
}
