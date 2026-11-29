using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

[assembly: InternalsVisibleTo("SearchBrowser.Tests")]

namespace SearchBrowser.Services;

/// <summary>
/// Extracts Chrome Web Store IDs, unpacks CRX2/CRX3 archives safely, and downloads Store extensions.
/// </summary>
public static partial class ExtensionService
{
    private const int MaxCrxDownloadBytes = 100 * 1024 * 1024;
    private const long MaxSingleExtensionFileBytes = 32L * 1024 * 1024;
    private const long MaxExtractedExtensionBytes = 256L * 1024 * 1024;
    private const int MaxExtensionArchiveEntries = 10000;
    private const int MaxCrx3HeaderBytes = 256 * 1024;
    private const int MaxCrx3Proofs = 16;
    // Chromium's production Chrome Web Store publisher SPKI SHA-256. Do not accept its test key.
    // https://chromium.googlesource.com/chromium/src/+/main/components/crx_file/crx_verifier.cc
    private static readonly byte[] StorePublisherKeyHash = Convert.FromHexString(
        "61F7F2A6BFCF74CD0BC1FE2497CC9B04254C658F79F2145392867EA8366367CF");

    private static readonly HttpClient Http = new(new SocketsHttpHandler { UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(25)
    };

    public static string? ExtractChromeExtensionId(string? urlOrId)
    {
        if (string.IsNullOrWhiteSpace(urlOrId))
            return null;

        var trimmed = urlOrId.Trim();
        if (BareIdRegex().IsMatch(trimmed))
            return trimmed.ToLowerInvariant();

        var match = StoreUrlIdRegex().Match(trimmed);
        return match.Success ? match.Groups[1].Value.ToLowerInvariant() : null;
    }

    public static async Task<string> DownloadAndUnpackChromeStoreExtensionAsync(string urlOrId, string extensionsRootDir)
    {
        var extId = ExtractChromeExtensionId(urlOrId)
                    ?? throw new ArgumentException("Could not find a valid 32-character Chrome Web Store extension ID.");

        var downloadUrl =
            $"https://clients2.google.com/service/update2/crx?response=redirect&prodversion=131.0&acceptformat=crx3&x=id%3D{extId}%26uc";

        using var response = await Http.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead);
        if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
            throw new InvalidDataException("Chrome Web Store extension downloads must remain on HTTPS after redirects.");
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long contentLength && contentLength > MaxCrxDownloadBytes)
            throw new InvalidDataException("Chrome Web Store extension packages must not exceed 100 MB.");

        await using var responseStream = await response.Content.ReadAsStreamAsync();
        using var readTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var crxBytes = await ReadBoundedAsync(responseStream, MaxCrxDownloadBytes, readTimeout.Token);
        if (crxBytes.Length < 32)
            throw new InvalidDataException("Downloaded extension package was empty or invalid.");
        VerifyCrx3Signatures(crxBytes, extId, requireStorePublisherProof: true);

        // Keep installed extension files intact until the new package has been reviewed.
        var targetDir = Path.Combine(extensionsRootDir, $"{extId}_{Guid.NewGuid():N}");

