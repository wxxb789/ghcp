using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.Features.ModelRoutingPolicy;

/// <summary>The model routing policy values, built once from the runtime options.</summary>
public sealed record ModelRoutingOptions(
    IReadOnlyList<ModelRewrite> Rewrites,
    string? SmallModel,
    bool CompactUseSmallModel)
{
    public static ModelRoutingOptions Empty { get; } =
        new(Array.Empty<ModelRewrite>(), null, false);
}
