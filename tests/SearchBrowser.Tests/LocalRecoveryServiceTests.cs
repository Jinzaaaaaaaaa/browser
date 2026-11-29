using System.IO;
using System.Security.Cryptography;
using SearchBrowser.Models;
using SearchBrowser.Services;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class LocalRecoveryServiceTests : IDisposable
{
    private const long MaxRecoveryBytes = 32L * 1024 * 1024;
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"SearchRecoveryTests_{Guid.NewGuid():N}");
    private readonly MutableTimeProvider _clock = new(new DateTimeOffset(2026, 11, 26, 8, 0, 0, TimeSpan.Zero));
    private readonly LocalRecoveryService _recovery;

    public LocalRecoveryServiceTests()
    {
        Directory.CreateDirectory(_tempDir);
        _recovery = new LocalRecoveryService(_tempDir, _clock);
    }

    [Fact]
    public void CaptureAndRestore_RoundtripCompressedSnapshot()
    {
        var path = Path.Combine(_tempDir, "settings.json");
        File.WriteAllText(path, "{\"Theme\":\"Light\"}");

        var snapshot = _recovery.Capture(RecoveryDataKind.Settings, force: true);

        Assert.NotNull(snapshot);
        Assert.EndsWith(".json.gz", Assert.Single(Directory.GetFiles(Path.Combine(_tempDir, "Recovery"))));
        Assert.True(snapshot!.CompressedSizeBytes < new FileInfo(path).Length + 64);
        File.WriteAllText(path, "{\"Theme\":\"Dark\"}");

        _recovery.Restore(snapshot);

        Assert.Equal("{\"Theme\":\"Light\"}", File.ReadAllText(path));
        Assert.Equal(2, _recovery.ListSnapshots().Count);
    }

    [Fact]
    public void Capture_ThrottlesOrdinarySnapshotsButForceBypassesThrottle()
    {
        var path = Path.Combine(_tempDir, "settings.json");
        File.WriteAllText(path, "{\"Theme\":\"Light\"}");

        var first = _recovery.Capture(RecoveryDataKind.Settings);
        File.WriteAllText(path, "{\"Theme\":\"Dark\"}");

        Assert.Null(_recovery.Capture(RecoveryDataKind.Settings));
        Assert.NotNull(_recovery.Capture(RecoveryDataKind.Settings, force: true));
        Assert.Equal(2, _recovery.ListSnapshots().Count);

        _clock.Advance(TimeSpan.FromMinutes(10));
        Assert.NotNull(_recovery.Capture(RecoveryDataKind.Settings));
        Assert.Equal(3, _recovery.ListSnapshots().Count);
        Assert.NotNull(first);
    }

    [Fact]
    public void Capture_RetainsAtMostSixSnapshotsPerCategory()
    {
        var path = Path.Combine(_tempDir, "session.json");
        RecoverySnapshot? oldest = null;
        for (var index = 0; index < 7; index++)
        {
            File.WriteAllText(path, $"{{\"Revision\":{index}}}");
            var snapshot = _recovery.Capture(RecoveryDataKind.Session, force: true);
            oldest ??= snapshot;
            _clock.Advance(TimeSpan.FromSeconds(1));
        }

        var snapshots = _recovery.ListSnapshots();
        Assert.Equal(6, snapshots.Count);
        Assert.DoesNotContain(snapshots, item => item.Id == oldest!.Id);
    }

    [Fact]
    public void Capture_EnforcesAggregateSizeCap()
    {
        var path = Path.Combine(_tempDir, "settings.json");
        for (var index = 0; index < 6; index++)
        {
            File.WriteAllBytes(path, RandomNumberGenerator.GetBytes(6 * 1024 * 1024));
            _recovery.Capture(RecoveryDataKind.Settings, force: true);
        }

        var snapshots = _recovery.ListSnapshots();
        Assert.True(snapshots.Sum(snapshot => snapshot.CompressedSizeBytes) <= MaxRecoveryBytes);
        Assert.True(snapshots.Count < 6);
    }

    [Fact]
    public void Restore_RejectsInvalidSnapshotId()
    {
        var path = Path.Combine(_tempDir, "settings.json");
        File.WriteAllText(path, "{\"Theme\":\"Current\"}");
        var invalid = new RecoverySnapshot("../outside", RecoveryDataKind.Settings, _clock.GetUtcNow().UtcDateTime, 0);

        Assert.Throws<InvalidDataException>(() => _recovery.Restore(invalid));
        Assert.Equal("{\"Theme\":\"Current\"}", File.ReadAllText(path));
    }

    [Fact]
    public void Restore_CapturesCurrentStateBeforeReplacingIt()
    {
        var path = Path.Combine(_tempDir, "bookmarks.json");
        File.WriteAllText(path, "[{\"Title\":\"Before\"}]");
        var original = _recovery.Capture(RecoveryDataKind.Bookmarks, force: true)!;
        File.WriteAllText(path, "[{\"Title\":\"Current\"}]");
        var current = _recovery.Capture(RecoveryDataKind.Bookmarks, force: true)!;

        _recovery.Restore(original);
        Assert.Equal("[{\"Title\":\"Before\"}]", File.ReadAllText(path));

        var beforeRestore = Assert.Single(_recovery.ListSnapshots(), snapshot =>
            snapshot.Id != original.Id && snapshot.Id != current.Id);
        _recovery.Restore(beforeRestore);
        Assert.Equal("[{\"Title\":\"Current\"}]", File.ReadAllText(path));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    private sealed class MutableTimeProvider(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset _now = initial;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan amount) => _now = _now.Add(amount);
    }
}
