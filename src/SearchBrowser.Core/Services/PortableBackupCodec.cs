using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SearchBrowser.Models;

namespace SearchBrowser.Services;

/// <summary>
/// Encodes portable Search Browser bundles with passphrase-derived AES-GCM encryption.
/// </summary>
public static class PortableBackupCodec
{
    private static readonly byte[] Header = "SEARCHBACKUP\0\x02"u8.ToArray();
    private static readonly byte[] BackupMagic = "SEARCHBACKUP\0"u8.ToArray();
    private const int KdfIterations = 600_000;
    private const int KeyLength = 32;
    private const int SaltLength = 16;
    private const int NonceLength = 12;
    private const int TagLength = 16;
    private const int MinPassphraseLength = 12;
    private const int MaxPassphraseLength = 1024;
    private const int MaxEnvelopeBytes = 32 * 1024 * 1024;
    private static readonly int AssociatedDataLength = Header.Length + sizeof(int) + SaltLength + NonceLength;
    private static readonly int EnvelopeOverhead = AssociatedDataLength + TagLength;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static byte[] Encode(SearchBackupBundle bundle, string passphrase)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        ValidateBundle(bundle);
        ValidatePassphrase(passphrase);

        var plaintext = JsonSerializer.SerializeToUtf8Bytes(bundle, JsonOptions);
        byte[]? key = null;
        try
        {
            if (plaintext.Length + EnvelopeOverhead > MaxEnvelopeBytes)
                throw new InvalidDataException("Backup files must not exceed 32 MB.");

            var salt = RandomNumberGenerator.GetBytes(SaltLength);
            var nonce = RandomNumberGenerator.GetBytes(NonceLength);
            key = Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, KdfIterations, HashAlgorithmName.SHA256, KeyLength);

            var envelope = new byte[plaintext.Length + EnvelopeOverhead];
            Header.CopyTo(envelope, 0);
            BinaryPrimitives.WriteInt32LittleEndian(envelope.AsSpan(Header.Length, sizeof(int)), KdfIterations);
            salt.CopyTo(envelope, Header.Length + sizeof(int));
            nonce.CopyTo(envelope, Header.Length + sizeof(int) + SaltLength);

