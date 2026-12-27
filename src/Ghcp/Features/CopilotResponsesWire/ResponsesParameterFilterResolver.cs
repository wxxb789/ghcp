using Ghcp.Features.ModelRoutingPolicy;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.CopilotResponsesWire;

/// <summary>
/// ghc-proxy `resolveStrippedResponsesParams` without the deleted `*-codex` top_p exemption
/// (decision 16): default reasoning params first, then every matching configured rule, deduped in order.
/// </summary>
public static class ResponsesParameterFilterResolver
{
    public static IReadOnlyList<string> Resolve(
        string? resolvedModelId,
        bool isReasoningModel,
        IReadOnlyList<ResponseParameterFilterRule> rules,
        bool replaceDefault)
    {
        ArgumentNullException.ThrowIfNull(rules);

        var parameters = new List<string>(4);
        if (!replaceDefault && isReasoningModel)
        {
            parameters.Add("temperature");
            parameters.Add("top_p");
        }

        if (resolvedModelId is not null)
        {
            foreach (ResponseParameterFilterRule rule in rules)
            {
                bool matches = false;
                foreach (string pattern in rule.Models)
                {
                    if (ModelGlob.Matches(pattern, resolvedModelId))
                    {
                        matches = true;
                        break;
                    }
                }

                if (!matches)
                {
                    continue;
                }

                foreach (string parameter in rule.Params)
                {
                    if (!parameters.Contains(parameter, StringComparer.Ordinal))
                    {
                        parameters.Add(parameter);
                    }
                }
            }
        }

        return parameters;
    }
}
