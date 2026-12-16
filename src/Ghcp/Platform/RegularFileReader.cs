using Ghcp.Platform.Unix;

namespace Ghcp.Platform;

internal static class RegularFileReader
{
    private static readonly Func<string, FileStream> OpenForPlatform =
        OperatingSystem.IsWindows() ? OpenWindows : UnixRegularFileReader.Open;

    public static FileStream Open(string path) => OpenForPlatform(path);

    private static FileStream OpenWindows(string path)
    {
        FileAttributes attributes = File.GetAttributes(path);
        if ((attributes & (FileAttributes.Directory | FileAttributes.Device)) != 0)
        {
            throw new IOException("Not a regular file.");
        }

        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (!stream.CanSeek)
        {
            stream.Dispose();
            throw new IOException("Not a regular file.");
        }

        return stream;
    }
}
