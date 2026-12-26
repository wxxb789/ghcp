using Ghcp.Platform;

namespace Ghcp.CodecTests;

internal sealed class AccountRegistryTestStore : IOwnerOnlyFileStore
{
    private readonly PlainFileStore _inner = new();

    public Action<string>? OnWriteStarted { get; set; }

    public Action<string>? OnDeleted { get; set; }

    public Func<string, Exception?>? WriteFailure { get; set; }

    public Func<string, Exception?>? DeleteFailure { get; set; }

    public Func<string, Exception?>? CreateFailure { get; set; }

    public void EnsureDirectory(string directoryPath) => _inner.EnsureDirectory(directoryPath);

    public Task<byte[]?> ReadAllBytesAsync(
        string filePath,
        Action<string>? onRepairWarning,
        CancellationToken cancellationToken) =>
        _inner.ReadAllBytesAsync(filePath, onRepairWarning, cancellationToken);

    public async Task WriteAtomicallyAsync(
        string filePath,
        Func<Stream, CancellationToken, Task> writeContent,
        CancellationToken cancellationToken)
    {
        OnWriteStarted?.Invoke(filePath);
        Exception? failure = WriteFailure?.Invoke(filePath);
        if (failure is not null)
        {
            throw failure;
        }

        await _inner.WriteAtomicallyAsync(filePath, writeContent, cancellationToken);
    }

    public Task<bool> TryWriteAtomicallyIfAbsentAsync(
        string filePath,
        Func<Stream, CancellationToken, Task> writeContent,
        CancellationToken cancellationToken)
    {
        Exception? failure = CreateFailure?.Invoke(filePath);
        if (failure is not null)
        {
            throw failure;
        }

        return _inner.TryWriteAtomicallyIfAbsentAsync(filePath, writeContent, cancellationToken);
    }

    public async Task DeleteIfExistsAsync(string filePath, CancellationToken cancellationToken)
    {
        Exception? failure = DeleteFailure?.Invoke(filePath);
        if (failure is not null)
        {
            throw failure;
        }

        await _inner.DeleteIfExistsAsync(filePath, cancellationToken);
        OnDeleted?.Invoke(filePath);
    }
}
