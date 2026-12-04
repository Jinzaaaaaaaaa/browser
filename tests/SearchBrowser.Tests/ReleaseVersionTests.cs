using SearchBrowser.Services;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class ReleaseVersionTests
{
    [Fact]
    public void DesktopReleaseParserReadsGitHubInstallerDigest()
    {
        string digest = new string('b', 64);
        string json = $$"""
            {"tag_name":"v1.4.11","assets":[{"name":"SearchBrowserSetup.exe",
            "browser_download_url":"https://github.com/Jinzaaaaaaaaa/browser/releases/download/v1.4.11/SearchBrowserSetup.exe",
            "digest":"sha256:{{digest}}"}]}
            """;
        var release = AppUpdateService.ParseLatestReleaseJson(json, "1.4.10");
        Assert.Equal(digest, release.SetupSha256);
        Assert.True(AppUpdateService.CanDownloadSetup(release));
    }

    [Fact]
    public void DesktopUpdateRequiresOfficialVersionedSetupAndDigest()
    {
        var release = new AppUpdateService.ReleaseCheckResult(true, true, false, "fixture", "v1.4.10",
            SetupDownloadUrl: "https://github.com/Jinzaaaaaaaaa/browser/releases/download/v1.4.10/SearchBrowserSetup.exe",
            SetupSha256: new string('a', 64));
        Assert.True(AppUpdateService.CanDownloadSetup(release));
        Assert.False(AppUpdateService.CanDownloadSetup(release with { SetupDownloadUrl = "https://other.test/setup.exe" }));
        Assert.False(AppUpdateService.CanDownloadSetup(release with { SetupSha256 = null }));
        Assert.False(AppUpdateService.CanDownloadSetup(release with { SetupSha256 = new string('g', 64) }));
        Assert.False(AppUpdateService.CanDownloadSetup(release with { UpdateAvailable = false }));
    }

    [Fact]
    public void UpdaterVersion_MatchesApplicationAssemblyVersion()
    {
        var assemblyVersion = typeof(AppUpdateService).Assembly.GetName().Version!;
        Assert.Equal(AppUpdateService.CurrentVersion, assemblyVersion.ToString(3));
    }

    [Fact]
    public void ReleaseUpdateService_UsesConfiguredJinzaRepository()
    {
        var repo = ReleaseUpdateService.GetConfiguredReleaseRepository(typeof(ReleaseUpdateService).Assembly);
        Assert.Equal("Jinzaaaaaaaaa/browser", repo);
        Assert.False(ReleaseUpdateService.IsPlaceholderReleaseRepository(repo));
    }

    [Fact]
    public void ReleaseUpdateService_ParsesAndroidApkAndNewerVersion()
    {
        const string json = """
            {
              "tag_name": "v1.5.0",
              "html_url": "https://github.com/Jinzaaaaaaaaa/browser/releases/tag/v1.5.0",
              "assets": [
                {
                  "name": "SearchBrowserSetup.exe",
                  "browser_download_url": "https://github.com/Jinzaaaaaaaaa/browser/releases/download/v1.5.0/SearchBrowserSetup.exe"
                },
                {
                  "name": "Xer-Android-1.5.0.apk",
                  "browser_download_url": "https://github.com/Jinzaaaaaaaaa/browser/releases/download/v1.5.0/Xer-Android-1.5.0.apk"
                }
              ]
            }
            """;

        var info = ReleaseUpdateService.ParseLatestReleaseJson(json, "1.4.7");
        Assert.True(info.Success);
        Assert.True(info.UpdateAvailable);
        Assert.Equal("v1.5.0", info.LatestVersion);
        Assert.Equal("https://github.com/Jinzaaaaaaaaa/browser/releases/download/v1.5.0/Xer-Android-1.5.0.apk", info.AndroidApkDownloadUrl);
        Assert.Equal("https://github.com/Jinzaaaaaaaaa/browser/releases/tag/v1.5.0", info.ReleasePageUrl);
    }

    [Fact]
    public void ReleaseUpdateService_SameOrOlderVersion_ReportsUpToDate()
    {
        const string json = """
            {
              "tag_name": "v1.4.7",
              "html_url": "https://github.com/Jinzaaaaaaaaa/browser/releases/tag/v1.4.7",
              "assets": []
            }
            """;

        var info = ReleaseUpdateService.ParseLatestReleaseJson(json, "1.4.7");
        Assert.True(info.Success);
        Assert.False(info.UpdateAvailable);
    }
}
