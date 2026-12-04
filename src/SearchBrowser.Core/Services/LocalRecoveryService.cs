using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using SearchBrowser.Models;

namespace SearchBrowser.Services;

/// <summary>
/// Keeps bounded compressed snapshots of browser settings, session, and bookmarks.
/// </summary>
public sealed class LocalRecoveryService
{
    private const int MaxSnapshotsPerKind = 6;
    private const long MaxSnapshotBytes = 32L * 1024 * 1024;
    private static readonly TimeSpan CaptureInterval = TimeSpan.FromMinutes(10);
    private static readonly string[] TimestampFormats = ["yyyyMMddHHmmssfffffff"];

    private readonly string _dataDirectory;
    private readonly string _recoveryDirectory;
    private readonly TimeProvider _timeProvider;
    private readonly object _gate = new();

    public LocalRecoveryService(string dataDirectory, TimeProvider? timeProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        _dataDirectory = Path.GetFullPath(dataDirectory);
        _recoveryDirectory = Path.Combine(_dataDirectory, "Recovery");
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public IReadOnlyList<RecoverySnapshot> ListSnapshots()
    {
        lock (_gate)
            return ListSnapshotsCore().OrderByDescending(snapshot => snapshot.CapturedUtc).ToArray();
    }

    public RecoverySnapshot? Capture(RecoveryDataKind kind, bool force = false)
    {
        lock (_gate)
            return CaptureCore(kind, force);
    }

    public void Restore(RecoverySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (_gate)
        {
            ValidateKind(snapshot.Kind);
            if (!Guid.TryParseExact(snapshot.Id, "N", out _))
                throw new InvalidDataException("Invalid recovery snapshot ID.");

            var selected = ListSnapshotsCore().FirstOrDefault(candidate =>
                candidate.Kind == snapshot.Kind && string.Equals(candidate.Id, snapshot.Id, StringComparison.OrdinalIgnoreCase))
                ?? throw new FileNotFoundException("Recovery snapshot was not found.");
            var compressedPath = GetSnapshotPath(selected);
            if ((File.GetAttributes(compressedPath) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Recovery snapshots cannot be symbolic links or junctions.");

            var restoredBytes = ReadAndValidateSnapshot(selected, compressedPath);
            try
            {
                CaptureCore(selected.Kind, force: true);
                WriteCurrentFile(selected.Kind, restoredBytes);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(restoredBytes);
            }
        }
    }

    public bool TryRestoreAll(IEnumerable<RecoverySnapshot> snapshots)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        var materialized = snapshots.ToArray();
        var kinds = materialized.Select(snapshot => snapshot.Kind).ToHashSet();
        if (materialized.Length != Enum.GetValues<RecoveryDataKind>().Length ||
            kinds.Count != materialized.Length ||
            Enum.GetValues<RecoveryDataKind>().Any(kind => !kinds.Contains(kind)))
            return false;

        var success = true;
        foreach (var snapshot in materialized)
        {
            try
            {
                Restore(snapshot);
            }
            catch (Exception)
            {
                success = false;
            }
        }

        return success;
    }

    private RecoverySnapshot? CaptureCore(RecoveryDataKind kind, bool force)
    {
        ValidateKind(kind);
        var sourcePath = GetCurrentFilePath(kind);
        if (!File.Exists(sourcePath))
            return null;

        EnsureRecoveryDirectory(create: true);
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var snapshots = ListSnapshotsCore();
        var latest = snapshots.Where(snapshot => snapshot.Kind == kind)
            .MaxBy(snapshot => snapshot.CapturedUtc);
        if (!force && latest != null && now - latest.CapturedUtc < CaptureInterval)
            return null;

        var sourceInfo = new FileInfo(sourcePath);
        if (sourceInfo.Length > MaxSnapshotBytes)
            throw new InvalidDataException("Recovery source files must not exceed 32 MB.");
        if ((File.GetAttributes(sourcePath) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Recovery source files cannot be symbolic links or junctions.");

        var sourceBytes = File.ReadAllBytes(sourcePath);
        if (sourceBytes.Length > MaxSnapshotBytes)
        {
            CryptographicOperations.ZeroMemory(sourceBytes);
            throw new InvalidDataException("Recovery source files must not exceed 32 MB.");
        }
        byte[] compressedBytes;
        try
        {
            using var output = new MemoryStream();
            using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
                gzip.Write(sourceBytes);
            compressedBytes = output.ToArray();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(sourceBytes);
        }

        if (compressedBytes.Length > MaxSnapshotBytes)
        {
            CryptographicOperations.ZeroMemory(compressedBytes);
            throw new InvalidDataException("Recovery snapshots must not exceed 32 MB.");
        }

        var snapshot = new RecoverySnapshot(Guid.NewGuid().ToString("N"), kind, now, compressedBytes.Length);
        var path = GetSnapshotPath(snapshot);
        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(compressedBytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(tempPath, path);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(compressedBytes);
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }

        PruneSnapshots();
        return snapshot;
    }

    private IReadOnlyList<RecoverySnapshot> ListSnapshotsCore()
    {
        if (!Directory.Exists(_recoveryDirectory))
            return [];

        EnsureRecoveryDirectory(create: false);
        var snapshots = new List<RecoverySnapshot>();
        foreach (var path in Directory.EnumerateFiles(_recoveryDirectory, "*.json.gz", SearchOption.TopDirectoryOnly))
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 ||
                !TryParseSnapshotPath(path, out var snapshot))
                continue;
            snapshots.Add(snapshot with { CompressedSizeBytes = new FileInfo(path).Length });
        }
        return snapshots;
    }

    private void PruneSnapshots()
    {
        var snapshots = ListSnapshotsCore().OrderBy(snapshot => snapshot.CapturedUtc).ToList();
        foreach (var kind in Enum.GetValues<RecoveryDataKind>())
        {
            var categorySnapshots = snapshots.Where(snapshot => snapshot.Kind == kind).ToList();
            foreach (var old in categorySnapshots.Take(Math.Max(0, categorySnapshots.Count - MaxSnapshotsPerKind)))
            {
                File.Delete(GetSnapshotPath(old));
                snapshots.Remove(old);
            }
        }

        var totalBytes = snapshots.Sum(snapshot => snapshot.CompressedSizeBytes);
        foreach (var old in snapshots.OrderBy(snapshot => snapshot.CapturedUtc).ToArray())
        {
            if (totalBytes <= MaxSnapshotBytes)
                break;
            File.Delete(GetSnapshotPath(old));
            totalBytes -= old.CompressedSizeBytes;
        }
    }

    private byte[] ReadAndValidateSnapshot(RecoverySnapshot snapshot, string path)
    {
        var info = new FileInfo(path);
        if (info.Length > MaxSnapshotBytes)
            throw new InvalidDataException("Recovery snapshot exceeds 32 MB.");

        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        try
        {
            int read;
            while ((read = gzip.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (output.Length + read > MaxSnapshotBytes)
                    throw new InvalidDataException("Recovered data exceeds 32 MB.");
                output.Write(buffer, 0, read);
            }

            var data = output.ToArray();
            try
            {
                using var document = JsonDocument.Parse(data);
                var expectedKind = snapshot.Kind == RecoveryDataKind.Bookmarks
                    ? JsonValueKind.Array
                    : JsonValueKind.Object;
                if (document.RootElement.ValueKind != expectedKind)
                    throw new InvalidDataException("Recovery snapshot has the wrong data shape.");
                return data;
            }
            catch
            {
                CryptographicOperations.ZeroMemory(data);
                throw;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer);
            if (output.TryGetBuffer(out var segment))
                CryptographicOperations.ZeroMemory(segment.AsSpan(0, checked((int)output.Length)));
        }
    }

    private void WriteCurrentFile(RecoveryDataKind kind, byte[] data)
    {
        var path = GetCurrentFilePath(kind);
        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(data);
                stream.Flush(flushToDisk: true);
            }
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    private void EnsureRecoveryDirectory(bool create)
    {
        if (!Directory.Exists(_dataDirectory))
            throw new DirectoryNotFoundException("Browser data directory was not found.");
        if ((File.GetAttributes(_dataDirectory) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Browser data directory cannot be a symbolic link or junction.");

        if (create)
            Directory.CreateDirectory(_recoveryDirectory);
        if (File.Exists(_recoveryDirectory) || !Directory.Exists(_recoveryDirectory))
        {
            if (create)
                throw new IOException("Could not create the local recovery directory.");
            return;
        }
        if ((File.GetAttributes(_recoveryDirectory) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Recovery directory cannot be a symbolic link or junction.");
    }

    private string GetCurrentFilePath(RecoveryDataKind kind) => kind switch
    {
        RecoveryDataKind.Settings => Path.Combine(_dataDirectory, "settings.json"),
        RecoveryDataKind.Session => Path.Combine(_dataDirectory, "session.json"),
        RecoveryDataKind.Bookmarks => Path.Combine(_dataDirectory, "bookmarks.json"),
        _ => throw new InvalidDataException("Unknown recovery data category.")
    };

    private string GetSnapshotPath(RecoverySnapshot snapshot) => Path.Combine(
        _recoveryDirectory,
        $"{snapshot.Kind}-{snapshot.CapturedUtc.ToUniversalTime().ToString(TimestampFormats[0], CultureInfo.InvariantCulture)}-{snapshot.Id}.json.gz");

    private static bool TryParseSnapshotPath(string path, out RecoverySnapshot snapshot)
    {
        snapshot = null!;
        var name = Path.GetFileName(path);
        if (!name.EndsWith(".json.gz", StringComparison.OrdinalIgnoreCase))
            return false;

        var parts = name[..^8].Split('-', 3);
        if (parts.Length != 3 ||
            !Enum.TryParse(parts[0], ignoreCase: false, out RecoveryDataKind kind) || !Enum.IsDefined(kind) ||
            !DateTime.TryParseExact(parts[1], TimestampFormats, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var capturedUtc) ||
            !Guid.TryParseExact(parts[2], "N", out _))
            return false;

        snapshot = new RecoverySnapshot(parts[2], kind, DateTime.SpecifyKind(capturedUtc, DateTimeKind.Utc), 0);
        return true;
    }

    private static void ValidateKind(RecoveryDataKind kind)
    {
        if (!Enum.IsDefined(kind))
            throw new InvalidDataException("Unknown recovery data category.");
    }
}
