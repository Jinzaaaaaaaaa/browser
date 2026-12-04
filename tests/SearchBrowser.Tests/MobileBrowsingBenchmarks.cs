using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SearchBrowser.Models;
using Xer.Mobile.Services;
using Xunit;
using Xunit.Abstractions;

namespace SearchBrowser.Tests;

/// <summary>Synthetic host timings only. These do not measure Android layout, WebView, scrolling or device memory.</summary>
public sealed class MobileBrowsingBenchmarks(ITestOutputHelper output)
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(15)]
    [InlineData(50)]
    [InlineData(100)]
    public void TabQueryAndPreviewEvictionStayBounded(int count)
    {
        var tabs = Enumerable.Range(0, count).Select(i => new BrowserTab
        {
            Id = "tab-" + i, SpaceId = "personal", Title = "Article " + i, Url = "https://example.test/" + i
        }).ToArray();
        var cache = new MobilePreviewCache();
        var png = PreviewPng();
        var before = GC.GetTotalMemory(true);
        var watch = Stopwatch.StartNew();
        for (int cycle = 0; cycle < 5; cycle++)
        {
            foreach (var tab in tabs)
            {
                cache.Begin(tab.Id, cycle);
                Assert.True(cache.Put(tab.Id, cycle, png.ToArray(), 240 * 300 * 4));
            }
            Assert.Equal(count, MobileTabQuery.Filter(tabs, _ => false, false, "personal", false, "article").Count());
            Assert.Empty(MobileTabQuery.Filter(tabs, _ => false, true, "personal", true, "article"));
            Assert.InRange(cache.BytesUsed, 0, cache.ByteBudget);
            foreach (var tab in tabs) cache.Remove(tab.Id);
            Assert.Equal(0, cache.BytesUsed);
        }
        watch.Stop();
        var retained = GC.GetTotalMemory(true) - before;
        output.WriteLine($"HOST tabs={count}: five fill/query/close cycles={watch.Elapsed.TotalMilliseconds:F2} ms; PNG={png.Length:N0} bytes; retained managed delta={retained:N0} bytes; final cache={cache.BytesUsed} bytes.");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(100)]
    [InlineData(10000)]
    public async Task HistoryColdReadSearchPagingAndRestartPreserveAllVisits(int count)
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "history.json");
        try
        {
            var now = new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
            var entries = Enumerable.Range(0, count).Select(i => new HistoryEntry
            {
                Id = "visit-" + i, Title = "Article " + i, Url = "https://example.test/" + i,
                VisitedUtc = now.AddMinutes(-i), SpaceId = "personal"
            }).ToArray();
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(entries));
            var repository = new MobileHistoryRepository(path);
            var watch = Stopwatch.StartNew();
            var first = await repository.QueryAsync("", 0, 50);
            var cold = watch.Elapsed.TotalMilliseconds;
            Assert.Equal(count, first.Total);
            Assert.Equal(Math.Min(count, 50), first.Items.Count);
            watch.Restart();
            var match = await repository.QueryAsync("Article 9999", 0, 50);
            var query = watch.Elapsed.TotalMilliseconds;
            Assert.Equal(count == 10000 ? 1 : 0, match.Total);
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.QueryAsync("", 0, 50, cancelled.Token));
            watch.Restart();
            int seen = 0;
            while (seen < count)
            {
                var page = await repository.QueryAsync("", seen, 50);
                Assert.InRange(page.Items.Count, 1, 50);
                seen += page.Items.Count;
            }
            var paging = watch.Elapsed.TotalMilliseconds;
            Assert.Equal(count, seen);
            watch.Restart();
            await repository.UpsertAsync(new HistoryEntry { Id = "fresh", Title = "Fresh", Url = "https://fresh.test", VisitedUtc = now.AddMinutes(1) });
            var persist = watch.Elapsed.TotalMilliseconds;
            Assert.Equal(count + 1, (await new MobileHistoryRepository(path).QueryAsync("", 0, 50)).Total);
            Assert.Equal(1, await repository.DeleteAsync(id: "fresh"));
            Assert.Equal(count, (await new MobileHistoryRepository(path).QueryAsync("", 0, 50)).Total);
            output.WriteLine($"HOST visits={count}: cold page={cold:F2} ms; indexed-text substring search={query:F2} ms; all 50-row pages={paging:F2} ms; atomic append={persist:F2} ms; file={new FileInfo(path).Length:N0} bytes.");
        }
        finally { Directory.Delete(directory, true); }
    }

    private static byte[] PreviewPng()
    {
        var pixels = new byte[240 * 300 * 4];
        new Random(42).NextBytes(pixels);
        for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        var source = BitmapSource.Create(240, 300, 96, 96, PixelFormats.Bgra32, null, pixels, 240 * 4);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream(); encoder.Save(stream); return stream.ToArray();
    }
}
