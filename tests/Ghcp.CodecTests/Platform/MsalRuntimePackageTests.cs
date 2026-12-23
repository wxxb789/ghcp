using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Ghcp.Platform.Windows;
using TUnit.Core.Enums;

namespace Ghcp.CodecTests.Platform;

public sealed class MsalRuntimePackageTests
{
    [Test, Timeout(10_000)]
    public async Task ManifestMatchesSourcePinsAndFeedUrls(CancellationToken ct)
    {
        string path = Path.Combine(FindRoot(), ".harness", "msal-pins.json");
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(path, ct));
        JsonElement manifest = document.RootElement;

        await Assert.That(manifest.GetProperty("version").GetString()).IsEqualTo(MsalRuntimePins.Version);
        await Assert.That(manifest.GetProperty("packageSha256").GetString()).IsEqualTo(MsalRuntimePins.PackageSha256);
        foreach (MsalRuntimePins.Entry pin in new[] { MsalRuntimePins.X64, MsalRuntimePins.Arm64 })
        {
            JsonElement entry = manifest.GetProperty("entries").EnumerateArray()
                .Single(item => item.GetProperty("rid").GetString() == pin.Rid);
            await Assert.That(entry.GetProperty("zipPath").GetString()).IsEqualTo(pin.ZipPath);
            await Assert.That(entry.GetProperty("length").GetInt32()).IsEqualTo(pin.Length);
            await Assert.That(entry.GetProperty("fileSha256").GetString()).IsEqualTo(pin.FileSha256);
            await Assert.That(entry.GetProperty("prefixSha256").GetString()).IsEqualTo(pin.Prefix4KSha256);
            await Assert.That(entry.GetProperty("unsignedImageSha256").GetString()).IsEqualTo(pin.UnsignedImageSha256);
        }

        await Assert.That(MsalRuntimePins.PrimaryFeed).IsEqualTo(
            "https://api.nuget.org/v3-flatcontainer/microsoft.identity.client.nativeinterop/0.20.7/microsoft.identity.client.nativeinterop.0.20.7.nupkg");
        await Assert.That(MsalRuntimePins.FallbackFeed).IsEqualTo(
            "https://www.nuget.org/api/v2/package/Microsoft.Identity.Client.NativeInterop/0.20.7");
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task ExtractsBothPinnedImagesFromFetchedPackage(CancellationToken ct)
    {
        string path = Path.Combine(FindRoot(),
            "artifacts", "msalruntime",
            $"{MsalRuntimePins.PackageIdLower}.{MsalRuntimePins.Version}.nupkg");
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("Run msalruntime-fetch before the Windows package tests.", path);
        }

        using FileStream package = File.OpenRead(path);
        foreach (MsalRuntimePins.Entry pin in new[] { MsalRuntimePins.X64, MsalRuntimePins.Arm64 })
        {
            package.Position = 0;
            byte[] image = await MsalRuntimePackage.ReadImageAsync(package, pin, ct);
            await Assert.That(image.Length).IsEqualTo(pin.Length);
        }
    }

    [Test]
    [Arguments("win-x64", "msalruntime.dll")]
    [Arguments("win-arm64", "msalruntime_arm64.dll")]
    [Timeout(10_000)]
    public async Task ReadsOnlyThePinnedEntry(string rid, string file, CancellationToken ct)
    {
        byte[] expected = [1, 2, 3];
        var pin = Pin(rid, file, expected);
        using MemoryStream package = CreateZip(("other.dll", [4]), (pin.ZipPath, expected));
        byte[] image = await MsalRuntimePackage.ReadImageAsync(package, pin, ct);
        await Assert.That(image.SequenceEqual(expected)).IsTrue();
        await Assert.That(Path.GetFileName((rid == "win-x64" ? MsalRuntimePins.X64 : MsalRuntimePins.Arm64).ZipPath))
            .IsEqualTo(file);
    }

    [Test]
    [Arguments("missing", "Declared native entry length mismatch.")]
    [Arguments("declared", "Declared native entry length mismatch.")]
    [Arguments("oversize", "Inflated native entry length mismatch.")]
    [Arguments("truncated", "Inflated native entry length mismatch.")]
    [Arguments("duplicate", "Duplicate pinned native entry.")]
    [Arguments("hash", "Native image pin mismatch.")]
    [Timeout(10_000)]
    public async Task RejectsMalformedAndMismatchedEntries(string scenario, string cause, CancellationToken ct)
    {
        var pin = Pin("win-x64", "msalruntime.dll", [1, 2, 3]);
        using MemoryStream package = scenario switch
        {
            "missing" => CreateZip(("different.dll", [1, 2, 3])),
            "duplicate" => CreateZip((pin.ZipPath, [1, 2, 3]), (pin.ZipPath, [1, 2, 3])),
            "declared" or "oversize" => CreateZip((pin.ZipPath, [1, 2, 3, 4])),
            "truncated" => CreateZip((pin.ZipPath, [1, 2])),
            _ => CreateZip((pin.ZipPath, [1, 2, 4])),
        };
        if (scenario is "oversize" or "truncated")
        {
            Span<byte> bytes = package.GetBuffer().AsSpan(0, (int)package.Length);
            int centralDirectory = BinaryPrimitives.ReadInt32LittleEndian(bytes[^6..]);
            BinaryPrimitives.WriteInt32LittleEndian(bytes[(centralDirectory + 24)..], pin.Length);
            if (scenario == "oversize")
            {
                BinaryPrimitives.WriteUInt32LittleEndian(bytes[(centralDirectory + 16)..], 0x55BC801D);
            }
        }

        var exception = await Assert.That(async () => await MsalRuntimePackage.ReadImageAsync(package, pin, ct))
            .Throws<InvalidDataException>();
        await Assert.That(exception!.Message).IsEqualTo(cause);
    }

    [Test]
    [Arguments("https://globalcdn.nuget.org/file", true)]
    [Arguments("https://nuget.org/file", true)]
    [Arguments("http://www.nuget.org/file", false)]
    [Arguments("https://nuget.org.attacker.test/file", false)]
    [Arguments("https://evilnuget.org/file", false)]
    [Arguments("https://nuget.org@127.0.0.1/file", false)]
    [Timeout(10_000)]
    public async Task RedirectPolicyMatchesSchemeAndHost(string url, bool expected, CancellationToken ct)
    {
        await Assert.That(MsalRuntimeDownload.IsNuGetRedirect(new Uri(url))).IsEqualTo(expected);
    }

    private static MsalRuntimePins.Entry Pin(string rid, string file, byte[] bytes) =>
        new(rid, $"runtimes/{rid}/native/{file}", bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes)), "", "");

    private static string FindRoot()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Ghcp.slnx")))
        {
            root = root.Parent;
        }

        return root?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    private static MemoryStream CreateZip(params (string Name, byte[] Bytes)[] entries)
    {
        var result = new MemoryStream();
        using (var archive = new ZipArchive(result, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, byte[] bytes) in entries)
            {
                using Stream entry = archive.CreateEntry(name).Open();
                entry.Write(bytes);
            }
        }

        result.Position = 0;
        return result;
    }
}
