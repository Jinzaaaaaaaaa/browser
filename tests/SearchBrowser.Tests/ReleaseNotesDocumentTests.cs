using System.Text.Json;
using SearchBrowser.Services;
using Xer.Mobile.Services;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class ReleaseNotesDocumentTests
{
    [Fact]
    public void PlatformHeadings_ArePrioritizedWithoutInventingChanges()
    {
        var sections = ReleaseNotesDocument.Parse("## Windows / Desktop\n- Desktop fix\n## Android / Mobile\n### Privacy & security\n- **Safe** *storage* with `AES`\n  1. Nested change\n## Downloads & verification\n- Signing notice");
        Assert.Equal(new[] { "Android / Mobile", "Windows / Desktop", "Downloads & verification" }, sections.Select(s => s.Title));
        Assert.Equal("Heading", sections[0].Blocks[0].Kind);
        var item = sections[0].Blocks[1];
        Assert.Equal("•", item.Prefix);
        Assert.Contains(item.Runs, r => r.Text == "Safe" && r.Bold);
        Assert.Contains(item.Runs, r => r.Text == "storage" && r.Italic);
        Assert.Contains(item.Runs, r => r.Text == "AES" && r.Code);
        Assert.Equal(1, sections[0].Blocks[2].Level);
        Assert.Equal("1.", sections[0].Blocks[2].Prefix);
        Assert.Contains(sections[2].Blocks[0].Runs, r => r.Text == "Signing notice");
    }

    [Fact]
    public void RemoteMarkup_IsTextAndImagesNeverBecomeRequests()
    {
        var runs = ReleaseNotesDocument.Inline("<script>alert(1)</script> [Safe](https://example.com/notes) [Bad](javascript:evil) ![tracker](https://tracker.example/pixel)");
        Assert.Single(runs, r => r.Link != null);
        Assert.Equal("https://example.com/notes", runs.Single(r => r.Link != null).Link!.AbsoluteUri);
        Assert.Contains(runs, r => r.Text.Contains("<script>"));
        Assert.Contains(runs, r => r.Text == "tracker" && r.Link == null);
    }

    [Fact]
    public void EmptyMalformedUnicodeAndCode_AreReadable()
    {
        Assert.Empty(ReleaseNotesDocument.Parse(null));
        var sections = ReleaseNotesDocument.Parse("**unfinished\n更新\n\n```text\n*literal*\n```\n");
        Assert.Equal("General", Assert.Single(sections).Title);
        Assert.Contains(sections[0].Blocks[0].Runs, r => r.Text.Contains("**unfinished\n更新"));
        Assert.Equal("*literal*", sections[0].Blocks[1].Runs[0].Text);
        Assert.True(sections[0].Blocks[1].Runs[0].Code);
        Assert.Equal("lib_search_browser.so", string.Concat(ReleaseNotesDocument.Inline("lib_search_browser.so").Select(r => r.Text)));
    }

    [Fact]
    public void LongReleaseBody_RetainsTrailingCompatibilityAndSecurityNotices()
    {
        var notes = new string('x', 17000) + "\n## Compatibility\n- Keep existing signing identity.\n";
        var json = JsonSerializer.Serialize(new[] { new { draft = false, prerelease = false, body = notes,
            assets = new[] { new { name = "Xer-Android-test.apk", browser_download_url = "https://github.com/Jinzaaaaaaaaa/browser/releases/download/v1/Xer-Android-test.apk",
                size = 10, digest = "sha256:" + new string('a', 64) } } } });
        Assert.Equal(notes, Assert.Single(AndroidReleaseCatalog.Parse(json, "Jinzaaaaaaaaa/browser")).ReleaseNotes);
        Assert.Contains(ReleaseNotesDocument.Parse(notes).SelectMany(s => s.Blocks).SelectMany(b => b.Runs), r => r.Text.Contains("Keep existing signing identity."));
    }

    [Fact]
    public void SetextHeadingsAndCombinedEmphasis_AreSemantic()
    {
        var section = Assert.Single(ReleaseNotesDocument.Parse("Android / Mobile\n===\n- ***Important*** update"));
        Assert.Equal("Android / Mobile", section.Title);
        Assert.Contains(section.Blocks[0].Runs, r => r.Text == "Important" && r.Bold && r.Italic);
        Assert.Contains(ReleaseNotesDocument.Inline("**Bold *nested***"), r => r.Text == "nested" && r.Bold && r.Italic);
        Assert.Contains(ReleaseNotesDocument.Inline("*Italic **nested***"), r => r.Text == "nested" && r.Bold && r.Italic);
    }
}
