using Ghcp.Platform;

namespace Ghcp.Features.Probe;

internal sealed record Probe(IEnumerable<IM365TokenBroker> Brokers);
