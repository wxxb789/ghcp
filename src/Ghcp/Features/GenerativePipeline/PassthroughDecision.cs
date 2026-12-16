using Ghcp.Kernel.Wire;

namespace Ghcp.Features.GenerativePipeline;

public readonly record struct PassthroughDecision(
    PassthroughTier Tier,
    ClientProtocol ClientProtocol,
    UpstreamWire Wire)
{
    public static PassthroughDecision ForForwardRaw(ClientProtocol clientProtocol, UpstreamWire wire) =>
        new(PassthroughTier.ForwardRaw, clientProtocol, wire);
}
