using Ghcp.Features.ModelCatalog;
using Catalog = Ghcp.Features.ModelCatalog.ModelCatalog;

namespace Ghcp.Features.ModelRoutingPolicy;

/// <summary>
/// Compact small-model routing for `/v1/messages` (ghc-proxy `transform/request-model-policy.ts`).
/// Only the `/v1/messages` handler supplies facts; every other caller passes null.
/// </summary>
public static class MessagesCompactPolicy
{
    public static bool TryRoute(
        string rewrittenModel,
        MessagesRoutingFacts facts,
        ModelRoutingOptions options,
        Catalog catalog,
        out string smallModel)
    {
        ArgumentNullException.ThrowIfNull(rewrittenModel);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(catalog);
        smallModel = string.Empty;

        if (!options.CompactUseSmallModel
            || string.IsNullOrEmpty(options.SmallModel)
            || facts.BetaExtendsContext
            || !facts.CompactSystemPromptStart)
        {
            return false;
        }

        CopilotModel? original = catalog.FindById(rewrittenModel);
        CopilotModel? small = catalog.FindById(options.SmallModel);
        if (original is null || small is null)
        {
            return false;
        }

        foreach (string endpoint in original.SupportedEndpoints ?? [])
        {
            if (!Catalog.SupportsEndpoint(small, endpoint))
            {
                return false;
            }
        }

        if (facts.HasTools && small.Capabilities?.Supports?.ToolCalls != true)
        {
            return false;
        }

        if (facts.HasThinking && small.Capabilities?.Supports?.AdaptiveThinking != true)
        {
            return false;
        }

        if (facts.HasVision && small.Capabilities?.Supports?.Vision != true)
        {
            return false;
        }

        smallModel = options.SmallModel;
        return true;
    }
}
