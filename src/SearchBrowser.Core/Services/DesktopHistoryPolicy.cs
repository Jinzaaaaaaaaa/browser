using System.Globalization;
using SearchBrowser.Models;

namespace SearchBrowser.Services;

public static class DesktopHistoryPolicy
{
    public static DateTime? KnownUtc(DateTime stored) => stored == default ? null : stored.Kind == DateTimeKind.Unspecified
        ? DateTime.SpecifyKind(stored, DateTimeKind.Utc) : stored.ToUniversalTime();

    public static string DateGroup(DateTime stored, DateTime localToday, TimeZoneInfo zone)
    {
        if (KnownUtc(stored) is not { } utc) return "Date unavailable";
        var day = TimeZoneInfo.ConvertTimeFromUtc(utc, zone).Date;
        return day == localToday.Date ? "Today" : day == localToday.Date.AddDays(-1) ? "Yesterday" : day.ToString("D", CultureInfo.CurrentCulture);
    }

    public static IReadOnlyList<HistoryEntry> Search(IEnumerable<HistoryEntry> entries, string query, CancellationToken token)
    {
        var result = new List<HistoryEntry>();
        query = query.Trim();
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (query.Length == 0 || (entry.Title ?? "").Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (entry.Url ?? "").Contains(query, StringComparison.OrdinalIgnoreCase)) result.Add(entry);
        }
        return result.OrderByDescending(e => KnownUtc(e.VisitedUtc) ?? DateTime.MinValue).ToArray();
    }

    public static bool InRange(DateTime stored, DateTime utcNow, TimeSpan? range) => range == null ||
        KnownUtc(stored) is { } utc && utc >= utcNow.ToUniversalTime() - range.Value;
}
