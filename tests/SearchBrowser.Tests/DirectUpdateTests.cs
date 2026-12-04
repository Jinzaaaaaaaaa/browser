using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using SearchBrowser.Installer.Services;
using SearchBrowser.Services;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class DirectUpdateTests
{
    private sealed class FixtureHandler(byte[] bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes), RequestMessage = request });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DownloadVerifiesContentAndRemovesFailedInstaller(bool validDigest)
    {
        byte[] bytes = Encoding.UTF8.GetBytes("Non-executable updater test fixture");
        string hash = Convert.ToHexString(SHA256.HashData(bytes));
        string path = Path.Combine(Path.GetTempPath(), $"Xer-update-{Guid.NewGuid():N}.bin");
        using var client = new HttpClient(new FixtureHandler(bytes));
        try
        {
            var download = AppUpdateService.DownloadVerifiedSetupAsync(client, new Uri("https://github.com/Jinzaaaaaaaaa/browser/releases/download/v1.4.10/SearchBrowserSetup.exe"), validDigest ? hash : new string('0', 64), path, CancellationToken.None);
            if (validDigest)
            {
                await download;
                Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
            }
            else
            {
                await Assert.ThrowsAsync<InvalidDataException>(() => download);
                Assert.False(File.Exists(path));
            }
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public void PortableUpdateKeepsDataAndUnrelatedFilesInPlace()
    {
        string root = Path.Combine(Path.GetTempPath(), $"Xer-portable-update-{Guid.NewGuid():N}");
        string stage = Path.Combine(root, "stage"), app = Path.Combine(root, "app"), data = Path.Combine(app, "Data");
        try
        {
            Directory.CreateDirectory(Path.Combine(stage, "Data")); Directory.CreateDirectory(data);
            File.WriteAllText(Path.Combine(stage, "Xer.exe"), "new fixture");
            File.WriteAllText(Path.Combine(stage, "Data", "settings.json"), "must not overwrite");
            File.WriteAllText(Path.Combine(app, "Xer.exe"), "old fixture");
            File.WriteAllText(Path.Combine(app, "notes.txt"), "unrelated");
            File.WriteAllText(Path.Combine(data, "settings.json"), "original settings");
            PortableUpdateFiles.Apply(stage, app, data, Path.Combine(root, "backup"));
            Assert.Equal("new fixture", File.ReadAllText(Path.Combine(app, "Xer.exe")));
            Assert.Equal("original settings", File.ReadAllText(Path.Combine(data, "settings.json")));
            Assert.Equal("unrelated", File.ReadAllText(Path.Combine(app, "notes.txt")));
            Assert.Equal("old fixture", File.ReadAllText(Path.Combine(root, "backup", "Xer.exe")));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void PortableUpdateRollsBackEarlierCopiesOnFailure()
    {
        string root = Path.Combine(Path.GetTempPath(), $"Xer-rollback-{Guid.NewGuid():N}");
        string stage = Path.Combine(root, "stage"), app = Path.Combine(root, "app");
        try
        {
            Directory.CreateDirectory(stage); Directory.CreateDirectory(Path.Combine(app, "Data"));
            File.WriteAllText(Path.Combine(stage, "one.dll"), "new one");
            File.WriteAllText(Path.Combine(stage, "two.dll"), "new two");
            File.WriteAllText(Path.Combine(app, "one.dll"), "old one");
            File.WriteAllText(Path.Combine(app, "two.dll"), "old two");
            using (File.Open(Path.Combine(app, "two.dll"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Assert.Throws<IOException>(() => PortableUpdateFiles.Apply(stage, app, Path.Combine(app, "Data"), Path.Combine(root, "backup")));
            Assert.Equal("old one", File.ReadAllText(Path.Combine(app, "one.dll")));
            Assert.Equal("old two", File.ReadAllText(Path.Combine(app, "two.dll")));
            Assert.Equal("old one", File.ReadAllText(Path.Combine(root, "backup", "one.dll")));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
