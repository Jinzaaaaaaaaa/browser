using System.Text;
using System.Text.RegularExpressions;

namespace SearchBrowser.Services;

public sealed record ReleaseNoteRun(string Text, bool Bold = false, bool Italic = false, bool Code = false, Uri? Link = null);
public sealed record ReleaseNoteBlock(string Kind, int Level, string Prefix, IReadOnlyList<ReleaseNoteRun> Runs);
public sealed record ReleaseNoteSection(string Title, IReadOnlyList<ReleaseNoteBlock> Blocks);

/// <summary>Plain-data Markdown subset for native release notes. Never creates HTML or fetches remote content.</summary>
public static class ReleaseNotesDocument
{
    private static readonly Regex Heading = new(@"^ {0,3}(#{1,6})\s+(.+?)\s*#*\s*$", RegexOptions.CultureInvariant);
    private static readonly Regex List = new(@"^(\s*)([-+*]|\d+[.)])\s+(.+)$", RegexOptions.CultureInvariant);

    public static IReadOnlyList<ReleaseNoteSection> Parse(string? markdown)
    {
        var sections = new List<ReleaseNoteSection>();
        var blocks = new List<ReleaseNoteBlock>();
        var title = "General";
        var fence = "";
        var paragraph = new StringBuilder();
        void Flush()
        {
            if (paragraph.Length == 0) return;
            blocks.Add(new("Paragraph", 0, "", Inline(paragraph.ToString())));
            paragraph.Clear();
        }
        foreach (var raw in (markdown ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = raw.TrimEnd();
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("```") || trimmed.StartsWith("~~~"))
            {
                Flush();
                var marker = trimmed[..3];
                if (fence == marker) fence = "";
                else if (fence.Length == 0) fence = marker;
                else blocks.Add(new("Code", 0, "", [new(line, Code: true)]));
                continue;
            }
            if (fence.Length > 0) { blocks.Add(new("Code", 0, "", [new(line, Code: true)])); continue; }
            if (string.IsNullOrWhiteSpace(line)) { Flush(); continue; }
            if (paragraph.Length > 0 && trimmed.Length >= 3 && (trimmed.All(c => c == '=') || trimmed.All(c => c == '-')))
            {
                if (blocks.Count > 0) sections.Add(new(title, blocks.ToArray()));
                title = paragraph.ToString();
                paragraph.Clear();
                blocks.Clear();
                continue;
            }
            var heading = Heading.Match(line);
            if (heading.Success)
            {
                Flush();
                int level = heading.Groups[1].Length;
                if (level <= 2)
                {
                    if (blocks.Count > 0) sections.Add(new(title, blocks.ToArray()));
                    title = heading.Groups[2].Value;
                    blocks.Clear();
                }
                else blocks.Add(new("Heading", level, "", Inline(heading.Groups[2].Value)));
                continue;
            }
            var list = List.Match(line);
            if (list.Success)
            {
                Flush();
                var marker = list.Groups[2].Value;
                blocks.Add(new("List", Math.Min(12, list.Groups[1].Value.Replace("\t", "    ").Length / 2),
                    char.IsDigit(marker[0]) ? marker : "•", Inline(list.Groups[3].Value)));
                continue;
            }
            if (paragraph.Length > 0) paragraph.Append('\n');
            paragraph.Append(line);
        }
        Flush();
        if (blocks.Count > 0) sections.Add(new(title, blocks.ToArray()));
        // Reorder only explicit platform headings; never infer changes or categories from prose.
        return sections.OrderBy(s => IsMobile(s.Title) ? 0 : IsSecondary(s.Title) ? 2 : 1).ToArray();
    }

    private static bool IsMobile(string title) => title.Contains("Android", StringComparison.OrdinalIgnoreCase) || title.Contains("Mobile", StringComparison.OrdinalIgnoreCase);
    private static bool IsSecondary(string title) => title.Contains("Windows", StringComparison.OrdinalIgnoreCase) || title.Contains("Desktop", StringComparison.OrdinalIgnoreCase) || title.Contains("Download", StringComparison.OrdinalIgnoreCase) || title.Contains("Distribution", StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyList<ReleaseNoteRun> Inline(string text) => Inline(text, false, false, 0);
    private static IReadOnlyList<ReleaseNoteRun> Inline(string text, bool bold, bool italic, int depth)
    {
        var runs = new List<ReleaseNoteRun>();
        var plain = new StringBuilder();
        bool linksExhausted = false;
        void Flush() { if (plain.Length > 0) { runs.Add(new(plain.ToString(), bold, italic)); plain.Clear(); } }
        for (int i = 0; i < text.Length;)
        {
            if (text[i] == '\\' && i + 1 < text.Length) { plain.Append(text[i + 1]); i += 2; continue; }
            if (text[i] == '`')
            {
                int end = text.IndexOf('`', i + 1);
                if (end > i + 1) { Flush(); runs.Add(new(text[(i + 1)..end], bold, italic, true)); i = end + 1; continue; }
            }
            bool image = text[i] == '!' && i + 1 < text.Length && text[i + 1] == '[';
            if (!linksExhausted && (text[i] == '[' || image))
            {
                int start = i + (image ? 2 : 1);
                int end = text.IndexOf("](", start, StringComparison.Ordinal);
                int close = end < 0 ? -1 : text.IndexOf(')', end + 2);
                if (end < 0 || close < 0) linksExhausted = true;
                if (close > end && end >= start)
                {
                    Flush();
                    var target = text[(end + 2)..close].Trim();
                    Uri? link = !image && Uri.TryCreate(target, UriKind.Absolute, out var uri) &&
                        (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) && string.IsNullOrEmpty(uri.UserInfo) ? uri : null;
                    runs.Add(new(text[start..end], bold, italic, Link: link));
                    i = close + 1; continue;
                }
            }
            if (depth < 8 && text[i] is '*' or '_')
            {
                char marker = text[i];
                if (i + 2 < text.Length && text[i + 1] == marker && text[i + 2] == marker)
                {
                    int tripleEnd = text.IndexOf(new string(marker, 3), i + 3, StringComparison.Ordinal);
                    if (tripleEnd > i + 3)
                    {
                        Flush();
                        runs.AddRange(Inline(text[(i + 3)..tripleEnd], true, true, depth + 1));
                        i = tripleEnd + 3; continue;
                    }
                }
                bool strong = i + 1 < text.Length && text[i + 1] == marker;
                string delimiter = strong ? new string(marker, 2) : marker.ToString();
                int size = delimiter.Length;
                int end = text.IndexOf(delimiter, i + size, StringComparison.Ordinal);
                if (strong && end >= 0 && end + 2 < text.Length && text[end + 2] == marker) end++;
                if (!strong)
                {
                    while (end >= 0 && end + 1 < text.Length && text[end + 1] == marker)
                    {
                        if (end + 2 < text.Length && text[end + 2] == marker) { end += 2; break; }
                        end = text.IndexOf(marker, end + 2);
                    }
                }
                // Underscores inside identifiers are literal.
                bool boundary = marker != '_' || i == 0 || !char.IsLetterOrDigit(text[i - 1]);
                if (boundary && end > i + size && !char.IsWhiteSpace(text[i + size]))
                {
                    Flush();
                    runs.AddRange(Inline(text[(i + size)..end], bold || strong, italic || !strong, depth + 1));
                    i = end + size; continue;
                }
            }
            plain.Append(text[i++]);
        }
        Flush();
        return runs;
    }
}
