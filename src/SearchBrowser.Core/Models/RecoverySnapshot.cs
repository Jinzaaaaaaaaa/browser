namespace SearchBrowser.Models;

public enum RecoveryDataKind
{
    Settings,
    Session,
    Bookmarks
}

public sealed record RecoverySnapshot(
    string Id,
    RecoveryDataKind Kind,
    DateTime CapturedUtc,
    long CompressedSizeBytes);
