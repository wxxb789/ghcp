using Ghcp.Platform.Windows;

namespace Ghcp.Platform.Windows
{
    public sealed class WinRtM365TokenBroker
    {
    }
}

namespace Ghcp.Features.Probe
{
    internal sealed record Probe(WinRtM365TokenBroker Broker);
}
