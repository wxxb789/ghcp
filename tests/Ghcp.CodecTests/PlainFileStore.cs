namespace Ghcp.CodecTests;

/// <summary>A plain file store for config.json tests: no permission repair, real files under a temp dir.</summary>
public sealed class PlainFileStore : Ghcp.Platform.IOwnerOnlyFileStore
{
    public void EnsureDirectory(string directoryPath) => Directory.CreateDirectory(directoryPath);

    public async Task<byte[]?> ReadAllBytesAsync(
        string filePath,
        Action<string>? onRepairWarning,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(filePath))
        {
            return null;
        }

        return await File.ReadAllBytesAsync(filePath, cancellationToken);
    }

    public async Task WriteAtomicallyAsync(
        string filePath,
        Func<Stream, CancellationToken, Task> writeContent,
        CancellationToken cancellationToken)
    {
        string? directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await using var stream = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None);
        await writeContent(stream, cancellationToken);
    }

    public async Task<bool> TryWriteAtomicallyIfAbsentAsync(
        string filePath,
        Func<Stream, CancellationToken, Task> writeContent,
        CancellationToken cancellationToken)
    {
        if (File.Exists(filePath))
        {
            return false;
        }

        string? directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await using var stream = new FileStream(filePath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await writeContent(stream, cancellationToken);
        return true;
    }

    public Task DeleteIfExistsAsync(string filePath, CancellationToken cancellationToken)
    {
        if (File.Exists(filePath))
        {
            File.Delete(filePath);
        }

        return Task.CompletedTask;
    }
}
