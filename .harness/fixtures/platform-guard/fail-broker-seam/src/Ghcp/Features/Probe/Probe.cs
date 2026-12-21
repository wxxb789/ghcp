using Ghcp.Platform;

namespace Ghcp.Platform
{
    public interface IM365TokenBroker
    {
    }
}

namespace Ghcp.Features.Probe
{
    internal sealed record Probe(IEnumerable<IM365TokenBroker> Brokers);
}
