using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Ghcp.Platform.Windows;

internal static class MsalRuntimePackage
{
    internal static async Task<byte[]> ReadImageAsync(
        Stream package, MsalRuntimePins.Entry pin, CancellationToken cancellationToken)
    {
        if (!package.CanSeek || package.Length > 64 * 1024 * 1024)
        {
            throw new InvalidDataException("Expected a bounded, seekable native package.");
        }

        using var zip = new ZipArchive(package, ZipArchiveMode.Read, leaveOpen: true);
        ZipArchiveEntry? selected = null;
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            if (entry.FullName == pin.ZipPath)
            {
                if (selected is not null)
                {
                    throw new InvalidDataException("Duplicate pinned native entry.");
                }

                selected = entry;
            }
        }

        if (selected is null || selected.Length != pin.Length)
        {
            throw new InvalidDataException("Declared native entry length mismatch.");
        }

        using Stream input = OpenUncappedEntry(package, selected);
        // The extra byte distinguishes an exact-length image from a forged length in the central directory.
        var bytes = new byte[checked(pin.Length + 1)];
        int count = await input.ReadAtLeastAsync(bytes, bytes.Length, false, cancellationToken);
        if (count != pin.Length)
        {
            throw new InvalidDataException("Inflated native entry length mismatch.");
        }

        if (!Convert.ToHexStringLower(SHA256.HashData(bytes.AsSpan(0, count))).Equals(pin.FileSha256, StringComparison.Ordinal))
        {
            throw new InvalidDataException("Native image pin mismatch.");
        }

        return bytes.AsSpan(0, count).ToArray();
    }

    private static Stream OpenUncappedEntry(Stream package, ZipArchiveEntry entry)
    {
        // ZipArchiveEntry.Open caps .NET 11's inflater at the declared length. Find the
        // pinned ZIP32 entry's compressed range and give the inflater our own output bound.
        Span<byte> end = stackalloc byte[22];
        package.Position = Math.Max(0, package.Length - end.Length);
        package.ReadExactly(end);
        if (Read32(end) != 0x06054B50 || Read32(end[4..]) != 0 || Read16(end[20..]) != 0 ||
            Read16(end[8..]) != Read16(end[10..]))
        {
            throw new InvalidDataException("Expected a single-disk ZIP32 package without a comment.");
        }

        long centralStart = Read32(end[16..]);
        long centralEnd = centralStart + Read32(end[12..]);
        if (centralEnd != package.Length - end.Length)
        {
            throw new InvalidDataException("Invalid ZIP central directory.");
        }

        byte[] name = Encoding.UTF8.GetBytes(entry.FullName);
        Span<byte> header = stackalloc byte[46];
        Span<byte> candidate = stackalloc byte[name.Length];
        long next = centralStart;
        for (int i = 0; i < Read16(end[10..]); i++)
        {
            if (next + header.Length > centralEnd)
            {
                break;
            }

            package.Position = next;
            package.ReadExactly(header);
            int nameLength = Read16(header[28..]);
            next = package.Position + nameLength + Read16(header[30..]) + Read16(header[32..]);
            if (Read32(header) != 0x02014B50 || next > centralEnd)
            {
                break;
            }

            if (nameLength != name.Length)
            {
                continue;
            }

            package.ReadExactly(candidate);
            if (!candidate.SequenceEqual(name))
            {
                continue;
            }

            long localOffset = Read32(header[42..]);
            long compressed = Read32(header[20..]);
            int method = Read16(header[10..]);
            int flags = Read16(header[8..]);
            if (localOffset + 30 > centralStart || compressed != entry.CompressedLength ||
                compressed > centralStart || method is not (0 or 8) || (flags & 1) != 0)
            {
                break;
            }

            Span<byte> local = stackalloc byte[30];
            package.Position = localOffset;
            package.ReadExactly(local);
            long start = package.Position + Read16(local[26..]) + Read16(local[28..]);
            if (Read32(local) != 0x04034B50 || Read16(local[6..]) != flags || Read16(local[8..]) != method ||
                Read16(local[26..]) != name.Length || start + compressed > centralStart)
            {
                break;
            }

            package.ReadExactly(candidate);
            if (!candidate.SequenceEqual(name))
            {
                break;
            }

            package.Position = start;
            byte[] raw = new byte[(int)compressed];
            package.ReadExactly(raw);
            var range = new MemoryStream(raw, writable: false);
            return method == 8 ? new DeflateStream(range, CompressionMode.Decompress) : range;
        }

        throw new InvalidDataException("Invalid compressed range for the pinned native entry.");
    }

    private static ushort Read16(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt16LittleEndian(bytes);

    private static uint Read32(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32LittleEndian(bytes);
}