        try
        {
            ExtractCrxToDirectory(crxBytes, targetDir);
            return targetDir;
        }
        catch
        {
            try
            {
                if (Directory.Exists(targetDir))
                    Directory.Delete(targetDir, recursive: true);
            }
            catch
            {
                // Preserve the extraction error if cleanup also fails.
            }
            throw;
        }
    }

    internal static void VerifyCrx3Signatures(byte[] package, string expectedExtensionId, bool requireStorePublisherProof = false) =>
        VerifyCrx3SignaturesCore(package, expectedExtensionId, requireStorePublisherProof ? StorePublisherKeyHash : null);

    // An internal key seam lets offline tests exercise publisher proof verification with generated keys.
    internal static void VerifyCrx3Signatures(byte[] package, string expectedExtensionId, byte[] requiredPublisherKeyHash)
    {
        if (requiredPublisherKeyHash.Length != 32)
            throw new ArgumentException("A publisher key hash must contain 32 bytes.", nameof(requiredPublisherKeyHash));
        VerifyCrx3SignaturesCore(package, expectedExtensionId, requiredPublisherKeyHash);
    }

    private static void VerifyCrx3SignaturesCore(byte[] package, string expectedExtensionId, byte[]? requiredPublisherKeyHash)
    {
        if (package == null || package.Length < 12 + 22 || package.Length > MaxCrxDownloadBytes ||
            !package.AsSpan(0, 4).SequenceEqual("Cr24"u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(package.AsSpan(4, 4)) != 3 ||
            expectedExtensionId == null || !BareIdRegex().IsMatch(expectedExtensionId))
            throw new InvalidDataException("Chrome Web Store packages must be signed CRX3 archives.");

        var headerLength = BinaryPrimitives.ReadUInt32LittleEndian(package.AsSpan(8, 4));
        if (headerLength == 0 || headerLength > MaxCrx3HeaderBytes || headerLength > package.Length - 12 - 22)
            throw new InvalidDataException("Invalid CRX3 header size.");
        var archiveOffset = 12 + (int)headerLength;
        if (!IsZipMagic(package, archiveOffset))
            throw new InvalidDataException("CRX3 package does not contain a ZIP archive.");

        var fields = ReadProtoBytes(package.AsSpan(12, (int)headerLength).ToArray());
        var signedHeader = GetSingleProtoBytes(fields, 10000);
        var declaredId = GetSingleProtoBytes(ReadProtoBytes(signedHeader), 1);
        if (declaredId.Length != 16 || !GetExtensionId(declaredId).Equals(expectedExtensionId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("CRX3 package identity does not match the requested extension.");

        var proofs = fields.Where(field => field.Number is 2 or 3).ToArray();
        if (proofs.Length == 0 || proofs.Length > MaxCrx3Proofs)
            throw new InvalidDataException("CRX3 package has an invalid number of signing proofs.");

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("CRX3 SignedData\0"u8);
        Span<byte> signedHeaderLength = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(signedHeaderLength, (uint)signedHeader.Length);
        hash.AppendData(signedHeaderLength);
        hash.AppendData(signedHeader);
        hash.AppendData(package.AsSpan(archiveOffset));
        var digest = hash.GetHashAndReset();
        bool foundDeveloper = false, foundPublisher = false;
        foreach (var proof in proofs)
        {
            var proofFields = ReadProtoBytes(proof.Value);
            var publicKey = GetSingleProtoBytes(proofFields, 1);
            var signature = GetSingleProtoBytes(proofFields, 2);
            if (publicKey.Length == 0 || publicKey.Length > 16 * 1024 || signature.Length == 0 || signature.Length > 16 * 1024)
                throw new InvalidDataException("Invalid CRX3 signing key or signature size.");

            bool valid;
            try
            {
                if (proof.Number == 2)
                {
                    using var rsa = RSA.Create();
                    rsa.ImportSubjectPublicKeyInfo(publicKey, out var bytesRead);
                    valid = bytesRead == publicKey.Length &&
                        rsa.VerifyHash(digest, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                }
                else
                {
                    using var ec = ECDsa.Create();
                    ec.ImportSubjectPublicKeyInfo(publicKey, out var bytesRead);
                    valid = bytesRead == publicKey.Length && ec.ExportParameters(false).Curve.Oid.Value == "1.2.840.10045.3.1.7" &&
                        ec.VerifyHash(digest, signature, DSASignatureFormat.Rfc3279DerSequence);
                }
            }
            catch (Exception ex) when (ex is CryptographicException or ArgumentException)
            {
                throw new InvalidDataException("Invalid CRX3 signing key or signature.", ex);
            }
            if (!valid)
                throw new InvalidDataException("CRX3 signature verification failed.");

            var keyHash = SHA256.HashData(publicKey);
            foundDeveloper |= CryptographicOperations.FixedTimeEquals(keyHash.AsSpan(0, 16), declaredId);
            foundPublisher |= requiredPublisherKeyHash != null && CryptographicOperations.FixedTimeEquals(keyHash, requiredPublisherKeyHash);
        }
        if (!foundDeveloper || (requiredPublisherKeyHash != null && !foundPublisher))
            throw new InvalidDataException("CRX3 package is missing the required developer or Store publisher proof.");
    }

    private static string GetExtensionId(byte[] id) =>
        string.Concat(id.SelectMany(value => new[] { (char)('a' + (value >> 4)), (char)('a' + (value & 15)) }));

    private static byte[] GetSingleProtoBytes(List<(int Number, byte[] Value)> fields, int number)
    {
        var matches = fields.Where(field => field.Number == number).Take(2).ToArray();
        if (matches.Length != 1)
            throw new InvalidDataException("CRX3 header is missing a field or contains a duplicate.");
        return matches[0].Value;
    }

    private static List<(int Number, byte[] Value)> ReadProtoBytes(byte[] data)
    {
        var fields = new List<(int Number, byte[] Value)>();
        int offset = 0, fieldCount = 0;
        while (offset < data.Length)
        {
            if (++fieldCount > 1024)
                throw new InvalidDataException("CRX3 header contains too many fields.");
            var tag = ReadProtoVarint(data, ref offset);
            if (tag > uint.MaxValue || (tag >> 3) == 0)
                throw new InvalidDataException("Invalid CRX3 protobuf field tag.");
            int count;
            switch (tag & 7)
            {
                case 0:
                    ReadProtoVarint(data, ref offset);
                    continue;
                case 1:
                    count = 8;
                    break;
                case 2:
                    var length = ReadProtoVarint(data, ref offset);
                    if (length > (ulong)(data.Length - offset))
                        throw new InvalidDataException("Truncated CRX3 protobuf field.");
                    count = (int)length;
                    fields.Add(((int)(tag >> 3), data.AsSpan(offset, count).ToArray()));
                    break;
                case 5:
                    count = 4;
                    break;
                default:
                    throw new InvalidDataException("Unsupported CRX3 protobuf wire type.");
            }
            if (count > data.Length - offset)
                throw new InvalidDataException("Truncated CRX3 protobuf field.");
            offset += count;
        }
        return fields;
    }

    private static ulong ReadProtoVarint(byte[] data, ref int offset)
    {
        ulong value = 0;
        for (int shift = 0; shift < 64; shift += 7)
        {
            if (offset >= data.Length)
                break;
            byte current = data[offset++];
            if (shift == 63 && current > 1)
                break;
            value |= (ulong)(current & 127) << shift;
            if ((current & 128) == 0)
                return value;
        }
        throw new InvalidDataException("Invalid CRX3 protobuf integer.");
    }

    public static ExtensionPermissionReview ReadPermissionReview(string extensionDirectory)
    {
        var path = Path.Combine(extensionDirectory, "manifest.json");
        if (new FileInfo(path).Length > 1024 * 1024)
            throw new InvalidDataException("Extension manifest is too large to review.");

        using var manifest = JsonDocument.Parse(File.ReadAllText(path));
        var root = manifest.RootElement;
        var permissions = ReadStringArray(root, "permissions");
        var optionalPermissions = ReadStringArray(root, "optional_permissions");
        var siteAccess = ReadStringArray(root, "host_permissions");
        var optionalSiteAccess = ReadStringArray(root, "optional_host_permissions");

        // Manifest V2 includes host patterns in permissions.
        siteAccess.AddRange(permissions.Where(IsHostPattern));
        permissions.RemoveAll(IsHostPattern);
        optionalSiteAccess.AddRange(optionalPermissions.Where(IsHostPattern));
        optionalPermissions.RemoveAll(IsHostPattern);
        if (root.TryGetProperty("content_scripts", out var scripts) && scripts.ValueKind == JsonValueKind.Array)
        {
            foreach (var script in scripts.EnumerateArray())
                siteAccess.AddRange(ReadStringArray(script, "matches"));
        }

        return new ExtensionPermissionReview(
            permissions.Distinct(StringComparer.Ordinal).Order().ToArray(),
            siteAccess.Distinct(StringComparer.Ordinal).Order().ToArray(),
            optionalPermissions.Distinct(StringComparer.Ordinal).Order().ToArray(),
            optionalSiteAccess.Distinct(StringComparer.Ordinal).Order().ToArray());
    }

    public static void RememberInstalledSource(string extensionsRootDir, string spaceId, string extensionId, string sourceDirectory)
    {
        if (!BareIdRegex().IsMatch(extensionId))
            return;
        var reviewDirectory = Path.Combine(extensionsRootDir, "_review");
        Directory.CreateDirectory(reviewDirectory);
        File.WriteAllText(Path.Combine(reviewDirectory, GetReviewFileName(spaceId, extensionId)), Path.GetFullPath(sourceDirectory));
    }

    public static ExtensionPermissionReview? TryReadInstalledPermissionReview(string extensionsRootDir, string spaceId, string extensionId)
    {
        if (!BareIdRegex().IsMatch(extensionId))
            return null;
        try
        {
            var sourcePath = Path.Combine(extensionsRootDir, "_review", GetReviewFileName(spaceId, extensionId));
            var directory = File.Exists(sourcePath)
                ? File.ReadAllText(sourcePath).Trim()
                : Path.Combine(extensionsRootDir, extensionId);
            return ReadPermissionReview(directory);
        }
        catch
        {
            return null;
        }
    }

    private static string GetReviewFileName(string spaceId, string extensionId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{spaceId}:{extensionId}"))) + ".txt";

    private static List<string> ReadStringArray(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty(property, out var values) || values.ValueKind != JsonValueKind.Array)
            return [];
        return values.EnumerateArray()
            .Where(value => value.ValueKind == JsonValueKind.String)
            .Select(value => value.GetString() ?? string.Empty)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToList();
    }

    private static bool IsHostPattern(string value) => value == "<all_urls>" || value.Contains("://", StringComparison.Ordinal);

    public static void ExtractCrxToDirectory(byte[] crxBytes, string destinationDir)
    {
        if (crxBytes == null || crxBytes.Length < 22)
            throw new InvalidDataException("CRX archive is too small.");
        if (crxBytes.Length > MaxCrxDownloadBytes)
            throw new InvalidDataException("Chrome Web Store extension packages must not exceed 100 MB.");

        int zipOffset = FindZipPayloadOffset(crxBytes);
        if (zipOffset < 0 || zipOffset >= crxBytes.Length - 22)
            throw new InvalidDataException("Could not locate ZIP payload inside CRX archive.");

        Directory.CreateDirectory(destinationDir);
        var fullDestRoot = Path.GetFullPath(destinationDir);
        var rootWithSlash = fullDestRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullDestRoot
            : fullDestRoot + Path.DirectorySeparatorChar;

        using var ms = new MemoryStream(crxBytes, zipOffset, crxBytes.Length - zipOffset, writable: false);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);

        if (zip.Entries.Count > MaxExtensionArchiveEntries)
            throw new InvalidDataException("Extension archive contains too many files.");

        long extractedBytes = 0;
        foreach (var entry in zip.Entries)
        {
            var relPath = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            var fullEntryPath = Path.GetFullPath(Path.Combine(fullDestRoot, relPath));

            if (!fullEntryPath.StartsWith(rootWithSlash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Unsafe archive path detected: {entry.FullName}");

            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(fullEntryPath);
                continue;
            }

            if (entry.Length > MaxSingleExtensionFileBytes ||
                entry.Length > MaxExtractedExtensionBytes - extractedBytes)
                throw new InvalidDataException("Unpacked extension is larger than the allowed size.");

            Directory.CreateDirectory(Path.GetDirectoryName(fullEntryPath)!);
            using var entryStream = entry.Open();
            using var outStream = new FileStream(fullEntryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            CopyEntryBounded(entryStream, outStream, ref extractedBytes);
        }

        if (!File.Exists(Path.Combine(fullDestRoot, "manifest.json")))
            throw new InvalidDataException("Unpacked extension does not contain manifest.json.");
    }

    private static Task<byte[]> ReadBoundedAsync(Stream stream, int maxBytes, CancellationToken cancellationToken)
        => BoundedStreamReader.ReadBytesOrThrowAsync(
            stream,
            maxBytes,
            "Chrome Web Store extension packages must not exceed 100 MB.",
            cancellationToken);

    private static void CopyEntryBounded(Stream input, Stream output, ref long extractedBytes)
    {
        var buffer = new byte[81920];
        long entryBytes = 0;
        int count;
        while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            entryBytes += count;
            extractedBytes += count;
            if (entryBytes > MaxSingleExtensionFileBytes || extractedBytes > MaxExtractedExtensionBytes)
                throw new InvalidDataException("Unpacked extension is larger than the allowed size.");
            output.Write(buffer, 0, count);
        }
    }

    private static int FindZipPayloadOffset(byte[] data)
    {
        // Standard CRX2 / CRX3 header ("Cr24")
        if (data.Length >= 16 &&
            data[0] == (byte)'C' &&
            data[1] == (byte)'r' &&
            data[2] == (byte)'2' &&
            data[3] == (byte)'4')
        {
            uint version = BitConverter.ToUInt32(data, 4);
            if (version == 3)
            {
                uint headerLen = BitConverter.ToUInt32(data, 8);
                long offset = 12L + headerLen;
                if (offset > 12 && offset < data.Length - 4 && IsZipMagic(data, (int)offset))
                    return (int)offset;
            }
            else if (version == 2)
            {
                uint pubLen = BitConverter.ToUInt32(data, 8);
                uint sigLen = BitConverter.ToUInt32(data, 12);
                long offset = 16L + pubLen + sigLen;
                if (offset > 16 && offset < data.Length - 4 && IsZipMagic(data, (int)offset))
                    return (int)offset;
            }
        }

        // Plain ZIP fallback or custom header: scan for PK\x03\x04
        for (int i = 0; i <= data.Length - 4; i++)
        {
            if (IsZipMagic(data, i))
                return i;
        }

        return -1;
    }

    private static bool IsZipMagic(byte[] data, int offset) =>
        data[offset] == 0x50 && data[offset + 1] == 0x4B && data[offset + 2] == 0x03 && data[offset + 3] == 0x04;

    [GeneratedRegex(@"^[a-pA-P]{32}$", RegexOptions.Compiled)]
    private static partial Regex BareIdRegex();

    [GeneratedRegex(@"(?:chromewebstore\.google\.com|chrome\.google\.com/webstore)/detail/(?:[^/]+/)?([a-pA-P]{32})", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex StoreUrlIdRegex();
}

public sealed record ExtensionPermissionReview(
    string[] Permissions,
    string[] SiteAccess,
    string[] OptionalPermissions,
    string[] OptionalSiteAccess)
{
    public bool HasBroadAccess => SiteAccess.Concat(OptionalSiteAccess).Any(pattern =>
        pattern == "<all_urls>" ||
        pattern.StartsWith("*://*", StringComparison.Ordinal) ||
        pattern.StartsWith("http://*", StringComparison.Ordinal) ||
        pattern.StartsWith("https://*", StringComparison.Ordinal)) ||
        Permissions.Concat(OptionalPermissions).Any(permission => permission is "debugger" or "nativeMessaging" or "proxy" or "management");

    public string Summary => HasBroadAccess
        ? "Broad site or browser access declared. Review before enabling."
        : $"{Permissions.Length} declared permissions; {SiteAccess.Length} site access patterns.";

    public string Description =>
        $"Permissions: {Format(Permissions)}\n\n" +
        $"Site access (including content scripts): {Format(SiteAccess)}\n\n" +
        $"Optional permissions (may be requested later): {Format(OptionalPermissions)}\n\n" +
        $"Optional site access: {Format(OptionalSiteAccess)}\n\n" +
        (HasBroadAccess ? "Warning: this extension declares broad site or browser access. It may read or change sensitive page data.\n\n" : string.Empty) +
        "These are manifest declarations, not a safety review. Only install or enable extensions you trust.";

    private static string Format(string[] values) => values.Length == 0 ? "None declared" : string.Join(", ", values);
}
