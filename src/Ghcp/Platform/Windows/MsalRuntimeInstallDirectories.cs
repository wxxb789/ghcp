namespace Ghcp.Platform.Windows;

/// <summary>
/// Holds the verified directory handles that pin one install's native path chain. Every component is
/// opened with a no-delete share, so nothing can rename, delete or re-create a component while the
/// staged download is written and the final file is moved into place. The handles are closed when the
/// install finishes; a successful load opens and adopts its own handles.
/// </summary>
internal sealed class MsalRuntimeInstallDirectories(MsalRuntimeAbi abi) : IDisposable
{
    private readonly MsalRuntimeAbi abi = abi;
    private readonly List<nint> handles = [];
    private bool disposed;

    internal int Count => handles.Count;

    internal void Add(nint handle) => handles.Add(handle);

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        for (int index = handles.Count - 1; index >= 0; index--)
        {
            abi.CloseHandle(handles[index]);
        }

        handles.Clear();
    }
}
