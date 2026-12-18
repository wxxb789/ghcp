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

    public ModelResolver(Catalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
    }

    public ModelResolutionResult Resolve(string requestedModel)
    {
        ArgumentNullException.ThrowIfNull(requestedModel);

        string? normalized = _catalog.FindByNormalizedId(requestedModel);
        if (normalized is null)
        {
            return new ModelResolutionResult(requestedModel, requestedModel, null);
        }

        return new ModelResolutionResult(requestedModel, normalized, _catalog.FindById(normalized));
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
