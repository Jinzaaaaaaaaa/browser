using SearchBrowser.Models;
using SearchBrowser.Views;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class SettingsHistoryWindowContractTests
{
    [Fact]
    public void RestoreBackupRequested_ReportsWhetherPersistentStateWasSaved()
    {
        var restoreEvent = typeof(SettingsHistoryWindow).GetEvent(nameof(SettingsHistoryWindow.RestoreBackupRequested));

        Assert.Equal(typeof(Func<SearchBackupBundle, IReadOnlyList<RecoverySnapshot>, bool>), restoreEvent?.EventHandlerType);
    }
}
