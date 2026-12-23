namespace Ghcp.Platform.Windows;

/// <summary>
/// Holds the directory handles that pin the verified native path chain of one loaded module.
/// The module carries them until a provisioner accepts it, so a rejected or discarded load
/// closes exactly its own handles instead of leaving them with the loader until disposal.
/// </summary>
internal sealed class MsalRuntimeModuleHandles(MsalRuntimeAbi abi, nint[] handles) : IDisposable
{
    private readonly MsalRuntimeAbi abi = abi;
    private readonly object sync = new();
    private nint[]? handles = handles;

    internal int Count
    {
        get
        {
            lock (sync)
            {
                return handles?.Length ?? 0;
            }
        }
    }

    /// <summary>Moves the handles to another owner; the loaded module no longer closes them.</summary>
    internal void TransferTo(List<nint> target)
    {
        lock (sync)
        {
            if (handles is not { } current)
            {
                return;
            }

            target.AddRange(current);
            handles = null;
        }
    }

    public void Dispose()
    {
        nint[]? current;
        lock (sync)
        {
            current = handles;
            handles = null;
        }

        if (current is null)
        {
            return;
        }

        for (int index = current.Length - 1; index >= 0; index--)
        {
            abi.CloseHandle(current[index]);
        }
    }
}
