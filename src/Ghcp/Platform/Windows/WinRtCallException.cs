namespace Ghcp.Platform.Windows;

internal sealed class WinRtCallException(int code) : Exception("A WinRT ABI call failed.")
{
    public int Code { get; } = code;

    internal static void Check(int hr)
    {
        if (hr < 0)
        {
            throw new WinRtCallException(hr);
        }
    }
}
