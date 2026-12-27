using Ghcp.Features.UpstreamDispatch;
using Ghcp.Features.UpstreamRecovery;
using Ghcp.Kernel.UpstreamCredentials;

namespace Ghcp.Features.ModelCatalog;

/// <summary>Target-specific catalog loader and normalizer consumed by <see cref="ModelCatalog"/>.</summary>
public interface IModelCatalogSource
{
    Task<ModelCatalogLoadResult> LoadAsync(
        UpstreamDispatcher dispatcher,
        IUpstreamBearerSource bearerSource,
        UpstreamTimeoutPolicy? timeout,
        CancellationToken cancellationToken,
        List<string>? effects = null,
        Action<UpstreamRecoveryRecord>? configureRecovery = null);
}
