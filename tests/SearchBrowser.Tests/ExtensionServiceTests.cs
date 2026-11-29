using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using SearchBrowser.Services;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class ExtensionServiceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VerifyCrx3Signatures_ValidDeveloperProofMatchesRequestedId(bool useEcdsa)
    {
        var (package, extensionId) = CreateSignedCrx3(useEcdsa);

        ExtensionService.VerifyCrx3Signatures(package, extensionId);
    }

    [Fact]
    public void VerifyCrx3Signatures_RejectsTamperedArchive()
    {
        var (package, extensionId) = CreateSignedCrx3();
        package[^1] ^= 1;

        Assert.Throws<InvalidDataException>(() => ExtensionService.VerifyCrx3Signatures(package, extensionId));
    }

    [Fact]
    public void VerifyCrx3Signatures_RejectsDifferentRequestedId()
    {
        var (package, extensionId) = CreateSignedCrx3();
        var differentId = (extensionId[0] == 'a' ? "b" : "a") + extensionId[1..];

        Assert.Throws<InvalidDataException>(() => ExtensionService.VerifyCrx3Signatures(package, differentId));
    }

    [Fact]
    public void VerifyCrx3Signatures_RejectsSignedIdentityUnrelatedToDeveloperKey()
    {
        var (package, extensionId) = CreateSignedCrx3(declareDifferentId: true);

        Assert.Throws<InvalidDataException>(() => ExtensionService.VerifyCrx3Signatures(package, extensionId));
    }

    [Fact]
    public void VerifyCrx3Signatures_RejectsMissingStorePublisherProofWhenRequired()
    {
        var (package, extensionId) = CreateSignedCrx3();

        Assert.Throws<InvalidDataException>(() => ExtensionService.VerifyCrx3Signatures(package, extensionId, requireStorePublisherProof: true));
    }

    [Fact]
    public void VerifyCrx3Signatures_RequiresValidProofForPinnedPublisherKey()
    {
        using var publisher = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var (package, extensionId) = CreateSignedCrx3(publisher: publisher);
        var publisherHash = SHA256.HashData(publisher.ExportSubjectPublicKeyInfo());

        ExtensionService.VerifyCrx3Signatures(package, extensionId, publisherHash);
        Assert.Throws<InvalidDataException>(() => ExtensionService.VerifyCrx3Signatures(package, extensionId, new byte[32]));

        package[^1] ^= 1;
        Assert.Throws<InvalidDataException>(() => ExtensionService.VerifyCrx3Signatures(package, extensionId, publisherHash));
    }

    [Fact]
    public void VerifyCrx3Signatures_AcceptsLegacyRsaDeveloperKeyWithPublisherProof()
    {
        using var publisher = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var (package, extensionId) = CreateSignedCrx3(publisher: publisher, rsaKeySize: 1024);

        ExtensionService.VerifyCrx3Signatures(package, extensionId, SHA256.HashData(publisher.ExportSubjectPublicKeyInfo()));
    }

    [Fact]
    public void VerifyCrx3Signatures_RejectsMissingOrMalformedHeader()
    {
        var (package, extensionId) = CreateSignedCrx3();
        var unsignedZip = package.AsSpan((int)BitConverter.ToUInt32(package, 8) + 12).ToArray();
        Assert.Throws<InvalidDataException>(() => ExtensionService.VerifyCrx3Signatures(unsignedZip, extensionId));

        BitConverter.GetBytes(uint.MaxValue).CopyTo(package, 8);
        Assert.Throws<InvalidDataException>(() => ExtensionService.VerifyCrx3Signatures(package, extensionId));

        var malformed = "Cr24"u8.ToArray().Concat(BitConverter.GetBytes(3u))
            .Concat(BitConverter.GetBytes(1u)).Concat(new byte[] { 0x80 })
            .Concat(new byte[] { 0x50, 0x4b, 0x03, 0x04 }).Concat(new byte[18]).ToArray();
        Assert.Throws<InvalidDataException>(() => ExtensionService.VerifyCrx3Signatures(malformed, extensionId));
    }

    [Theory]
    [InlineData("cjpalhdlnbpafiamejdnhcphjbkeiagm", "cjpalhdlnbpafiamejdnhcphjbkeiagm")]
    [InlineData("https://chromewebstore.google.com/detail/ublock-origin/cjpalhdlnbpafiamejdnhcphjbkeiagm", "cjpalhdlnbpafiamejdnhcphjbkeiagm")]
    [InlineData("https://chrome.google.com/webstore/detail/dark-reader/eimadpbcbfnmbkopoojfekhnkhdbieeh?hl=en", "eimadpbcbfnmbkopoojfekhnkhdbieeh")]
    [InlineData("https://example.com/not-an-extension", null)]
    public void ExtractChromeExtensionId_ParsesUrlsAndIds(string input, string? expected)
    {
        Assert.Equal(expected, ExtensionService.ExtractChromeExtensionId(input));
    }

    [Fact]
    public void ExtractCrxToDirectory_ParsesCrx3HeaderAndExtractsManifest()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ExtTest_{Guid.NewGuid():N}");
        try
        {
            byte[] zipBytes;
            using (var zipMs = new MemoryStream())
            {
                using (var archive = new ZipArchive(zipMs, ZipArchiveMode.Create, leaveOpen: true))
                {
                    var entry = archive.CreateEntry("manifest.json");
                    using var sw = new StreamWriter(entry.Open(), Encoding.UTF8);
                    sw.Write("{\"manifest_version\":3,\"name\":\"Test Ext\",\"version\":\"1.0\"}");
                }
                zipBytes = zipMs.ToArray();
            }

            // Build CRX3 header: "Cr24" + version=3 + headerLen=4 + 4 dummy header bytes + zip
            byte[] crxBytes;
            using (var crxMs = new MemoryStream())
            {
                using var bw = new BinaryWriter(crxMs);
                bw.Write(Encoding.ASCII.GetBytes("Cr24"));
                bw.Write((uint)3);
                bw.Write((uint)4);
                bw.Write(new byte[] { 1, 2, 3, 4 });
                bw.Write(zipBytes);
                crxBytes = crxMs.ToArray();
            }

            ExtensionService.ExtractCrxToDirectory(crxBytes, tempDir);
            Assert.True(File.Exists(Path.Combine(tempDir, "manifest.json")));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ExtractCrxToDirectory_RejectsZipSlipTraversal()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ExtSlip_{Guid.NewGuid():N}");
        try
        {
            byte[] zipBytes;
            using (var zipMs = new MemoryStream())
            {
                using (var archive = new ZipArchive(zipMs, ZipArchiveMode.Create, leaveOpen: true))
                {
                    var entry = archive.CreateEntry("../evil.txt");
                    using var sw = new StreamWriter(entry.Open(), Encoding.UTF8);
                    sw.Write("pwn");
                }
                zipBytes = zipMs.ToArray();
            }

            Assert.Throws<InvalidDataException>(() => ExtensionService.ExtractCrxToDirectory(zipBytes, tempDir));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    private static (byte[] Package, string ExtensionId) CreateSignedCrx3(bool useEcdsa = false, ECDsa? publisher = null, bool declareDifferentId = false, int rsaKeySize = 2048)
    {
        using var rsa = RSA.Create(rsaKeySize);
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var key = useEcdsa ? ec.ExportSubjectPublicKeyInfo() : rsa.ExportSubjectPublicKeyInfo();
        var idBytes = SHA256.HashData(key)[..16];
        if (declareDifferentId)
            idBytes[0] ^= 1;
        var id = string.Concat(idBytes.SelectMany(value => new[] { (char)('a' + (value >> 4)), (char)('a' + (value & 15)) }));
        var signedHeader = ProtoBytes(1, idBytes);
        byte[] archive;
        using (var stream = new MemoryStream())
        {
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                using var writer = new StreamWriter(zip.CreateEntry("manifest.json").Open());
                writer.Write("{\"manifest_version\":3,\"name\":\"Signed test\",\"version\":\"1.0\"}");
            }
            archive = stream.ToArray();
        }
        var signedBytes = "CRX3 SignedData\0"u8.ToArray().Concat(BitConverter.GetBytes((uint)signedHeader.Length))
            .Concat(signedHeader).Concat(archive).ToArray();
        var signature = useEcdsa
            ? ec.SignData(signedBytes, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)
            : rsa.SignData(signedBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var proof = ProtoBytes(1, key).Concat(ProtoBytes(2, signature)).ToArray();
        var header = ProtoBytes(useEcdsa ? 3u : 2u, proof).Concat(ProtoBytes(10000, signedHeader)).ToArray();
        if (publisher != null)
        {
            var publisherProof = ProtoBytes(1, publisher.ExportSubjectPublicKeyInfo()).Concat(ProtoBytes(2,
                publisher.SignData(signedBytes, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))).ToArray();
            header = header.Concat(ProtoBytes(3, publisherProof)).ToArray();
        }
        var package = "Cr24"u8.ToArray().Concat(BitConverter.GetBytes(3u))
            .Concat(BitConverter.GetBytes((uint)header.Length)).Concat(header).Concat(archive).ToArray();
        return (package, id);
    }

    private static byte[] ProtoBytes(uint field, byte[] value)
    {
        using var stream = new MemoryStream();
        WriteVarint(stream, (field << 3) | 2);
        WriteVarint(stream, (uint)value.Length);
        stream.Write(value);
        return stream.ToArray();
    }

    private static void WriteVarint(Stream stream, uint value)
    {
        while (value >= 128)
        {
            stream.WriteByte((byte)((value & 127) | 128));
            value >>= 7;
        }
        stream.WriteByte((byte)value);
    }
}
