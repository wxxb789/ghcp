using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Kernel.Wire;
using Catalog = Ghcp.Features.ModelCatalog.ModelCatalog;

namespace Ghcp.Features.ModelRoutingPolicy;

/// <summary>
/// The single model routing order (ghc-proxy `transform/resolve-model.ts`): model rewrite, then
/// compact small-model routing on `/v1/messages`, then catalog/family resolution; the complete
/// transform trace rides on <see cref="ModelResolutionResult.Steps"/>.
/// </summary>
public static class ModelRoutingResolver
{
    public static ModelResolutionResult Resolve(
        ModelResolver resolver,
        Catalog catalog,
        ModelRoutingOptions options,
        string requestedModel,
        ModelResolutionScope scope,
        MessagesRoutingFacts? messagesFacts = null)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(requestedModel);

        ModelRewriteResult rewrite = ModelRewritePolicy.Apply(requestedModel, options.Rewrites, catalog);
        if (scope == ModelResolutionScope.Messages
            && messagesFacts is not null
            && MessagesCompactPolicy.TryRoute(rewrite.Model, messagesFacts, options, catalog, out string small))
        {
            ModelTraceStep compact = new(ModelTraceTag.Compact, rewrite.Model, small);
            return new ModelResolutionResult(
                requestedModel,
                small,
                catalog.FindById(small),
                ModelResolutionReason.Exact,
                Combine(rewrite.Step, compact));
        }

        ModelResolutionResult resolution = resolver.Resolve(rewrite.Model, scope);
        return new ModelResolutionResult(
            requestedModel,
            resolution.ResolvedModel,
            resolution.Model,
            resolution.Reason,
            Combine(rewrite.Step, resolution.Steps));
    }

    private static IReadOnlyList<ModelTraceStep> Combine(ModelTraceStep? first, ModelTraceStep second) =>
        first is null ? [second] : [first, second];

    private static IReadOnlyList<ModelTraceStep> Combine(ModelTraceStep? first, IReadOnlyList<ModelTraceStep> rest)
    {
        if (first is null)
        {
            return rest;
        }

        if (rest.Count == 0)
        {
            return [first];
        }

        var steps = new ModelTraceStep[rest.Count + 1];
        steps[0] = first;
        for (int index = 0; index < rest.Count; index++)
        {
            steps[index + 1] = rest[index];
        }

        return steps;
    }
}
