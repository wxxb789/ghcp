namespace Ghcp.Platform.Windows;

internal sealed class WinRtHString(WinRtAbi abi, nint value) : IDisposable
{
    private nint handle = value;
    internal nint Handle => handle;
    internal string Read() => abi.ReadString(handle);

    internal static WinRtHString Create(WinRtAbi abi, string text) => new(abi, abi.CreateString(text));

    public void Dispose() => abi.DeleteString(Interlocked.Exchange(ref handle, 0));
}
