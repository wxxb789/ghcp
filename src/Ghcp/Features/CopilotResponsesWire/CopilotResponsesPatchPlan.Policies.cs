using Ghcp.Features.ModelResolution;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.CopilotResponsesWire;

/// <summary>The configurable Responses shaping steps of Goal 0011b, in ghc-proxy's fixed order.</summary>
public sealed partial class CopilotResponsesPatchPlan
{
    private static void AddCompactionOps(
        List<JsonRewriteOp> ops,
        Action<string> addEffect,
        int compactionRemoved)
    {
        if (compactionRemoved > 0)
        {
            ops.Add(JsonRewriteOp.RemoveArrayElementsWhere(
                "input",
                JsonPatchPredicate.ResponsesBeforeLatestCompaction));
            addEffect($"responses.input_compacted:{compactionRemoved}");
        }
    }

    private static bool AddContextManagementOps(
        List<JsonRewriteOp> ops,
        Action<string> addEffect,
        RequestPolicyOptions policies,
        ModelProfile profile,
        string resolvedModelId,
        IReadOnlySet<string> rootKeys)
    {
        if (policies.ResponsesApiAutoContextManagement && ResponsesContextManagement.TryInject(
                enabled: true,
                policies.ResponsesApiContextManagementModels,
                resolvedModelId,
                profile.MaxPromptTokens,
                rootHasContextManagement: rootKeys.Contains("context_management"),
                out string json))
        {
            ops.Add(JsonRewriteOp.SetAtPath("context_management", JsonRewriteValue.FromRawJson(json)));
            addEffect("responses.context_management");
            return true;
        }

        return false;
    }

    private static void AddParameterFilterOps(
        List<JsonRewriteOp> ops,
        Action<string> addEffect,
        RequestPolicyOptions policies,
        ModelProfile profile,
        string resolvedModelId,
        IReadOnlySet<string> rootKeys,
        bool contextManagementInjected)
    {
        bool isReasoningModel = profile.IsReasoningModel;
        bool replaceDefault = policies.ResponsesApiParameterFiltersReplaceDefault;
        IReadOnlyList<string> parameters = ResponsesParameterFilterResolver.Resolve(
            resolvedModelId,
            isReasoningModel,
            policies.ResponsesApiParameterFilters,
            replaceDefault);

        int removed = 0;
        foreach (string parameter in parameters)
        {
            if (rootKeys.Contains(parameter)
                || (contextManagementInjected
                    && string.Equals(parameter, "context_management", StringComparison.Ordinal)))
            {
                ops.Add(JsonRewriteOp.RemoveAtPath(parameter));
                removed++;
            }
        }

        if (removed > 0)
        {
            addEffect($"responses.parameter_filter:{removed}");
        }
    }
}
