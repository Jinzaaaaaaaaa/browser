using System.IO;

namespace SearchBrowser.Services;

/// <summary>
/// Shared bounded stream readers to enforce size caps across HTTP and asset downloads.
/// </summary>
public static class BoundedStreamReader
{
    public static byte[]? TryReadBytes(Stream stream, int maxBytes, bool rejectEmpty = false)
    {
        using var bytes = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (bytes.Length + count > maxBytes)
                return null;
            bytes.Write(buffer, 0, count);
        }

        return rejectEmpty && bytes.Length == 0 ? null : bytes.ToArray();
    }

    public static async Task<byte[]?> TryReadBytesAsync(
        Stream stream,
        int maxBytes,
        CancellationToken ct = default,
        bool rejectEmpty = false)
    {
        using var bytes = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(buffer.AsMemory(), ct)) > 0)
        {
            if (bytes.Length + count > maxBytes)
                return null;
            bytes.Write(buffer, 0, count);
        }

        return rejectEmpty && bytes.Length == 0 ? null : bytes.ToArray();
    }

    public static async Task<byte[]> ReadBytesOrThrowAsync(
        Stream stream,
        int maxBytes,
        string overflowMessage,
        CancellationToken ct = default)
    {
        using var bytes = new MemoryStream();
        var buffer = new byte[81920];
        int count;
        while ((count = await stream.ReadAsync(buffer.AsMemory(), ct)) > 0)
        {
            if (bytes.Length + count > maxBytes)
                throw new InvalidDataException(overflowMessage);
            bytes.Write(buffer, 0, count);
        }

        return bytes.ToArray();
    }
}
