using Ghcp.Kernel.Wire;

namespace Ghcp.Features.WireSelection;

public readonly record struct PassthroughDecision(PassthroughTier Tier, ClientProtocol ClientProtocol, UpstreamWire Wire);
