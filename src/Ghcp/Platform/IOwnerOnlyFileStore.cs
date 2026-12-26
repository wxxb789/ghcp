namespace Ghcp.Platform;

public interface IOwnerOnlyFileStore
{
    void EnsureDirectory(string directoryPath);

    Task<byte[]?> ReadAllBytesAsync(string filePath, Action<string>? onRepairWarning, CancellationToken cancellationToken);

    Task WriteAtomicallyAsync(string filePath, Func<Stream, CancellationToken, Task> writeContent, CancellationToken cancellationToken);

    Task<bool> TryWriteAtomicallyIfAbsentAsync(string filePath, Func<Stream, CancellationToken, Task> writeContent, CancellationToken cancellationToken);

    Task DeleteIfExistsAsync(string filePath, CancellationToken cancellationToken);
}
