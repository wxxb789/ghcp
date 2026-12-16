namespace Ghcp.Platform.Windows;

internal sealed class WinRtAccountBatch : IDisposable
{
    internal List<(M365BrokerAccount Account, WinRtRef Reference)> Accounts { get; } = [];

    public void Dispose()
    {
        foreach ((_, WinRtRef reference) in Accounts)
        {
            reference.Dispose();
        }
    }
}
