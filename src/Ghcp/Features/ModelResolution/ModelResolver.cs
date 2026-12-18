using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.ModelCatalog;
using Catalog = Ghcp.Features.ModelCatalog.ModelCatalog;

namespace Ghcp.Features.ModelResolution;

/// <summary>
/// Exact catalog id, else the dash/dot normalized id, else unchanged. Uses only the loaded catalog;
/// a request never triggers a catalog fetch.
/// </summary>
public sealed class ModelResolver
{
    private readonly Catalog _catalog;
    private readonly ModelFallbackSelection _fallback;

    public ModelResolver(Catalog catalog, ModelFallbackSelection? fallback = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
        _fallback = fallback ?? ModelFallbackSelection.CreateDefault();
    }

    public ModelResolutionResult Resolve(
        string requestedModel,
        ModelResolutionScope scope = ModelResolutionScope.Chat)
    {
        ArgumentNullException.ThrowIfNull(requestedModel);

        CopilotModel? exact = _catalog.FindById(requestedModel);
        if (exact is not null)
        {
            return new ModelResolutionResult(requestedModel, requestedModel, exact, ModelResolutionReason.Exact);
        }

        string? normalized = _catalog.FindByNormalizedId(requestedModel);
        if (normalized is not null)
        {
            return new ModelResolutionResult(
                requestedModel,
                normalized,
                _catalog.FindById(normalized),
                ModelResolutionReason.Normalized);
        }

        if (scope == ModelResolutionScope.Messages
            && ClaudeFamilyTable.TryResolve(requestedModel, out ClaudeFamily family))
        {
            ModelFallbackValues values = _fallback.Resolve(_catalog.ModelIdSet);
            string mapped = ClaudeFamilyTable.DefaultFor(family, values);
            return new ModelResolutionResult(requestedModel, mapped, _catalog.FindById(mapped), ModelResolutionReason.Family);
        }

        return new ModelResolutionResult(requestedModel, requestedModel, null, ModelResolutionReason.Exact);
    }

    public static bool IsImageOnly(CopilotModel? model)
    {
        if (model is null)
        {
            return false;
        }

        return (Catalog.SupportsEndpoint(model, "/v1/images/generations")
                || Catalog.SupportsEndpoint(model, "/v1/images/edits"))
            && !Catalog.SupportsEndpoint(model, "/chat/completions")
            && !Catalog.SupportsEndpoint(model, "/v1/messages")
            && !Catalog.SupportsEndpoint(model, "/responses");
    }
}
