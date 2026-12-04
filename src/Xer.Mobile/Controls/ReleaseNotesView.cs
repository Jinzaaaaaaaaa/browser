using SearchBrowser.Services;

namespace Xer.Mobile.Controls;

/// <summary>Release content stays native text; images and raw HTML are never executed or fetched.</summary>
public sealed class ReleaseNotesView : VerticalStackLayout
{
    private string? _notes;

    public void SetNotes(string notes)
    {
        if (_notes == notes) return;
        _notes = notes;
        Children.Clear();
        Spacing = 10;
        if (string.IsNullOrWhiteSpace(notes)) { Add(Text("No release notes available.", 14)); return; }
        IReadOnlyList<ReleaseNoteSection> sections;
        try { sections = ReleaseNotesDocument.Parse(notes); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            Add(Text(notes, 14));
            return;
        }
        var pending = new Queue<Func<View>>();
        foreach (var section in sections)
        {
            pending.Enqueue(() =>
            {
                var heading = RichText(ReleaseNotesDocument.Inline(section.Title), 17, true);
                heading.Margin = new Thickness(0, 8, 0, 0);
                SemanticProperties.SetHeadingLevel(heading, SemanticHeadingLevel.Level2);
                return heading;
            });
            foreach (var block in section.Blocks)
                pending.Enqueue(() => Block(block));
        }
        var more = XerUi.CreateButton("Show more release notes", XerButtonVariant.Secondary);
        void AppendPage()
        {
            Children.Remove(more);
            for (int i = 0; i < 40 && pending.Count > 0; i++) Add(pending.Dequeue()());
            if (pending.Count > 0) Add(more);
        }
        more.Clicked += (_, _) => AppendPage();
        AppendPage();
    }

    private static View Block(ReleaseNoteBlock block)
    {
        var text = RichText(block.Runs, block.Kind == "Heading" ? 15 : 14, block.Kind == "Heading");
        if (block.Kind == "Heading") SemanticProperties.SetHeadingLevel(text, SemanticHeadingLevel.Level3);
        var body = new VerticalStackLayout { Spacing = 4 };
        body.Add(text);
        foreach (var uri in block.Runs.Where(r => r.Link != null).Select(r => r.Link!).Distinct())
        {
            var link = XerUi.CreateButton("Open " + uri.Host, XerButtonVariant.Secondary);
            SemanticProperties.SetDescription(link, "Open external link: " + uri.AbsoluteUri);
            link.Clicked += async (_, _) =>
            {
                try { await Launcher.Default.OpenAsync(uri); }
                catch (Exception ex) when (ex is FeatureNotSupportedException or InvalidOperationException) { }
            };
            body.Add(link);
        }
        if (block.Kind != "List") return body;
        var row = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) }, ColumnSpacing = 8,
            Margin = new Thickness(Math.Min(block.Level, 6) * 12, 0, 0, 0) };
        row.Add(Text(block.Prefix, 14), 0);
        row.Add(body, 1);
        return row;
    }

    private static Label Text(string value, double size)
    {
        var label = new Label { Text = value, FontSize = size, LineBreakMode = LineBreakMode.WordWrap };
        label.SetDynamicResource(Label.TextColorProperty, "TextPrimaryColor");
        return label;
    }

    private static Label RichText(IReadOnlyList<ReleaseNoteRun> runs, double size, bool heading)
    {
        var label = Text("", size);
        var formatted = new FormattedString();
        foreach (var run in runs)
        {
            var span = new Span { Text = run.Text,
                FontAttributes = (heading || run.Bold ? FontAttributes.Bold : FontAttributes.None) | (run.Italic ? FontAttributes.Italic : FontAttributes.None),
                FontFamily = run.Code ? "monospace" : null };
            formatted.Spans.Add(span);
        }
        label.FormattedText = formatted;
        return label;
    }
}
