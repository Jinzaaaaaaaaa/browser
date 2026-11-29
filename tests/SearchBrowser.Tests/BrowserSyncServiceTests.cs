using System.Diagnostics;
using System.IO;
using SearchBrowser.Models;
using SearchBrowser.Services;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class BrowserSyncServiceTests : IDisposable
{
    private const string Passphrase = "correct horse battery";
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"SearchSyncTests_{Guid.NewGuid():N}");
    private readonly string _dataDirectory;
    private readonly string _syncDirectory;
    private readonly StorageService _storage;

    public BrowserSyncServiceTests()
    {
        _dataDirectory = Path.Combine(_root, "Data");
        _syncDirectory = Path.Combine(_root, "CloudFolder");
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_syncDirectory);
        _storage = new StorageService(_dataDirectory);
    }

    [Fact]
    public void FirstSync_RequiresChoiceThenPublishesLocalSnapshot()
    {
        var service = CreateService();
        var local = CreateBundle("Light");

        var inspection = service.Inspect(local, Passphrase);
        Assert.Equal(BrowserSyncStatus.FirstSyncChoiceRequired, inspection.Status);
        Assert.False(File.Exists(SharedPath));

        var resolved = service.Resolve(BrowserSyncResolution.PublishLocal, local, Passphrase, inspection.SharedFingerprint);

        Assert.Equal(BrowserSyncStatus.PublishLocal, resolved.Status);
        Assert.True(File.Exists(SharedPath));
        Assert.Equal(BrowserSyncStatus.NoChange, service.Inspect(local, Passphrase).Status);
    }

    [Fact]
    public void ExistingSharedSnapshotOnNewDevice_RequiresExplicitChoice()
    {
        var firstDevice = CreateService();
        var shared = CreateBundle("Light");
        var firstInspection = firstDevice.Inspect(shared, Passphrase);
        firstDevice.Resolve(BrowserSyncResolution.PublishLocal, shared, Passphrase, firstInspection.SharedFingerprint);

        var secondDevice = CreateService(Path.Combine(_root, "SecondData"));
        secondDevice.Configure(_syncDirectory, rememberPassphrase: false, passphrase: null);

        var result = secondDevice.Inspect(CreateBundle("Dark"), Passphrase);

        Assert.Equal(BrowserSyncStatus.FirstSyncChoiceRequired, result.Status);
        Assert.NotNull(result.SharedBundle);
    }

    [Fact]
    public void ExistingSharedSnapshot_NormalizesNestedSettingsCollections()
    {
        var firstDevice = CreateService();
        var shared = CreateBundle("Light");
        shared.Settings.AdBlockAllowlist = null!;
        shared.Settings.SitePermissions = null!;
        var firstInspection = firstDevice.Inspect(shared, Passphrase);
        firstDevice.Resolve(BrowserSyncResolution.PublishLocal, shared, Passphrase, firstInspection.SharedFingerprint);

        var secondDevice = new BrowserSyncService(new StorageService(Path.Combine(_root, "SecondData")));
        secondDevice.Configure(_syncDirectory, rememberPassphrase: false, passphrase: null);

        var result = secondDevice.Inspect(CreateBundle("Dark"), Passphrase);

        Assert.Equal(BrowserSyncStatus.FirstSyncChoiceRequired, result.Status);
        Assert.NotNull(result.SharedBundle?.Settings.AdBlockAllowlist);
        Assert.NotNull(result.SharedBundle?.Settings.SitePermissions);
    }

    [Fact]
    public void LocalOnlyChange_PublishesAndRecordsNewBaseline()
    {
        var service = CreateService();
        var original = CreateBundle("Light");
        var first = service.Inspect(original, Passphrase);
        service.Resolve(BrowserSyncResolution.PublishLocal, original, Passphrase, first.SharedFingerprint);

        var changed = CreateBundle("Dark");
        var inspection = service.Inspect(changed, Passphrase);
        Assert.Equal(BrowserSyncStatus.PublishLocal, inspection.Status);

        var result = service.Resolve(BrowserSyncResolution.PublishLocal, changed, Passphrase, inspection.SharedFingerprint);

        Assert.Equal(BrowserSyncStatus.PublishLocal, result.Status);
        Assert.Equal(BrowserSyncStatus.NoChange, service.Inspect(changed, Passphrase).Status);
    }

    [Fact]
    public void SharedOnlyChange_ReturnsBundleWithoutApplyingUntilCompletion()
    {
        var deviceA = CreateService();
        var baseBundle = CreateBundle("Light");
        var initial = deviceA.Inspect(baseBundle, Passphrase);
        deviceA.Resolve(BrowserSyncResolution.PublishLocal, baseBundle, Passphrase, initial.SharedFingerprint);

        var deviceB = CreateService(Path.Combine(_root, "SecondData"));
        deviceB.Configure(_syncDirectory, rememberPassphrase: false, passphrase: null);
        var sharedBefore = deviceB.Inspect(baseBundle, Passphrase).SharedFingerprint;
        deviceB.Resolve(BrowserSyncResolution.PublishLocal, CreateBundle("Dark"), Passphrase, sharedBefore);

        var inspection = deviceA.Inspect(baseBundle, Passphrase);
        Assert.Equal(BrowserSyncStatus.ApplyShared, inspection.Status);

        var resolved = deviceA.Resolve(BrowserSyncResolution.UseShared, baseBundle, Passphrase, inspection.SharedFingerprint);

        Assert.Equal(BrowserSyncStatus.ApplyShared, resolved.Status);
        Assert.Equal("Dark", resolved.SharedBundle!.Settings.Theme);
        Assert.Equal(BrowserSyncStatus.ApplyShared, deviceA.Inspect(baseBundle, Passphrase).Status);

        deviceA.CompleteSharedApply(resolved.SharedFingerprint!);

        Assert.Equal(BrowserSyncStatus.NoChange, deviceA.Inspect(resolved.SharedBundle, Passphrase).Status);
    }

    [Fact]
    public void SharedApply_RemainsPendingUntilHostCapturesRecoveryAndCompletesApply()
    {
        var deviceA = CreateService();
        var local = CreateBundle("Light");
        _storage.SaveSettings(local.Settings);
        _storage.SaveSession(StorageService.CreateDefaultSession());
        _storage.SaveBookmarks([]);
        var initial = deviceA.Inspect(local, Passphrase);
        deviceA.Resolve(BrowserSyncResolution.PublishLocal, local, Passphrase, initial.SharedFingerprint);

        var deviceB = CreateService(Path.Combine(_root, "SecondData"));
        var sharedBefore = deviceB.Inspect(local, Passphrase).SharedFingerprint;
        deviceB.Resolve(BrowserSyncResolution.PublishLocal, CreateBundle("Dark"), Passphrase, sharedBefore);

        var inspection = deviceA.Inspect(local, Passphrase);
        var resolved = deviceA.Resolve(BrowserSyncResolution.UseShared, local, Passphrase, inspection.SharedFingerprint);
        Assert.Equal(BrowserSyncStatus.ApplyShared, resolved.Status);
        Assert.Empty(_storage.Recovery.ListSnapshots());
        Assert.Equal(BrowserSyncStatus.ApplyShared, deviceA.Inspect(local, Passphrase).Status);

        foreach (var kind in new[] { RecoveryDataKind.Settings, RecoveryDataKind.Session, RecoveryDataKind.Bookmarks })
            _storage.Recovery.Capture(kind, force: true);
        var capturedKinds = _storage.Recovery.ListSnapshots().Select(snapshot => snapshot.Kind).Distinct();
        Assert.Equal(3, capturedKinds.Count());
        deviceA.CompleteSharedApply(resolved.SharedFingerprint!);

        Assert.Equal(BrowserSyncStatus.NoChange, deviceA.Inspect(resolved.SharedBundle!, Passphrase).Status);
    }

    [Fact]
    public void DivergentChanges_RequireChoiceAndCanUseSharedState()
    {
        var deviceA = CreateService();
        var baseBundle = CreateBundle("Light");
        var first = deviceA.Inspect(baseBundle, Passphrase);
        deviceA.Resolve(BrowserSyncResolution.PublishLocal, baseBundle, Passphrase, first.SharedFingerprint);
        var baseline = deviceA.Inspect(baseBundle, Passphrase).SharedFingerprint;

        var deviceB = CreateService(Path.Combine(_root, "SecondData"));
        deviceB.Configure(_syncDirectory, rememberPassphrase: false, passphrase: null);
        deviceB.CompleteSharedApply(baseline!);
        var deviceBLocal = CreateBundle("Dark");
        var deviceBInspection = deviceB.Inspect(baseBundle, Passphrase);
        deviceB.Resolve(BrowserSyncResolution.PublishLocal, deviceBLocal, Passphrase, deviceBInspection.SharedFingerprint);

        var deviceALocal = CreateBundle("Blue");
        var conflict = deviceA.Inspect(deviceALocal, Passphrase);
        Assert.Equal(BrowserSyncStatus.ConflictChoiceRequired, conflict.Status);

        var resolved = deviceA.Resolve(BrowserSyncResolution.UseShared, deviceALocal, Passphrase, conflict.SharedFingerprint);

        Assert.Equal(BrowserSyncStatus.ApplyShared, resolved.Status);
        Assert.Equal("Dark", resolved.SharedBundle!.Settings.Theme);
    }

    [Fact]
    public void DivergentChanges_CanPublishLocalChoice()
    {
        var deviceA = CreateService();
        var baseBundle = CreateBundle("Light");
        var first = deviceA.Inspect(baseBundle, Passphrase);
        deviceA.Resolve(BrowserSyncResolution.PublishLocal, baseBundle, Passphrase, first.SharedFingerprint);
        var baseline = deviceA.Inspect(baseBundle, Passphrase).SharedFingerprint;

        var deviceB = CreateService(Path.Combine(_root, "SecondData"));
        deviceB.CompleteSharedApply(baseline!);
        var deviceBInspection = deviceB.Inspect(baseBundle, Passphrase);
        deviceB.Resolve(BrowserSyncResolution.PublishLocal, CreateBundle("Dark"), Passphrase, deviceBInspection.SharedFingerprint);

        var local = CreateBundle("Blue");
        var conflict = deviceA.Inspect(local, Passphrase);
        var resolved = deviceA.Resolve(BrowserSyncResolution.PublishLocal, local, Passphrase, conflict.SharedFingerprint);
        var shared = PortableBackupCodec.Decode(File.ReadAllBytes(SharedPath), Passphrase);

        Assert.Equal(BrowserSyncStatus.PublishLocal, resolved.Status);
        Assert.Equal("Blue", shared.Settings.Theme);
    }

    [Fact]
    public void PublishLocal_AbortsWhenSharedRevisionChangedAfterInspection()
    {
        var deviceA = CreateService();
        var original = CreateBundle("Light");
        var first = deviceA.Inspect(original, Passphrase);
        deviceA.Resolve(BrowserSyncResolution.PublishLocal, original, Passphrase, first.SharedFingerprint);

        var changedA = CreateBundle("Dark");
        var staleInspection = deviceA.Inspect(changedA, Passphrase);
        var deviceB = CreateService(Path.Combine(_root, "SecondData"));
        deviceB.Configure(_syncDirectory, rememberPassphrase: false, passphrase: null);
        var current = deviceB.Inspect(original, Passphrase);
        deviceB.Resolve(BrowserSyncResolution.PublishLocal, CreateBundle("Blue"), Passphrase, current.SharedFingerprint);

        var result = deviceA.Resolve(BrowserSyncResolution.PublishLocal, changedA, Passphrase, staleInspection.SharedFingerprint);
        var shared = PortableBackupCodec.Decode(File.ReadAllBytes(SharedPath), Passphrase);

        Assert.Equal(BrowserSyncStatus.Failed, result.Status);
        Assert.Equal("Blue", shared.Settings.Theme);
    }

    [Fact]
    public void MalformedSharedEnvelope_FailsWithoutChangingLocalBundle()
    {
        File.WriteAllBytes(SharedPath, "SEARCHBACKUP\0\x02"u8.ToArray());
        var service = CreateService();
        var local = CreateBundle("Light");

        var result = service.Inspect(local, Passphrase);

        Assert.Equal(BrowserSyncStatus.Failed, result.Status);
        Assert.Equal("Light", local.Settings.Theme);
        Assert.Equal("SEARCHBACKUP\0\x02"u8.ToArray(), File.ReadAllBytes(SharedPath));
    }

    [Fact]
    public void MissingSharedSnapshotAfterBaseline_FailsClosed()
    {
        var service = CreateService();
        var original = CreateBundle("Light");
        var initial = service.Inspect(original, Passphrase);
        service.Resolve(BrowserSyncResolution.PublishLocal, original, Passphrase, initial.SharedFingerprint);
        File.Delete(SharedPath);

        var result = service.Inspect(CreateBundle("Dark"), Passphrase);

        Assert.Equal(BrowserSyncStatus.Failed, result.Status);
        Assert.False(File.Exists(SharedPath));
    }

    [Fact]
    public void FailedPublish_PreservesExistingSharedSnapshot()
    {
        var service = CreateService();
        var original = CreateBundle("Light");
        var first = service.Inspect(original, Passphrase);
        service.Resolve(BrowserSyncResolution.PublishLocal, original, Passphrase, first.SharedFingerprint);
        var existing = File.ReadAllBytes(SharedPath);
        File.SetAttributes(SharedPath, FileAttributes.ReadOnly);

        try
        {
            var changed = CreateBundle("Dark");
            var inspection = service.Inspect(changed, Passphrase);
            var result = service.Resolve(BrowserSyncResolution.PublishLocal, changed, Passphrase, inspection.SharedFingerprint);

            Assert.Equal(BrowserSyncStatus.Failed, result.Status);
            Assert.Equal(existing, File.ReadAllBytes(SharedPath));
        }
        finally
        {
            File.SetAttributes(SharedPath, FileAttributes.Normal);
        }
    }

    [Fact]
    public void Configure_RemembersOnlyDpapiProtectedPassphraseAndRejectsDataFolder()
    {
        var service = CreateService();
        service.Configure(_syncDirectory, rememberPassphrase: true, passphrase: Passphrase);

        Assert.Equal(Passphrase, service.GetRememberedPassphrase());
        var configJson = File.ReadAllText(_storage.SyncConfigPath);
        Assert.DoesNotContain(Passphrase, configJson, StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => service.Configure(_dataDirectory, false, null));
    }

    [Fact]
    public void Configure_RejectsSyncedFolderJunctionToData()
    {
        var linkedSyncDirectory = Path.Combine(_root, "CloudFolderLink");
        CreateDirectoryJunction(linkedSyncDirectory, _dataDirectory);
        var service = new BrowserSyncService(_storage);

        try
        {
            Assert.Throws<InvalidDataException>(() => service.Configure(linkedSyncDirectory, false, null));
        }
        finally
        {
            Directory.Delete(linkedSyncDirectory);
        }
    }

    [Fact]
    public void Configure_RejectsWrongRememberedPassphraseForExistingSharedSnapshot()
    {
        var service = CreateService();
        var local = CreateBundle("Light");
        var inspection = service.Inspect(local, Passphrase);
        service.Resolve(BrowserSyncResolution.PublishLocal, local, Passphrase, inspection.SharedFingerprint);

        Assert.Throws<InvalidDataException>(() => service.Configure(
            _syncDirectory, rememberPassphrase: true, passphrase: "wrong remembered passphrase"));
        Assert.False(service.LoadConfiguration().RememberPassphrase);
    }

    private string SharedPath => Path.Combine(_syncDirectory, BrowserSyncService.SharedFileName);

    private BrowserSyncService CreateService(string? dataDirectory = null)
    {
        var storage = dataDirectory == null ? _storage : new StorageService(dataDirectory);
        var service = new BrowserSyncService(storage);
        service.Configure(_syncDirectory, rememberPassphrase: false, passphrase: null);
        return service;
    }

    private static SearchBackupBundle CreateBundle(string theme) => new()
    {
        SchemaVersion = 2,
        Settings = new AppSettings { Theme = theme },
        Spaces = [],
        ActiveSpaceId = null,
        Bookmarks = []
    };

    private static void CreateDirectoryJunction(string junctionPath, string targetDirectory)
    {
        var startInfo = new ProcessStartInfo("cmd.exe")
        {
            Arguments = $"/d /c mklink /J \"{junctionPath}\" \"{targetDirectory}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not start directory junction setup.");
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"Could not create directory junction. {output} {error}");
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }
}
