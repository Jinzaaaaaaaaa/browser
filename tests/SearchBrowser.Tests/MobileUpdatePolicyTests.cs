using System.IO;
using System.Text.Json;
using SearchBrowser.Models;
using Xer.Mobile.Services;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class MobileUpdatePolicyTests
{
    private const string Repository = "Jinzaaaaaaaaa/browser";
    private static string Catalog(string url = "https://github.com/Jinzaaaaaaaaa/browser/releases/download/v1.4.7/Xer-Android-1.4.7.apk",
        string? digest = "sha256:639e2c14474d6a467a6a6d7f34e47cd7270fc0b3e7b8da806de3ebc87d5d5dd7", long size = 37366389,
        bool prerelease = false, bool draft = false) => JsonSerializer.Serialize(new[] { new { draft, prerelease, body = "Release notes", assets = new[] { new { name = "Xer-Android-1.4.7.apk", browser_download_url = url, size, digest } } } });

    [Fact]
    public void OfficialStableMetadata_PreservesTrustedDigestSizeAndNotes()
    {
        var release = Assert.Single(AndroidReleaseCatalog.Parse(Catalog(), Repository));
        Assert.Equal(37366389, release.Size);
        Assert.Equal("639e2c14474d6a467a6a6d7f34e47cd7270fc0b3e7b8da806de3ebc87d5d5dd7", release.Sha256);
        Assert.Equal("Release notes", release.ReleaseNotes);
    }

    [Theory]
    [InlineData("http://github.com/Jinzaaaaaaaaa/browser/releases/download/v1/file.apk")]
    [InlineData("https://github.com.evil.example/Jinzaaaaaaaaa/browser/releases/download/v1/file.apk")]
    [InlineData("https://github.com/attacker/browser/releases/download/v1/file.apk")]
    [InlineData("https://user:password@github.com/Jinzaaaaaaaaa/browser/releases/download/v1/file.apk")]
    [InlineData("https://github.com:444/Jinzaaaaaaaaa/browser/releases/download/v1/file.apk")]
    public void UnexpectedDownloadIdentity_IsRejected(string url) =>
        Assert.Throws<InvalidDataException>(() => AndroidReleaseCatalog.Parse(Catalog(url), Repository));

    [Theory]
    [InlineData(null, 100)]
    [InlineData("sha256:bad", 100)]
    [InlineData("sha256:639e2c14474d6a467a6a6d7f34e47cd7270fc0b3e7b8da806de3ebc87d5d5dd7", 0)]
    [InlineData("sha256:639e2c14474d6a467a6a6d7f34e47cd7270fc0b3e7b8da806de3ebc87d5d5dd7", 400000000)]
    public void MissingDigestOrUnboundedSize_IsRejected(string? digest, long size) =>
        Assert.Throws<InvalidDataException>(() => AndroidReleaseCatalog.Parse(Catalog(digest: digest, size: size), Repository));

    [Fact]
    public void PrereleasesAndDrafts_AreNeverSelected()
    {
        Assert.Empty(AndroidReleaseCatalog.Parse(Catalog(prerelease: true), Repository));
        Assert.Empty(AndroidReleaseCatalog.Parse(Catalog(draft: true), Repository));
    }

    [Theory]
    [InlineData("https://release-assets.githubusercontent.com/file.apk", true)]
    [InlineData("https://objects.githubusercontent.com/file.apk", true)]
    [InlineData("https://evil.example/file.apk", false)]
    [InlineData("http://release-assets.githubusercontent.com/file.apk", false)]
    [InlineData("https://user@release-assets.githubusercontent.com/file.apk", false)]
    public void Redirects_StayOnOfficialHttpsAssetHosts(string uri, bool expected) =>
        Assert.Equal(expected, AndroidReleaseCatalog.IsRedirectUrl(new Uri(uri)));

    [Fact]
    public async Task OfficialReleaseCatalog_LiveCheckWhenOptedIn()
    {
        if (Environment.GetEnvironmentVariable("XER_LIVE_RELEASE_CHECK") != "1") return;
        using var client = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Xer-Android-Verification/1.0");
        var json = await client.GetStringAsync($"https://api.github.com/repos/{Repository}/releases?per_page=20");
        var artifacts = AndroidReleaseCatalog.Parse(json, Repository);
        Assert.NotEmpty(artifacts);
        Assert.All(artifacts, artifact =>
        {
            Assert.True(AndroidReleaseCatalog.IsArtifactUrl(artifact.Url, Repository));
            Assert.InRange(artifact.Size, 1, AndroidReleaseCatalog.MaxApkBytes);
            Assert.Equal(64, artifact.Sha256.Length);
        });
    }

    [Fact]
    public void RecoveryAndPortableBackupSnapshot_ExcludePrivateTabsAndDetachPublicTabs()
    {
        var session = new SessionState();
        var space = new Space { Id = "space", ActiveTabId = "private" };
        space.Tabs.Add(new BrowserTab { Id = "public", Url = "https://example.com/", Title = "Public" });
        space.Tabs.Add(new BrowserTab { Id = "private", Url = "https://private.example/", Title = "Private" });
        session.Spaces.Add(space);
        var snapshot = SessionPrivacySnapshot.Create(session, new HashSet<string> { "private" });
        var tab = Assert.Single(Assert.Single(snapshot.Spaces).Tabs);
        Assert.Equal("public", tab.Id);
        space.Tabs[0].Url = "https://changed.example/";
        Assert.Equal("https://example.com/", tab.Url);
        Assert.DoesNotContain("private.example", JsonSerializer.Serialize(snapshot));
    }
}
