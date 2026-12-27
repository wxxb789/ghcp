using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.ModelCatalog;
using Ghcp.Kernel.Wire;
using Catalog = Ghcp.Features.ModelCatalog.ModelCatalog;

namespace Ghcp.Features.ModelRoutingPolicy;

/// <summary>
/// Unified model rewrite (ghc-proxy `transform/model-rewrite.ts`): user rules first match wins,
/// then built-in dash/dot normalization, then pass-through.
/// </summary>
public static class ModelRewritePolicy
{
    public static ModelRewriteResult Apply(
        string requestedModel,
        IReadOnlyList<ModelRewrite> rules,
        Catalog catalog)
    {
        ArgumentNullException.ThrowIfNull(requestedModel);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(catalog);

        ModelRewriteResult? matched = null;
        foreach (ModelRewrite rule in rules)
        {
            if (ModelGlob.Matches(rule.From, requestedModel))
            {
                string target = catalog.FindByNormalizedId(rule.To) ?? rule.To;
                matched = new ModelRewriteResult(
                    requestedModel,
                    target,
                    ModelRewriteReason.ConfigRewrite,
                    new ModelTraceStep(ModelTraceTag.ConfigRewrite, requestedModel, target));
                break;
            }
        }

        if (matched is not null)
        {
            return matched;
        }

        string? normalized = catalog.FindByNormalizedId(requestedModel);
        if (normalized is not null && !string.Equals(normalized, requestedModel, StringComparison.Ordinal))
        {
            return new ModelRewriteResult(
                requestedModel,
                normalized,
                ModelRewriteReason.AutoCorrect,
                new ModelTraceStep(ModelTraceTag.AutoCorrect, requestedModel, normalized));
        }

        return new ModelRewriteResult(requestedModel, requestedModel, ModelRewriteReason.None, null);
    }
}
