namespace Ghcp.Platform.Windows;

internal sealed class WinRtRef(WinRtAbi abi, nint value) : IDisposable
{
    private nint handle = value;
    internal nint Handle => handle;

    public void Dispose()
    {
        nint release = Interlocked.Exchange(ref handle, 0);
        if (release != 0)
        {
            abi.Release(release);
        }
    }
}
