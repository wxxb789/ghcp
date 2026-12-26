using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Ghcp.Platform.Unix;

[UnsupportedOSPlatform("windows")]
public sealed partial class UnixOwnerOnlyFileStore : IOwnerOnlyFileStore
{
    private const int AlreadyExistsErrno = 17;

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
            return;
        }

        RepairDirectoryMode(directoryPath, onRepairWarning: null);
    }

    private static void RepairDirectoryMode(string directoryPath, Action<string>? onRepairWarning)
    {
        UnixFileMode current = File.GetUnixFileMode(directoryPath);
        if (!TryDescribePermissionProblem(current, DirectoryMode, out string problem))
        {
            return;
        }

        File.SetUnixFileMode(directoryPath, DirectoryMode);
        onRepairWarning?.Invoke(
            $"Repaired {problem} directory permissions on {directoryPath} (set mode 0700).");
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
            RepairDirectoryMode(directory, onRepairWarning);
        }

        UnixFileMode fileMode = File.GetUnixFileMode(filePath);
        if (TryDescribePermissionProblem(fileMode, FileMode, out string problem))
        {
            File.SetUnixFileMode(filePath, FileMode);
            onRepairWarning?.Invoke(
                $"Repaired {problem} file permissions on {filePath} (set mode 0600).");
        }

        return await File.ReadAllBytesAsync(filePath, cancellationToken);
    }

    private static bool TryDescribePermissionProblem(
        UnixFileMode current,
        UnixFileMode expectedOwnerMode,
        out string problem)
    {
        bool overlyPermissive = (current & NonOwnerMask) != 0;
        bool missingOwner = (current & expectedOwnerMode) != expectedOwnerMode;
        problem = (overlyPermissive, missingOwner) switch
        {
            (true, true) => "overly permissive and missing owner",
            (true, false) => "overly permissive",
            (false, true) => "missing owner",
            _ => string.Empty,
        };
        return overlyPermissive || missingOwner;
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

            File.Move(tempPath, filePath, overwrite: true);
        }
        finally
        {
            FileDeletion.TryDelete(tempPath);
        }
    }

    public async Task<bool> TryWriteAtomicallyIfAbsentAsync(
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

            if (PosixLink(tempPath, filePath) == 0)
            {
                return true;
            }

            int error = Marshal.GetLastPInvokeError();
            if (error == AlreadyExistsErrno)
            {
                return false;
            }

            throw new IOException(
                $"Could not create {filePath} exclusively: {new Win32Exception(error).Message} (errno {error}).");
        }
        finally
        {
            FileDeletion.TryDelete(tempPath);
        }
    }

    public Task DeleteIfExistsAsync(string filePath, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(filePath))
        {
            return Task.CompletedTask;
        }

        File.Delete(filePath);
        return Task.CompletedTask;
    }

    [LibraryImport("libc", EntryPoint = "link", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int PosixLink(string oldPath, string newPath);
}
