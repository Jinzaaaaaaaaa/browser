namespace SearchBrowser.Models;

public enum BrowserSyncStatus
{
    FirstSyncChoiceRequired,
    NoChange,
    PublishLocal,
    ApplyShared,
    ConflictChoiceRequired,
    Failed
}

public enum BrowserSyncResolution
{
    PublishLocal,
    UseShared
}

public sealed record BrowserSyncResult(
    BrowserSyncStatus Status,
    string? SharedFingerprint = null,
    SearchBackupBundle? SharedBundle = null,
    string? Error = null);
