using System.IO;
using SearchBrowser.Models;
using SearchBrowser.Services;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class DesktopDownloadActionsTests
{
    [Fact]
    public void NativePayloadIncludesOnlyTheFinalFileAndNeverFilenameOrUrlText()
    {
        string path = Path.Combine(Path.GetTempPath(), $"Xer drag Ω {Guid.NewGuid():N}.md");
        File.WriteAllText(path, "Native drop fixture");
        try
        {
            var item = new DownloadItem { FullPath = path, FileName = "misleading.zip", Url = "https://example.test/file", State = DownloadState.Completed };
            var data = DesktopDownloadActions.CreateFileDrop(item);
            Assert.NotNull(data);
            Assert.Equal(new[] { System.Windows.DataFormats.FileDrop }, data.GetFormats(autoConvert: false));
            Assert.Equal(new[] { Path.GetFullPath(path) }, Assert.IsType<string[]>(data.GetData(System.Windows.DataFormats.FileDrop, false)));
            item.State = DownloadState.InProgress;
            Assert.Null(DesktopDownloadActions.CreateFileDrop(item));
            item.State = DownloadState.Completed;
            File.Delete(path);
            Assert.Null(DesktopDownloadActions.CreateFileDrop(item));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
    [Fact]
    public void DragEligibilityRequiresActualCompletedReadableFile()
    {
        string path = Path.Combine(Path.GetTempPath(), $"Xer test Ω {Guid.NewGuid():N}.txt");
        File.WriteAllText(path, "fixture");
        try
        {
            var item = new DownloadItem { FullPath = path, State = DownloadState.Completed };
            Assert.True(DesktopDownloadActions.TryGetCompletedPath(item, out var actual));
            Assert.Equal(Path.GetFullPath(path), actual);
            foreach (var state in new[] { DownloadState.InProgress, DownloadState.Paused, DownloadState.Cancelled, DownloadState.Interrupted })
            {
                item.State = state;
                Assert.False(DesktopDownloadActions.TryGetCompletedPath(item, out _));
            }
            item.State = DownloadState.Completed;
            item.FullPath = Path.GetTempPath();
            Assert.False(DesktopDownloadActions.TryGetCompletedPath(item, out _));
            item.FullPath = "relative.txt";
            Assert.False(DesktopDownloadActions.TryGetCompletedPath(item, out _));
            item.FullPath = path;
            File.Delete(path);
            Assert.False(DesktopDownloadActions.TryGetCompletedPath(item, out _));
            Assert.Contains("unavailable", DesktopDownloadActions.Status(item));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public void ClearingEligibilityExcludesActiveAndResumableInterruptedRecords()
    {
        foreach (var state in Enum.GetValues<DownloadState>())
        {
            var item = new DownloadItem { State = state };
            Assert.Equal(state is DownloadState.Completed or DownloadState.Cancelled, DesktopDownloadActions.IsFinishedRecord(item));
            Assert.Equal(state is DownloadState.Completed or DownloadState.Cancelled or DownloadState.Interrupted, DesktopDownloadActions.CanRemove(item));
        }
    }

    [Fact]
    public void UnknownSizeAndFailureReasonRemainTruthful()
    {
        var item = new DownloadItem { BytesReceived = 2000, TotalBytes = -1 };
        Assert.Equal(0, item.ProgressPercent);
        Assert.DoesNotContain("%", item.ProgressLabel);
        item.State = DownloadState.Interrupted;
        item.FailureReason = "Network disconnected";
        Assert.Equal("Interrupted · Network disconnected", item.ProgressLabel);
        item.FailureReason = "";
        Assert.Equal("Interrupted", item.ProgressLabel);
    }
}
