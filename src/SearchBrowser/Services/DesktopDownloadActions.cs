using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using SearchBrowser.Helpers;
using SearchBrowser.Models;

namespace SearchBrowser.Services;

/// <summary>Desktop actions use authoritative records and never delete downloaded files.</summary>
public static class DesktopDownloadActions
{
    public static bool IsFileDragActive { get; private set; }

    public static DataObject? CreateFileDrop(DownloadItem item)
    {
        if (!TryGetCompletedPath(item, out var path)) return null;
        var data = new DataObject();
        data.SetData(DataFormats.FileDrop, new[] { path }, autoConvert: false);
        return data;
    }

    public static void DragFile(UIElement stableSource, DataObject data, Action started)
    {
        bool notified = false;
        QueryContinueDragEventHandler onContinue = (_, _) => { if (!notified) { notified = true; started(); } };
        IsFileDragActive = true;
        stableSource.AddHandler(DragDrop.QueryContinueDragEvent, onContinue, true);
        try { DragDrop.DoDragDrop(stableSource, data, DragDropEffects.Copy); }
        finally
        {
            stableSource.RemoveHandler(DragDrop.QueryContinueDragEvent, onContinue);
            System.Windows.Input.Mouse.Capture(null);
            IsFileDragActive = false;
        }
    }
    public static bool IsFinishedRecord(DownloadItem item) => item.State is DownloadState.Completed or DownloadState.Cancelled;
    public static bool CanRemove(DownloadItem item) => item.State is DownloadState.Completed or DownloadState.Cancelled or DownloadState.Interrupted;

    public static bool TryGetCompletedPath(DownloadItem item, out string path)
    {
        path = "";
        if (item.State != DownloadState.Completed || string.IsNullOrWhiteSpace(item.FullPath)) return false;
        try
        {
            if (!Path.IsPathFullyQualified(item.FullPath) || item.FullPath.StartsWith(@"\\", StringComparison.Ordinal)) return false;
            var resolved = Path.GetFullPath(item.FullPath);
            if (!File.Exists(resolved) || (File.GetAttributes(resolved) & (FileAttributes.Directory | FileAttributes.Device)) != 0) return false;
            using var stream = new FileStream(resolved, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            path = resolved;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException) { return false; }
    }

    public static bool IsOwned(App app, DownloadItem item) => app.Downloads.Any(record => ReferenceEquals(record, item));

    public static void Open(App app, Window owner, DownloadItem item)
    {
        if (IsOwned(app, item) && TryGetCompletedPath(item, out var path))
            UiShellHelper.OpenDownloadedFileWithPrompt(owner, path, app.Storage.LogError, "OpenDownload");
    }

    public static void Reveal(App app, DownloadItem item)
    {
        if (!IsOwned(app, item) || !TryGetCompletedPath(item, out var path)) return;
        IntPtr id = ILCreateFromPathW(path);
        if (id == IntPtr.Zero) return;
        try { SHOpenFolderAndSelectItems(id, 0, IntPtr.Zero, 0); }
        finally { ILFree(id); }
    }

    public static void Remove(App app, DownloadItem item)
    {
        if (!IsOwned(app, item) || !CanRemove(item)) return;
        app.Downloads.Remove(item);
        app.SaveDownloads();
    }

    public static string Status(DownloadItem item)
    {
        if (item.State == DownloadState.Completed)
            return TryGetCompletedPath(item, out _) ? (item.TotalBytes > 0 || item.BytesReceived > 0 ? $"{item.ProgressLabel} · Completed" : "Completed") : "File unavailable · moved, deleted or inaccessible";
        return item.State == DownloadState.InProgress ? $"Downloading · {item.ProgressLabel}" : item.ProgressLabel;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr ILCreateFromPathW(string path);
    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern void ILFree(IntPtr id);
    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHOpenFolderAndSelectItems(IntPtr id, uint count, IntPtr children, uint flags);
}
