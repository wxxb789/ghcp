using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.CopilotResponsesWire;

/// <summary>The unconditional Responses request ops shared by create and input_tokens plans.</summary>
public sealed partial class CopilotResponsesPatchPlan
{
    private static void AddLegacyOps(
        OpenAiResponsesRequestFacts facts,
        List<JsonRewriteOp> ops,
        Action<string> addEffect)
    {
        if (facts.PromptNonNull)
        {
            throw new ProxyErrorException(new ProxyError(
                ProxyErrorKind.InvalidRequest,
                400,
                PromptRejectedMessage,
                Param: "prompt"));
        }

        if (facts.McpConnectorIndex >= 0)
        {
            throw new ProxyErrorException(new ProxyError(
                ProxyErrorKind.InvalidRequest,
                400,
                "The connector_id field is not supported by the Responses API.",
                Param: $"tools[{facts.McpConnectorIndex}].connector_id"));
        }

        if (facts.GenerateSummaryPresent)
        {
            addEffect("deprecated_field_upgraded:reasoning.generate_summary");
            if (facts.SummaryNonNull)
            {
                ops.Add(JsonRewriteOp.RemoveAtPath("reasoning.generate_summary"));
            }
            else
            {
                ops.Add(JsonRewriteOp.RenameKey("reasoning.generate_summary", "summary"));
            }
        }

        if (facts.PromptCacheRetentionPresent)
        {
            ops.Add(JsonRewriteOp.RemoveAtPath("prompt_cache_retention"));
            addEffect("lossy_field_ignored:prompt_cache_retention");
        }

        if (facts.PromptPropertyPresent && !facts.PromptNonNull)
        {
            ops.Add(JsonRewriteOp.RemoveAtPath("prompt"));
        }
    }

    private static void AddMarkerOps(OpenAiResponsesRequestFacts facts, List<JsonRewriteOp> ops)
    {
        ops.Add(JsonRewriteOp.RewriteString("instructions", JsonStringTransform.SubagentMarkerStrip));
        ops.Add(JsonRewriteOp.RewriteString("input", JsonStringTransform.SubagentMarkerStrip));
        ops.Add(JsonRewriteOp.RewriteString(
            "input[*].content",
            JsonStringTransform.SubagentMarkerStrip,
            JsonPatchPredicate.ResponsesMarkerString));
        ops.Add(JsonRewriteOp.RewriteString(
            "input[*].content[*].text",
            JsonStringTransform.SubagentMarkerStrip,
            JsonPatchPredicate.ResponsesMarkerString));

        if (facts.InstructionsEmptied)
        {
            ops.Add(JsonRewriteOp.RemoveAtPath("instructions"));
        }

        if (facts.InputStringEmptied)
        {
            ops.Add(JsonRewriteOp.SetAtPath("input", JsonRewriteValue.Null));
        }

        // Content parts first: the DOM engine must not shift input item indices before the item
        // removal below consumes its original-index facts marks.
        ops.Add(JsonRewriteOp.RemoveArrayElementsWhere("input[*].content", JsonPatchPredicate.SubagentMarkerEmptied));
        ops.Add(JsonRewriteOp.RemoveArrayElementsWhere("input", JsonPatchPredicate.SubagentMarkerEmptied));
    }
}
