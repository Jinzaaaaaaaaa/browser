using System.IO;
using SearchBrowser.Models;
using SearchBrowser.Services;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class PasswordVaultServiceTests : IDisposable
{
    private readonly string _vaultFile;
    private readonly PasswordVaultService _vault;

    public PasswordVaultServiceTests()
    {
        _vaultFile = Path.Combine(Path.GetTempPath(), $"vault_{Guid.NewGuid():N}.dat");
        _vault = new PasswordVaultService(_vaultFile);
    }

    [Fact]
    public void AddOrUpdate_EncryptsAtRestAndMatchesExactHttpsOrigin()
    {
        _vault.AddOrUpdate(new VaultCredential
        {
            SiteHost = "www.github.com",
            Username = "octocat",
            Password = "super-secret-password-123"
        });

        Assert.True(File.Exists(_vaultFile));
        var rawBytes = File.ReadAllText(_vaultFile);
        Assert.DoesNotContain("super-secret-password-123", rawBytes);
        Assert.DoesNotContain("octocat", rawBytes);

        Assert.Single(_vault.FindMatchingForOrigin("https://www.github.com/path"));
        Assert.Single(_vault.FindMatchingForHost("www.github.com"));
        Assert.Empty(_vault.FindMatchingForHost("github.com"));
        Assert.Empty(_vault.FindMatchingForHost("gist.github.com"));
        Assert.Empty(_vault.FindMatchingForOrigin("http://www.github.com"));
        Assert.Empty(_vault.FindMatchingForOrigin("https://www.github.com:8443"));
        Assert.Empty(_vault.FindMatchingForHost("evilgithub.com"));
        Assert.Empty(_vault.FindMatchingForHost("example.com"));

        var loaded = _vault.LoadAll();
        Assert.Single(loaded);
        Assert.Equal("octocat", loaded[0].Username);
        Assert.Equal("super-secret-password-123", loaded[0].Password);

        _vault.Delete(loaded[0].Id);
        Assert.Empty(_vault.LoadAll());
    }

    public void Dispose()
    {
        if (File.Exists(_vaultFile))
            File.Delete(_vaultFile);
    }
}
