using System.IO;
using System.Text.Json;
using SearchBrowser.Models;
using SearchBrowser.Services;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class DesktopHistoryPolicyTests
{
    [Theory]
    [InlineData(1009)]
    [InlineData(10000)]
    public void LargeHistorySearchPreservesIdsOrderingAndExactMatches(int count)
    {
        var origin = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var visits = Enumerable.Range(0, count).Select(i => new HistoryEntry
        {
            Id = $"visit-{i}", Title = $"Fixture {i}",
            Url = $"https://example.test/{i}", VisitedUtc = origin.AddSeconds(i)
        }).ToArray();
        var all = DesktopHistoryPolicy.Search(visits, "", CancellationToken.None).ToArray();
        Assert.Equal(count, all.Length);
        Assert.Equal(count, all.Select(v => v.Id).Distinct().Count());
        Assert.Equal(visits.Reverse().Select(v => v.Id), all.Select(v => v.Id));
        Assert.Equal($"visit-{count - 1}", Assert.Single(DesktopHistoryPolicy.Search(visits, $"Fixture {count - 1}", CancellationToken.None)).Id);
        Assert.Empty(DesktopHistoryPolicy.Search(visits, "no-match-fixture", CancellationToken.None));
    }

    [Fact]
    public void LocalCalendarGrouping_UsesZoneAndPreservesUnknownDates()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("Test+8", TimeSpan.FromHours(8), "Test+8", "Test+8");
        var today = new DateTime(2026, 12, 5);
        Assert.Equal("Today", DesktopHistoryPolicy.DateGroup(new DateTime(2026, 12, 4, 17, 0, 0, DateTimeKind.Utc), today, zone));
        Assert.Equal("Yesterday", DesktopHistoryPolicy.DateGroup(new DateTime(2026, 12, 4, 15, 0, 0, DateTimeKind.Utc), today, zone));
        Assert.Equal("Date unavailable", DesktopHistoryPolicy.DateGroup(default, today, zone));
    }

    [Fact]
    public void Search_RetainsIndividualVisitIdentityAndOrdersNewestFirst()
    {
        var first = new HistoryEntry { Id = "one", Url = "https://example.com/page", Title = "Older", VisitedUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) };
        var second = new HistoryEntry { Id = "two", Url = first.Url, Title = "Newer", VisitedUtc = first.VisitedUtc.AddHours(1) };
        Assert.Equal(new[] { "two", "one" }, DesktopHistoryPolicy.Search([first, second], "EXAMPLE", CancellationToken.None).Select(v => v.Id));
        Assert.Single(DesktopHistoryPolicy.Search([first, second], "NEWER", CancellationToken.None));
        Assert.Throws<OperationCanceledException>(() => DesktopHistoryPolicy.Search([first], "", new CancellationToken(true)));
    }

    [Fact]
    public void Range_UsesElapsedUtcTimeAndInclusiveBoundary()
    {
        var now = new DateTime(2026, 11, 1, 7, 0, 0, DateTimeKind.Utc);
        Assert.True(DesktopHistoryPolicy.InRange(now.AddHours(-1), now, TimeSpan.FromHours(1)));
        Assert.False(DesktopHistoryPolicy.InRange(now.AddHours(-1).AddTicks(-1), now, TimeSpan.FromHours(1)));
        Assert.False(DesktopHistoryPolicy.InRange(default, now, TimeSpan.FromDays(7)));
        Assert.True(DesktopHistoryPolicy.InRange(default, now, null));
    }

    [Fact]
    public void MissingLegacyTimestamp_IsNotInvented()
    {
        var entry = JsonSerializer.Deserialize<HistoryEntry>("{\"Id\":\"legacy\",\"Url\":\"https://example.com/\"}")!;
        Assert.Null(DesktopHistoryPolicy.KnownUtc(entry.VisitedUtc));
    }

    [Fact]
    public void Storage_RetainsStableVisitIdsAndReportsCorruptHistory()
    {
        var path = Path.Combine(Path.GetTempPath(), "Xer-History-Test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var storage = new StorageService(path);
            var visits = new[] { new HistoryEntry { Id = "visit-1", Url = "https://example.com/", VisitedUtc = DateTime.UtcNow },
                new HistoryEntry { Id = "visit-2", Url = "https://example.com/", VisitedUtc = DateTime.UtcNow.AddMinutes(-1) } };
            Assert.True(storage.TrySaveHistory(visits));
            Assert.Equal(new[] { "visit-1", "visit-2" }, storage.LoadHistory().Select(v => v.Id));
            Assert.False(storage.HistoryLoadFailed);
            File.WriteAllText(storage.HistoryPath, "{invalid");
            Assert.Empty(storage.LoadHistory());
            Assert.True(storage.HistoryLoadFailed);
            Assert.Equal("{invalid", File.ReadAllText(storage.HistoryPath));
            File.WriteAllText(storage.HistoryPath, "[]");
            Assert.Empty(storage.LoadHistory());
            Assert.False(storage.HistoryLoadFailed);
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }
}
