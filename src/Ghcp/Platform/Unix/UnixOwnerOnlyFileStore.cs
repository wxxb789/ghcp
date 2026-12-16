using System.Runtime.Versioning;

namespace Ghcp.Platform.Unix;

[UnsupportedOSPlatform("windows")]
public sealed class UnixOwnerOnlyFileStore : IOwnerOnlyFileStore
{
    public const UnixFileMode DirectoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    public const UnixFileMode FileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private const UnixFileMode NonOwnerMask =
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
        UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    public void EnsureDirectory(string directoryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);

        if (!Directory.Exists(directoryPath))
        {
            Directory.CreateDirectory(directoryPath, DirectoryMode);
        }

        UnixFileMode current = File.GetUnixFileMode(directoryPath);
        if ((current & NonOwnerMask) != 0 || (current & DirectoryMode) != DirectoryMode)
        {
            File.SetUnixFileMode(directoryPath, DirectoryMode);
        }
    }

    public async Task<byte[]?> ReadAllBytesAsync(
        string filePath,
        Action<string>? onRepairWarning,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        if (!File.Exists(filePath))
        {
            return null;
        }

        string? directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
        {
            UnixFileMode dirMode = File.GetUnixFileMode(directory);
            if ((dirMode & NonOwnerMask) != 0)
            {
                File.SetUnixFileMode(directory, DirectoryMode);
                onRepairWarning?.Invoke(
                    $"Repaired overly permissive directory permissions on {directory} (set mode 0700).");
            }
        }

        UnixFileMode fileMode = File.GetUnixFileMode(filePath);
        if ((fileMode & NonOwnerMask) != 0)
        {
            File.SetUnixFileMode(filePath, FileMode);
            onRepairWarning?.Invoke(
                $"Repaired overly permissive file permissions on {filePath} (set mode 0600).");
        }

        return await File.ReadAllBytesAsync(filePath, cancellationToken);
    }

    public async Task WriteAtomicallyAsync(
        string filePath,
        Func<Stream, CancellationToken, Task> writeContent,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(writeContent);

        string? directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            EnsureDirectory(directory);
        }

        string tempPath = $"{filePath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            var options = new FileStreamOptions
            {
                Mode = System.IO.FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                Options = FileOptions.Asynchronous,
                UnixCreateMode = FileMode,
            };

            await using (var stream = new FileStream(tempPath, options))
            {
                await writeContent(stream, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            File.SetUnixFileMode(tempPath, FileMode);
            File.Move(tempPath, filePath, overwrite: true);
            File.SetUnixFileMode(filePath, FileMode);
        }
        finally
        {
            TryDelete(tempPath);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
