using System.IO;
using SearchBrowser.Models;
using SearchBrowser.Services;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class PortableBackupCodecTests
{
    [Fact]
    public void EncodeAndDecode_RoundtripSettingsAndSpaces()
    {
        var bundle = CreateBundle();

        var decoded = PortableBackupCodec.Decode(
            PortableBackupCodec.Encode(bundle, "correct horse battery"),
            "correct horse battery");

        Assert.Equal("Light", decoded.Settings.Theme);
        Assert.Equal("Work", Assert.Single(decoded.Spaces).Name);
        Assert.Equal("https://example.com", Assert.Single(decoded.Spaces[0].Tabs).Url);
    }

    [Fact]
    public void Encode_RejectsPassphraseShorterThanTwelveCharacters()
    {
        Assert.Throws<InvalidDataException>(() => PortableBackupCodec.Encode(CreateBundle(), "short-pass"));
    }

    [Fact]
    public void Encode_RejectsPassphraseLongerThan1024Characters()
    {
        Assert.Throws<InvalidDataException>(() => PortableBackupCodec.Encode(CreateBundle(), new string('x', 1025)));
    }

    [Fact]
    public void Decode_RejectsWrongPassphrase()
    {
        var envelope = PortableBackupCodec.Encode(CreateBundle(), "correct horse battery");

        Assert.Throws<InvalidDataException>(() => PortableBackupCodec.Decode(envelope, "incorrect passphrase"));
    }

    [Fact]
    public void Decode_RejectsModifiedAuthenticationTag()
    {
        var envelope = PortableBackupCodec.Encode(CreateBundle(), "correct horse battery");
        envelope[^1] ^= 0x01;

        Assert.Throws<InvalidDataException>(() => PortableBackupCodec.Decode(envelope, "correct horse battery"));
    }

    [Fact]
    public void Decode_RejectsTruncatedEnvelope()
    {
        var envelope = PortableBackupCodec.Encode(CreateBundle(), "correct horse battery");

        Assert.Throws<InvalidDataException>(() => PortableBackupCodec.Decode(envelope.AsSpan(0, envelope.Length - 1), "correct horse battery"));
    }

    [Fact]
    public void Decode_RejectsUnsupportedVersion()
    {
        var envelope = PortableBackupCodec.Encode(CreateBundle(), "correct horse battery");
        envelope[13] = 3;

        Assert.Throws<InvalidDataException>(() => PortableBackupCodec.Decode(envelope, "correct horse battery"));
    }

    [Fact]
    public void Decode_RejectsOversizedEnvelope()
    {
        var envelope = new byte[32 * 1024 * 1024 + 1];

        Assert.Throws<InvalidDataException>(() => PortableBackupCodec.Decode(envelope, "correct horse battery"));
    }

    [Fact]
    public void GetFingerprint_IgnoresExportMetadata()
    {
        var first = CreateBundle();
        var second = CreateBundle();
        second.AppVersion = "2.0.0";
        second.ExportedUtc = first.ExportedUtc.AddDays(1);

        Assert.Equal(PortableBackupCodec.GetFingerprint(first), PortableBackupCodec.GetFingerprint(second));
    }

    [Fact]
    public void GetFingerprint_ChangesWhenBrowserDataChanges()
    {
        var first = CreateBundle();
        var changed = CreateBundle();
        changed.Settings.Theme = "Dark";

        Assert.NotEqual(PortableBackupCodec.GetFingerprint(first), PortableBackupCodec.GetFingerprint(changed));
    }

    [Fact]
    public void Encode_RejectsUnsupportedBundleSchemaVersion()
    {
        var bundle = CreateBundle();
        bundle.SchemaVersion = 1;

        Assert.Throws<InvalidDataException>(() => PortableBackupCodec.Encode(bundle, "correct horse battery"));
    }

    [Fact]
    public void Encode_RejectsUnsafeOrDuplicateBookmarks()
    {
        var bundle = CreateBundle();
        bundle.Bookmarks =
        [
            new BookmarkItem { Id = "duplicate", Title = "Unsafe", Url = "javascript:alert(1)" },
            new BookmarkItem { Id = "duplicate", Title = "Duplicate", Url = "https://example.com" }
        ];

        Assert.Throws<InvalidDataException>(() => PortableBackupCodec.Encode(bundle, "correct horse battery"));
    }

    private static SearchBackupBundle CreateBundle()
    {
        var space = new Space { Id = "work", Name = "Work" };
        space.Tabs.Add(new BrowserTab
        {
            Id = "tab1",
            SpaceId = "work",
            Title = "Example",
            Url = "https://example.com",
            LastActiveUtc = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc)
        });
        var bundle = new SearchBackupBundle
        {
            SchemaVersion = 2,
            AppVersion = "1.0.0",
            ExportedUtc = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
            Settings = new AppSettings { Theme = "Light" },
            Spaces = [space],
            Bookmarks = []
        };
        return bundle;
    }
}
