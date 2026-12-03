using SearchBrowser.Services;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class ReleaseVersionTests
{
    [Fact]
    public void UpdaterVersion_MatchesApplicationAssemblyVersion()
    {
        var assemblyVersion = typeof(AppUpdateService).Assembly.GetName().Version!;
        Assert.Equal(AppUpdateService.CurrentVersion, assemblyVersion.ToString(3));
    }
}
