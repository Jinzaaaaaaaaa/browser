using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SearchBrowser.Models;

namespace SearchBrowser.Services;

/// <summary>
/// Manages encrypted snapshots in a user-selected, provider-synchronized folder.
/// </summary>
public sealed class BrowserSyncService
{
    private sealed record SharedSnapshot(SearchBackupBundle Bundle, string Fingerprint);

    public const string SharedFileName = "SearchBrowser.sync";

    private const long MaxConfigBytes = 64 * 1024;
    private const int MinPassphraseLength = 12;
    private const int MaxPassphraseLength = 1024;
    private static readonly byte[] PassphraseEntropy = "SearchBrowser.SyncPassphrase.v1"u8.ToArray();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly StorageService _storage;
    private readonly ISecretProtector? _protector;
    private readonly object _gate = new();

    public BrowserSyncService(StorageService storage, ISecretProtector? protector = null)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _protector = protector;
    }

    public void Configure(string folderPath, bool rememberPassphrase, string? passphrase)
    {
        var normalizedFolder = ValidateFolderPath(folderPath, requireExists: true);
        string? protectedPassphrase = null;
        if (rememberPassphrase)
        {
            ValidatePassphrase(passphrase);
            if (File.Exists(GetSharedPath(normalizedFolder)))
                _ = ReadShared(normalizedFolder, passphrase!);
            var plaintext = Encoding.UTF8.GetBytes(passphrase!);
            byte[]? protectedBytes = null;
            try
            {
                protectedBytes = PlatformSecurityDefaults.RequireSecretProtector(_protector).Protect(plaintext, PassphraseEntropy);
                protectedPassphrase = Convert.ToBase64String(protectedBytes);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plaintext);
                if (protectedBytes != null)
                    CryptographicOperations.ZeroMemory(protectedBytes);
            }
        }

        lock (_gate)
        {
            var previous = LoadConfig();
            var sameFolder = previous != null && string.Equals(previous.FolderPath, normalizedFolder, StringComparison.OrdinalIgnoreCase);
            var config = new BrowserSyncConfig
            {
                FolderPath = normalizedFolder,
                LastSharedFingerprint = sameFolder ? previous!.LastSharedFingerprint : null,
                RememberPassphrase = rememberPassphrase,
                ProtectedPassphrase = rememberPassphrase ? protectedPassphrase : null
            };
            SaveConfig(config);
        }
    }

    public BrowserSyncConfig LoadConfiguration()
    {
        lock (_gate)
        {
            var config = LoadConfig();
            return config == null
                ? new BrowserSyncConfig()
                : new BrowserSyncConfig
                {
                    FolderPath = config.FolderPath,
                    LastSharedFingerprint = config.LastSharedFingerprint,
                    RememberPassphrase = config.RememberPassphrase
                };
        }
    }

    public string? GetRememberedPassphrase()
    {
        lock (_gate)
        {
            var config = LoadConfig();
            if (config is not { RememberPassphrase: true, ProtectedPassphrase: { Length: > 0 } protectedValue })
                return null;

            byte[] protectedBytes;
            try
            {
                protectedBytes = Convert.FromBase64String(protectedValue);
            }
            catch (FormatException ex)
            {
                throw new InvalidDataException("The remembered sync passphrase is invalid.", ex);
            }

            byte[]? plaintext = null;
            try
            {
                plaintext = PlatformSecurityDefaults.RequireSecretProtector(_protector).Unprotect(protectedBytes, PassphraseEntropy);
                var passphrase = Encoding.UTF8.GetString(plaintext);
                ValidatePassphrase(passphrase);
                return passphrase;
            }
            catch (CryptographicException ex)
            {
                throw new InvalidDataException("This device profile cannot decrypt the remembered sync passphrase.", ex);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(protectedBytes);
                if (plaintext != null)
                    CryptographicOperations.ZeroMemory(plaintext);
            }
        }
    }

    public BrowserSyncResult Inspect(SearchBackupBundle local, string passphrase)
    {
        try
        {
            var config = GetRequiredConfig();
            ValidatePassphrase(passphrase);
            var normalizedLocal = NormalizeBundleSettings(local);
            var localFingerprint = PortableBackupCodec.GetFingerprint(normalizedLocal);
            var shared = ReadShared(config.FolderPath, passphrase);
            if (config.LastSharedFingerprint == null)
                return new BrowserSyncResult(BrowserSyncStatus.FirstSyncChoiceRequired, shared?.Fingerprint, shared?.Bundle);
            if (shared == null)
                throw new InvalidDataException("The shared snapshot is missing. Wait for the sync provider to finish before retrying.");

            if (string.Equals(localFingerprint, shared.Fingerprint, StringComparison.Ordinal))
                return new BrowserSyncResult(BrowserSyncStatus.NoChange, shared.Fingerprint);

            bool localAtBaseline = string.Equals(localFingerprint, config.LastSharedFingerprint, StringComparison.Ordinal);
            bool sharedAtBaseline = string.Equals(shared.Fingerprint, config.LastSharedFingerprint, StringComparison.Ordinal);
            if (sharedAtBaseline)
                return new BrowserSyncResult(BrowserSyncStatus.PublishLocal, shared.Fingerprint);
            if (localAtBaseline)
                return new BrowserSyncResult(BrowserSyncStatus.ApplyShared, shared.Fingerprint, shared.Bundle);
            return new BrowserSyncResult(BrowserSyncStatus.ConflictChoiceRequired, shared.Fingerprint, shared.Bundle);
        }
        catch (Exception ex)
        {
            return Failed(ex);
        }
    }

    public BrowserSyncResult Resolve(
        BrowserSyncResolution resolution,
        SearchBackupBundle local,
        string passphrase,
        string? expectedSharedFingerprint)
    {
        string? tempPath = null;
        byte[]? envelope = null;
        try
        {
            var config = GetRequiredConfig();
            ValidatePassphrase(passphrase);
            var normalizedLocal = NormalizeBundleSettings(local);
            var localFingerprint = PortableBackupCodec.GetFingerprint(normalizedLocal);
            var sharedPath = GetSharedPath(config.FolderPath);
            var currentShared = ReadShared(config.FolderPath, passphrase);
            if (!string.Equals(currentShared?.Fingerprint, expectedSharedFingerprint, StringComparison.Ordinal))
                throw new InvalidDataException("The shared snapshot changed after inspection. Sync again before resolving it.");

            if (resolution == BrowserSyncResolution.UseShared)
            {
                if (currentShared == null)
                    throw new InvalidDataException("There is no shared snapshot to apply.");
                return new BrowserSyncResult(BrowserSyncStatus.ApplyShared, currentShared.Fingerprint, currentShared.Bundle);
            }
            if (resolution != BrowserSyncResolution.PublishLocal)
                throw new InvalidDataException("Unknown sync resolution.");

            envelope = PortableBackupCodec.Encode(normalizedLocal, passphrase);
            tempPath = $"{sharedPath}.{Guid.NewGuid():N}.tmp";
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(envelope);
                stream.Flush(flushToDisk: true);
            }

            var latestShared = ReadShared(config.FolderPath, passphrase);
            if (!string.Equals(latestShared?.Fingerprint, expectedSharedFingerprint, StringComparison.Ordinal))
                throw new InvalidDataException("The shared snapshot changed before publish. Sync again before resolving it.");

            if (expectedSharedFingerprint == null)
                File.Move(tempPath, sharedPath);
            else
                File.Move(tempPath, sharedPath, overwrite: true);
            tempPath = null;

            config.LastSharedFingerprint = localFingerprint;
            SaveConfig(config);
            return new BrowserSyncResult(BrowserSyncStatus.PublishLocal, localFingerprint);
        }
        catch (Exception ex)
        {
            return Failed(ex);
        }
        finally
        {
            if (envelope != null)
                CryptographicOperations.ZeroMemory(envelope);
            if (tempPath != null && File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    public void CompleteSharedApply(string fingerprint)
    {
        ValidateFingerprint(fingerprint);
        lock (_gate)
        {
            var config = LoadConfig() ?? throw new InvalidDataException("Sync is not configured.");
            config.LastSharedFingerprint = fingerprint;
            SaveConfig(config);
        }
    }

    private BrowserSyncConfig GetRequiredConfig()
    {
        lock (_gate)
        {
            var config = LoadConfig() ?? throw new InvalidDataException("Choose a synced folder before syncing.");
            if (!Directory.Exists(config.FolderPath))
                throw new DirectoryNotFoundException("The selected synced folder is unavailable.");
            return config;
        }
    }

    private BrowserSyncConfig? LoadConfig()
    {
        var path = _storage.SyncConfigPath;
        if (!File.Exists(path))
            return null;
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Sync configuration cannot be a symbolic link or junction.");
        if (new FileInfo(path).Length > MaxConfigBytes)
            throw new InvalidDataException("Sync configuration is too large.");

        BrowserSyncConfig config;
        try
        {
            config = JsonSerializer.Deserialize<BrowserSyncConfig>(File.ReadAllBytes(path))
                     ?? throw new InvalidDataException("Sync configuration is invalid.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Sync configuration is invalid.", ex);
        }

        config.FolderPath = ValidateFolderPath(config.FolderPath, requireExists: false);
        if (config.LastSharedFingerprint != null)
            ValidateFingerprint(config.LastSharedFingerprint);
        if (config.RememberPassphrase != !string.IsNullOrEmpty(config.ProtectedPassphrase))
            throw new InvalidDataException("Sync passphrase settings are incomplete.");
        return config;
    }

    private void SaveConfig(BrowserSyncConfig config)
    {
        Directory.CreateDirectory(_storage.DataDirectory);
        var tempPath = $"{_storage.SyncConfigPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(config, JsonOptions);
            try
            {
                using var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
            File.Move(tempPath, _storage.SyncConfigPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    private static SharedSnapshot? ReadShared(string folderPath, string passphrase)
    {
        var path = GetSharedPath(folderPath);
        if (!File.Exists(path))
            return null;
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("The shared snapshot cannot be a symbolic link or junction.");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length == 0 || stream.Length > 32L * 1024 * 1024)
            throw new InvalidDataException("The shared snapshot is invalid or exceeds 32 MB.");
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        try
        {
            var bundle = PortableBackupCodec.Decode(bytes, passphrase);
            bundle.Settings = StorageService.NormalizeSettings(bundle.Settings);
            PortableBackupCodec.ValidateBackupSpaces(bundle);
            PortableBackupCodec.ValidateBackupBookmarks(bundle);
            bundle.WasEncrypted = true;
            return new SharedSnapshot(bundle, PortableBackupCodec.GetFingerprint(bundle));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private static SearchBackupBundle NormalizeBundleSettings(SearchBackupBundle bundle)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        var settingsJson = JsonSerializer.Serialize(bundle.Settings, JsonOptions);
        var settings = JsonSerializer.Deserialize<AppSettings>(settingsJson, JsonOptions);
        return new SearchBackupBundle
        {
            SchemaVersion = bundle.SchemaVersion,
            ExportedUtc = bundle.ExportedUtc,
            AppVersion = bundle.AppVersion,
            Settings = StorageService.NormalizeSettings(settings),
            Spaces = bundle.Spaces,
            ActiveSpaceId = bundle.ActiveSpaceId,
            Bookmarks = bundle.Bookmarks,
            WasEncrypted = bundle.WasEncrypted
        };
    }

    private static string GetSharedPath(string folderPath) => Path.Combine(folderPath, SharedFileName);

    private string ValidateFolderPath(string folderPath, bool requireExists)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderPath);
        string fullPath;
        try
        {
            fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folderPath));
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException("The selected synced folder path is invalid.", ex);
        }

        var dataDirectory = Path.GetFullPath(_storage.DataDirectory);
        if (IsWithin(fullPath, dataDirectory) || IsWithin(dataDirectory, fullPath))
            throw new InvalidDataException("The synced folder must not contain or be inside the browser data folder.");
        if (requireExists && !Directory.Exists(fullPath))
            throw new DirectoryNotFoundException("The selected synced folder does not exist.");

        for (var directory = new DirectoryInfo(fullPath); directory != null; directory = directory.Parent)
        {
            if (directory.Exists && (File.GetAttributes(directory.FullName) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("The selected synced folder path cannot contain symbolic links or junctions.");
        }

        return fullPath;
    }

    private static bool IsWithin(string parent, string path)
    {
        var relative = Path.GetRelativePath(parent, path);
        return relative == "." || (!Path.IsPathRooted(relative) && relative != ".." &&
                                    !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
    }

    private static void ValidatePassphrase(string? passphrase)
    {
        if (passphrase == null || passphrase.Length is < MinPassphraseLength or > MaxPassphraseLength)
            throw new InvalidDataException("Passphrases must contain between 12 and 1024 characters.");
    }

    private static void ValidateFingerprint(string fingerprint)
    {
        if (fingerprint.Length != 64 || !fingerprint.All(Uri.IsHexDigit))
            throw new InvalidDataException("Sync fingerprint is invalid.");
    }

    private static BrowserSyncResult Failed(Exception ex) =>
        new(BrowserSyncStatus.Failed, Error: ex.Message);
}
