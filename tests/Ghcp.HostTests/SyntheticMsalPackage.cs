using System.Buffers.Binary;
using System.IO.Compression;
using Ghcp.Platform.Windows;

namespace Ghcp.HostTests;

internal static class SyntheticMsalPackage
{
    internal static byte[] DefaultImage() => Enumerable.Repeat((byte)0x4D, 96).ToArray();

    internal static (byte[] Package, MsalRuntimePins.Entry Pin, string PackageSha256) Create(
        byte[]? image = null,
        string rid = "win-x64",
        params (string Name, byte[] Bytes)[] extraEntries)
    {
        byte[] bytes = image ?? DefaultImage();
        string file = rid == "win-arm64" ? "msalruntime_arm64.dll" : "msalruntime.dll";
        string zipPath = $"runtimes/{rid}/native/{file}";
        var entries = new List<(string Name, byte[] Bytes)> { (zipPath, bytes) };
        entries.AddRange(extraEntries);
        byte[] package = Zip(entries.ToArray());
        var pin = new MsalRuntimePins.Entry(
            rid, zipPath, bytes.Length,
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)), "", "");
        return (package, pin, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(package)));
    }

    internal static byte[] Zip(params (string Name, byte[] Bytes)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, byte[] bytes) in entries)
            {
                using Stream entry = archive.CreateEntry(name).Open();
                entry.Write(bytes);
            }
        }

        return stream.ToArray();
    }

    internal static byte[] WithDeclaredUncompressedLength(byte[] package, int declaredLength)
    {
        byte[] copy = package.ToArray();
        Span<byte> tail = copy.AsSpan(copy.Length - 22);
        int centralDirectory = BinaryPrimitives.ReadInt32LittleEndian(tail[16..]);
        BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(centralDirectory + 24), declaredLength);
        return copy;
    }
}
