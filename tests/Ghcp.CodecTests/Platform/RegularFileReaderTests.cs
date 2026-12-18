using Ghcp.Platform;

namespace Ghcp.CodecTests.Platform;

public sealed class RegularFileReaderTests
{
    [Test]
    [Timeout(10_000)]
    public async Task ReadsRegularFilesAndRejectsDirectoriesAndUnixSpecialFiles(CancellationToken ct)
    {
        using var directory = Ghcp.CodecTests.ConfigSandbox.Missing();
        string regular = Path.Combine(directory.DirectoryPath, "ca.pem");
        await File.WriteAllBytesAsync(regular, [1, 2, 3], ct);
        await using (FileStream opened = RegularFileReader.Open(regular))
        {
            await Assert.That(opened.Length).IsEqualTo(3L);
        }

        var directoryFailure = await Assert.ThrowsAsync<IOException>(() =>
            Task.Run(() => RegularFileReader.Open(directory.DirectoryPath), ct));
        await Assert.That(directoryFailure!.Message.Contains("regular file", StringComparison.OrdinalIgnoreCase)).IsTrue();

        if (OperatingSystem.IsWindows())
        {
            await Assert.ThrowsAsync<IOException>(() =>
                Task.Run(() => RegularFileReader.Open(@"\\.\NUL"), ct));
            return;
        }

        string fifo = BundleFifo.CreateSpecialPath(directory.DirectoryPath);
        var fifoFailure = await Assert.ThrowsAsync<IOException>(() =>
            Task.Run(() => RegularFileReader.Open(fifo), ct).WaitAsync(ct));
        await Assert.That(fifoFailure!.Message).IsEqualTo("Not a readable regular file.");

        string device = Path.Combine(directory.DirectoryPath, "device-link");
        File.CreateSymbolicLink(device, "/dev/null");
        var deviceFailureUnix = await Assert.ThrowsAsync<IOException>(() =>
            Task.Run(() => RegularFileReader.Open(device), ct));
        await Assert.That(deviceFailureUnix!.Message).IsEqualTo("Not a readable regular file.");

        string fifoLink = Path.Combine(directory.DirectoryPath, "fifo-link");
        File.CreateSymbolicLink(fifoLink, fifo);
        var fifoLinkFailure = await Assert.ThrowsAsync<IOException>(() =>
            Task.Run(() => RegularFileReader.Open(fifoLink), ct).WaitAsync(ct));
        await Assert.That(fifoLinkFailure!.Message).IsEqualTo("Not a readable regular file.");

        string regularLink = Path.Combine(directory.DirectoryPath, "regular-link");
        File.CreateSymbolicLink(regularLink, regular);
        await using (FileStream opened = RegularFileReader.Open(regularLink))
        {
            await Assert.That(opened.Length).IsEqualTo(3L);
        }
    }
}
