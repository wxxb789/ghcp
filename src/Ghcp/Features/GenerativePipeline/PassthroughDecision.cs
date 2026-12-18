using Ghcp.Features.ModelResolution;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.GenerativePipeline;

public readonly record struct PassthroughDecision(
    PassthroughTier Tier,
    ClientProtocol ClientProtocol,
    UpstreamWire Wire)
{
    public static PassthroughDecision ForForwardRaw(ClientProtocol clientProtocol, UpstreamWire wire) =>
        new(PassthroughTier.ForwardRaw, clientProtocol, wire);

    public static PassthroughDecision Decide(
        ClientProtocol clientProtocol,
        IReadOnlyList<UpstreamWire> candidates,
        RequestFacts facts,
        ModelResolutionResult? profile)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(facts);
        _ = facts;
        _ = profile;

        UpstreamWire wire = candidates.Count > 0 ? candidates[0] : UpstreamWire.CopilotChat;
        if (wire == UpstreamWire.CopilotChat)
        {
            return clientProtocol == ClientProtocol.OpenAiChat
                ? new PassthroughDecision(PassthroughTier.PassthroughPatched, clientProtocol, wire)
                : new PassthroughDecision(PassthroughTier.Translated, clientProtocol, wire);
        }

        return new PassthroughDecision(PassthroughTier.ForwardRaw, clientProtocol, wire);
    }
}