            var ciphertextOffset = AssociatedDataLength;
            var ciphertext = envelope.AsSpan(ciphertextOffset, plaintext.Length);
            var tag = envelope.AsSpan(ciphertextOffset + plaintext.Length, TagLength);
            using var aes = new AesGcm(key, TagLength);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, envelope.AsSpan(0, AssociatedDataLength));
            return envelope;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
            if (key != null)
                CryptographicOperations.ZeroMemory(key);
        }
    }

    public static bool HasBackupMagic(ReadOnlySpan<byte> data) => data.StartsWith(BackupMagic);

    public static bool IsPortableEnvelope(ReadOnlySpan<byte> data) => data.StartsWith(Header);

    public static SearchBackupBundle Decode(ReadOnlySpan<byte> envelope, string passphrase)
    {
        ValidatePassphrase(passphrase);
        if (envelope.Length < EnvelopeOverhead || envelope.Length > MaxEnvelopeBytes)
            throw new InvalidDataException("The backup file is invalid or exceeds 32 MB.");
        if (!envelope[..Header.Length].SequenceEqual(Header))
            throw new InvalidDataException("Unsupported Search Browser backup format.");

        var iterations = BinaryPrimitives.ReadInt32LittleEndian(envelope.Slice(Header.Length, sizeof(int)));
        if (iterations != KdfIterations)
            throw new InvalidDataException("Unsupported backup key derivation parameters.");

        var saltOffset = Header.Length + sizeof(int);
        var salt = envelope.Slice(saltOffset, SaltLength);
        var nonceOffset = saltOffset + SaltLength;
        var nonce = envelope.Slice(nonceOffset, NonceLength);
        var ciphertext = envelope[AssociatedDataLength..^TagLength];
        var tag = envelope[^TagLength..];

        byte[]? key = null;
        var plaintext = new byte[ciphertext.Length];
        try
        {
            key = Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, iterations, HashAlgorithmName.SHA256, KeyLength);
            using (var aes = new AesGcm(key, TagLength))
            {
                aes.Decrypt(nonce, ciphertext, tag, plaintext, envelope[..AssociatedDataLength]);
            }

            SearchBackupBundle bundle;
            try
            {
                bundle = JsonSerializer.Deserialize<SearchBackupBundle>(plaintext, JsonOptions)
                         ?? throw new InvalidDataException("The backup payload is empty.");
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException("The backup payload is invalid.", ex);
            }

            ValidateBundle(bundle);
            return bundle;
        }
        catch (CryptographicException ex)
        {
            throw new InvalidDataException("The passphrase is incorrect or the backup is damaged.", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
            if (key != null)
                CryptographicOperations.ZeroMemory(key);
        }
    }

    public static string GetFingerprint(SearchBackupBundle bundle)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        ValidateBundle(bundle);

        var element = JsonSerializer.SerializeToElement(bundle, JsonOptions);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteCanonicalValue(element, writer, isRoot: true);
        }

        var canonicalBytes = buffer.WrittenMemory.ToArray();
        try
        {
            return Convert.ToHexString(SHA256.HashData(canonicalBytes)).ToLowerInvariant();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(canonicalBytes);
        }
    }

    private static void WriteCanonicalValue(JsonElement element, Utf8JsonWriter writer, bool isRoot = false)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject()
                             .Where(property => !isRoot ||
                                                (property.Name != nameof(SearchBackupBundle.ExportedUtc) &&
                                                 property.Name != nameof(SearchBackupBundle.AppVersion)))
                             .OrderBy(property => property.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    WriteCanonicalValue(property.Value, writer);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                    WriteCanonicalValue(item, writer);
                writer.WriteEndArray();
                break;
            default:
                element.WriteTo(writer);
                break;
        }
    }

    private static void ValidateBundle(SearchBackupBundle bundle)
    {
        if (bundle.SchemaVersion != 2)
            throw new InvalidDataException("Unsupported backup payload schema version.");
        if (bundle.Settings == null || bundle.Spaces == null || bundle.Bookmarks == null)
            throw new InvalidDataException("The backup payload is missing settings, Spaces, or bookmarks.");
        if (bundle.Spaces.Count > 256 || bundle.Spaces.Any(space => space == null))
            throw new InvalidDataException("The backup contains too many or invalid Spaces.");
        if (bundle.Bookmarks.Count > 100_000)
            throw new InvalidDataException("The backup contains too many bookmarks.");

        var bookmarkIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var bookmark in bundle.Bookmarks)
        {
            if (bookmark == null || string.IsNullOrWhiteSpace(bookmark.Id) || bookmark.Id.Length > 128 ||
                !bookmarkIds.Add(bookmark.Id) || bookmark.Title == null || bookmark.Title.Length > 4096 ||
                bookmark.Folder == null || bookmark.Folder.Length > 512 ||
                string.IsNullOrWhiteSpace(bookmark.Url) || bookmark.Url.Length > 8192 ||
                !UrlPrivacyService.IsSafeTopLevelNavigationUrl(bookmark.Url))
                throw new InvalidDataException("The backup contains invalid bookmarks.");
        }
    }

    private static void ValidatePassphrase(string passphrase)
    {
        ArgumentNullException.ThrowIfNull(passphrase);
        if (passphrase.Length is < MinPassphraseLength or > MaxPassphraseLength)
            throw new InvalidDataException("Passphrases must contain between 12 and 1024 characters.");
    }

    internal static void ValidateBackupSpaces(SearchBackupBundle bundle)
    {
        if (bundle.Settings == null || bundle.Spaces == null || bundle.Spaces.Count > 256 || bundle.Spaces.Any(s => s == null))
            throw new InvalidDataException("Invalid backup settings or Spaces.");

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tabIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var space in bundle.Spaces)
        {
            StorageService.NormalizeSpaceIdentity(space, ids, folders);

            if (space.Tabs == null || space.Folders == null || space.Tabs.Count > 10000 ||
                space.Tabs.Any(t => t == null || string.IsNullOrWhiteSpace(t.Id)) ||
                space.Folders.Any(f => f == null || string.IsNullOrWhiteSpace(f.Id)))
                throw new InvalidDataException("Invalid backup tabs or folders.");

            if (space.Tabs.Any(t => !tabIds.Add(t.Id)) ||
                space.Folders.Select(f => f.Id).Distinct(StringComparer.Ordinal).Count() != space.Folders.Count)
                throw new InvalidDataException("Backup tabs must have unique IDs across Spaces, and folders within each Space.");

            foreach (var tab in space.Tabs)
            {
                if (!UrlPrivacyService.IsSafeTopLevelNavigationUrl(tab.Url))
                    tab.Url = "search://newtab";
            }

            space.SplitTabIds ??= [];
            space.RefreshViews();
        }

        if (string.IsNullOrWhiteSpace(bundle.ActiveSpaceId) || !ids.Contains(bundle.ActiveSpaceId))
            bundle.ActiveSpaceId = bundle.Spaces.FirstOrDefault()?.Id;
    }

    internal static void ValidateBackupBookmarks(SearchBackupBundle bundle)
    {
        if (bundle.Bookmarks == null)
            return;
        if (bundle.Bookmarks.Count > 100_000)
            throw new InvalidDataException("Backup contains too many bookmarks.");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (var index = bundle.Bookmarks.Count - 1; index >= 0; index--)
        {
            var bookmark = bundle.Bookmarks[index];
            if (bookmark == null || !UrlPrivacyService.IsSafeTopLevelNavigationUrl(bookmark.Url))
            {
                bundle.Bookmarks.RemoveAt(index);
                continue;
            }

            if (string.IsNullOrWhiteSpace(bookmark.Id) || bookmark.Id.Length > 128 || !ids.Add(bookmark.Id))
            {
                do
                {
                    bookmark.Id = Guid.NewGuid().ToString("N")[..12];
                }
                while (!ids.Add(bookmark.Id));
            }

            bookmark.Title ??= string.Empty;
            if (string.IsNullOrWhiteSpace(bookmark.Folder))
                bookmark.Folder = "Bookmarks Bar";
        }
    }
}
