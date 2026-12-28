using Ghcp.Features.AccountRouting;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.M365Target;
using Ghcp.Features.ModelCatalog;
using Ghcp.Kernel.Wire;
using Catalog = Ghcp.Features.ModelCatalog.ModelCatalog;

namespace Ghcp.Features.ModelResolution;

/// <summary>
/// Exact catalog id, else the dash/dot normalized id, else unchanged. Uses only the loaded catalog;
/// a request never triggers a catalog fetch.
/// </summary>
public sealed class ModelResolver
{
    private readonly AccountRuntimeAccessor _accessor;
    private readonly ModelFallbackSelection _fallback;

    public ModelResolver(AccountRuntimeAccessor accessor, ModelFallbackSelection? fallback = null)
    {
        ArgumentNullException.ThrowIfNull(accessor);
        _accessor = accessor;
        _fallback = fallback ?? ModelFallbackSelection.CreateDefault();
    }

    public ModelResolutionResult Resolve(
        string requestedModel,
        ModelResolutionScope scope = ModelResolutionScope.Chat)
    {
        ArgumentNullException.ThrowIfNull(requestedModel);
        Catalog catalog = _accessor.Current.Catalog;

        CopilotModel? exact = catalog.FindById(requestedModel);
        if (exact is not null)
        {
            return new ModelResolutionResult(requestedModel, requestedModel, exact, ModelResolutionReason.Exact);
        }

        string? normalized = catalog.FindByNormalizedId(requestedModel);
        if (normalized is not null)
        {
            return new ModelResolutionResult(
                requestedModel,
                normalized,
                catalog.FindById(normalized),
                ModelResolutionReason.Normalized,
                [new ModelTraceStep(ModelTraceTag.AutoCorrect, requestedModel, normalized)]);
        }

        if (_accessor.Current.TargetKind == AccountTargetKind.M365)
        {
            if (M365CatalogFallbacks.TryResolve(requestedModel, out string m365Mapped))
            {
                return new ModelResolutionResult(
                    requestedModel,
                    m365Mapped,
                    catalog.FindById(m365Mapped),
                    ModelResolutionReason.Family,
                    [new ModelTraceStep(ModelTraceTag.ModelResolve, requestedModel, m365Mapped)]);
            }

            return new ModelResolutionResult(requestedModel, requestedModel, null, ModelResolutionReason.Exact);
        }

        if (ClaudeFamilyTable.TryResolve(requestedModel, out ClaudeFamily family))
        {
            ModelFallbackValues values = _fallback.Resolve(catalog.ModelIdSet);
            string mapped = ClaudeFamilyTable.DefaultFor(family, values);
            return new ModelResolutionResult(
                requestedModel,
                mapped,
                catalog.FindById(mapped),
                ModelResolutionReason.Family,
                [new ModelTraceStep(ModelTraceTag.ModelResolve, requestedModel, mapped)]);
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
