using Android.App;
using Android.Content;
using SearchBrowser.Models;

namespace Xer.Mobile.Services;

public static class AndroidDownloadStatusReader
{
    public sealed record Status(DownloadItem Item, DownloadState State, long Received, long Total);
    public static IReadOnlyList<Status> Read(IEnumerable<DownloadItem> items)
    {
        var results = new List<Status>();
        var manager = global::Android.App.Application.Context.GetSystemService(Context.DownloadService) as DownloadManager;
        if (manager == null) return results;
        foreach (var item in items)
        {
            long id = Preferences.Default.Get("DownloadManager." + item.Id, -1L);
            if (id < 0) continue;
            using var query = new DownloadManager.Query().SetFilterById(id);
            using var cursor = manager.InvokeQuery(query);
            if (cursor == null || !cursor.MoveToFirst())
            {
                results.Add(new(item, DownloadState.Cancelled, item.BytesReceived, item.TotalBytes));
                continue;
            }
            var status = (DownloadStatus)cursor.GetInt(cursor.GetColumnIndexOrThrow(DownloadManager.ColumnStatus));
            var state = status switch
            {
                DownloadStatus.Successful => DownloadState.Completed,
                DownloadStatus.Failed => DownloadState.Interrupted,
                DownloadStatus.Paused => DownloadState.Paused,
                _ => DownloadState.InProgress
            };
            results.Add(new(item, state,
                Math.Max(0, cursor.GetLong(cursor.GetColumnIndexOrThrow(DownloadManager.ColumnBytesDownloadedSoFar))),
                Math.Max(0, cursor.GetLong(cursor.GetColumnIndexOrThrow(DownloadManager.ColumnTotalSizeBytes)))));
        }
        return results;
    }
}
