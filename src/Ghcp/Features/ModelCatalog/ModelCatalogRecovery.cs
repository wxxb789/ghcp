using Ghcp.Features.UpstreamRecovery;

namespace Ghcp.Features.ModelCatalog;

/// <summary>Applies catalog recovery metadata without exposing UpstreamRecovery across slices.</summary>
public sealed class ModelCatalogRecovery(Action<UpstreamRecoveryRecord>? configure)
{
    public void Apply(UpstreamRecoveryRecord record) => configure?.Invoke(record);
}
