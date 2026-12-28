using Ghcp.Platform;

namespace Ghcp.HostTests;

/// <summary>Host-test wrapper over the platform owner-only store with failure, block and event hooks.</summary>
internal sealed class HostTestFileStore : IOwnerOnlyFileStore
{
    private readonly IOwnerOnlyFileStore _inner;

    public HostTestFileStore(IOwnerOnlyFileStore inner)
    {
        _inner = inner;
    }

    public Func<string, Exception?>? WriteFailure { get; set; }

    public Func<string, Exception?>? DeleteFailure { get; set; }

    public Action<string>? OnWriteStarted { get; set; }

    public Action<string>? OnDeleted { get; set; }

    public TaskCompletionSource? BlockConfigWrite { get; set; }

    public TaskCompletionSource? ConfigWriteEntered { get; set; }

    public List<string> Events { get; } = [];

    public int ActiveWrites;

    public int MaxConcurrentWrites;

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
        int active = Interlocked.Increment(ref ActiveWrites);
        UpdateMax(active);
        try
        {
            OnWriteStarted?.Invoke(filePath);
            TaskCompletionSource? block = null;
            if (BlockConfigWrite is not null && filePath.EndsWith("config.json", StringComparison.Ordinal))
            {
                block = BlockConfigWrite;
                BlockConfigWrite = null;
                ConfigWriteEntered?.TrySetResult();
                await block.Task.WaitAsync(cancellationToken);
            }

            Exception? failure = WriteFailure?.Invoke(filePath);
            if (failure is not null)
            {
                throw failure;
            }

            Events.Add("write:" + Path.GetFileName(filePath));
            await _inner.WriteAtomicallyAsync(filePath, writeContent, cancellationToken);
            Events.Add("written:" + Path.GetFileName(filePath));
        }
        finally
        {
            Interlocked.Decrement(ref ActiveWrites);
        }
    }

    private void UpdateMax(int active)
    {
        int current = Volatile.Read(ref MaxConcurrentWrites);
        while (active > current)
        {
            int observed = Interlocked.CompareExchange(ref MaxConcurrentWrites, active, current);
            if (observed == current)
            {
                return;
            }

            current = observed;
        }
    }

    public Task<bool> TryWriteAtomicallyIfAbsentAsync(
        string filePath,
        Func<Stream, CancellationToken, Task> writeContent,
        CancellationToken cancellationToken) =>
        _inner.TryWriteAtomicallyIfAbsentAsync(filePath, writeContent, cancellationToken);

    public async Task DeleteIfExistsAsync(string filePath, CancellationToken cancellationToken)
    {
        Exception? failure = DeleteFailure?.Invoke(filePath);
        if (failure is not null)
        {
            throw failure;
        }

        await _inner.DeleteIfExistsAsync(filePath, cancellationToken);
        Events.Add("deleted:" + Path.GetFileName(filePath));
        OnDeleted?.Invoke(filePath);
    }
}
