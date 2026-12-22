using System.Text;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.CopilotChatWire;

/// <summary>
/// The CopilotChatWire request op list (canonical-ir.md section 5), its effect list and upstream
/// request headers, built from the facts scan before any rewrite.
/// </summary>
public sealed class CopilotChatPatchPlan
{
    private static readonly string[] Allowlist =
    [
        "model",
        "messages",
        "max_completion_tokens",
        "stop",
        "stream",
        "temperature",
        "top_p",
        "user",
        "tools",
        "tool_choice",
        "n",
        "frequency_penalty",
        "presence_penalty",
        "logit_bias",
        "logprobs",
        "response_format",
        "seed",
        CopilotChatRequestShaping.ReasoningEffortKey,
        CopilotChatRequestShaping.ThinkingBudgetKey,
        CopilotChatRequestShaping.StreamOptionsKey,
    ];

    private static readonly string[] NullableRemovedKeys =
    [
        "max_completion_tokens",
        "stop",
        "stream",
        "user",
        "tools",
        "tool_choice",
        "n",
        "frequency_penalty",
        "presence_penalty",
        "logit_bias",
        "logprobs",
        "response_format",
        "seed",
        CopilotChatRequestShaping.ReasoningEffortKey,
        CopilotChatRequestShaping.ThinkingBudgetKey,
        CopilotChatRequestShaping.StreamOptionsKey,
    ];

    private static readonly JsonRewriteOp RemoveMaxTokensCurrent =
        JsonRewriteOp.RemoveAtPath(OpenAiChatRequestValidator.LegacyMaxTokensKey, JsonPatchPredicate.CurrentSpellingPresent);
    private static readonly JsonRewriteOp RenameMaxTokens =
        JsonRewriteOp.RenameKey(OpenAiChatRequestValidator.LegacyMaxTokensKey, "max_completion_tokens");
    private static readonly JsonRewriteOp RemovePromptCacheRetention = JsonRewriteOp.RemoveAtPath("prompt_cache_retention");
    private static readonly JsonRewriteOp RemoveFunctions = JsonRewriteOp.RemoveAtPath("functions");
    private static readonly JsonRewriteOp RenameFunctions = JsonRewriteOp.RenameKey("functions", "tools");
    private static readonly JsonRewriteOp ReplaceLegacyFunctions =
        JsonRewriteOp.ReplaceSubtree("tools", JsonSubtreeProducer.ChatLegacyFunctionsToTools);
    private static readonly JsonRewriteOp RemoveFunctionCall = JsonRewriteOp.RemoveAtPath("function_call");
    private static readonly JsonRewriteOp RenameFunctionCall = JsonRewriteOp.RenameKey("function_call", "tool_choice");
    private static readonly JsonRewriteOp ReplaceLegacyFunctionCall =
        JsonRewriteOp.ReplaceSubtree("tool_choice", JsonSubtreeProducer.ChatLegacyFunctionCallToToolChoice);
    private static readonly JsonRewriteOp ProjectRoot = JsonRewriteOp.ProjectObject(string.Empty, Allowlist);
    private static readonly JsonRewriteOp[] NullRemovalOps =
        NullableRemovedKeys.Select(static key => JsonRewriteOp.RemoveAtPath(key, JsonPatchPredicate.Null)).ToArray();
    private static readonly JsonRewriteOp ProjectMessages =
        JsonRewriteOp.ProjectObject("messages[*]", ["role", "content", "tool_calls", "tool_call_id"]);
    private static readonly JsonRewriteOp RemoveEmptyToolCalls =
        JsonRewriteOp.RemoveAtPath("messages[*].tool_calls", JsonPatchPredicate.ChatEmptyToolCalls);
    private static readonly JsonRewriteOp ReplaceContentNormalize =
        JsonRewriteOp.ReplaceSubtree("messages[*].content", JsonSubtreeProducer.ChatMessageContentNormalize);
    private static readonly JsonRewriteOp ProjectContentParts =
        JsonRewriteOp.ProjectObject("messages[*].content[*]", ["type", "text", "image_url"]);
    private static readonly JsonRewriteOp ProjectImageUrl =
        JsonRewriteOp.ProjectObject("messages[*].content[*].image_url", ["url", "detail"]);
    private static readonly JsonRewriteOp ProjectToolCalls =
        JsonRewriteOp.ProjectObject("messages[*].tool_calls[*]", ["id", "type", "function"]);
    private static readonly JsonRewriteOp ProjectToolCallFunction =
        JsonRewriteOp.ProjectObject("messages[*].tool_calls[*].function", ["name", "arguments"]);
    private static readonly JsonRewriteOp ReplaceStop =
        JsonRewriteOp.ReplaceSubtree("stop", JsonSubtreeProducer.ChatStopToArray);
    private static readonly JsonRewriteOp ReplaceTools =
        JsonRewriteOp.ReplaceSubtree("tools[*]", JsonSubtreeProducer.ChatToolNormalize);
    private static readonly JsonRewriteOp ReplaceToolChoice =
        JsonRewriteOp.ReplaceSubtree("tool_choice", JsonSubtreeProducer.ChatToolChoiceNormalize);
    private static readonly JsonRewriteOp ProjectResponseFormat = JsonRewriteOp.ProjectObject("response_format", ["type"]);
    private static readonly JsonRewriteOp RemoveThinkingBudget = JsonRewriteOp.RemoveAtPath(CopilotChatRequestShaping.ThinkingBudgetKey);
    private static readonly JsonRewriteOp SetStreamOptions =
        JsonRewriteOp.SetAtPath(CopilotChatRequestShaping.StreamOptionsKey, CopilotChatRequestShaping.IncludeUsage);
    private static readonly JsonRewriteOp RemoveStreamOptions = JsonRewriteOp.RemoveAtPath(CopilotChatRequestShaping.StreamOptionsKey);
    private static readonly JsonRewriteOp RewriteContentString =
        JsonRewriteOp.RewriteString("messages[*].content", JsonStringTransform.SubagentMarkerStrip);
    private static readonly JsonRewriteOp RewriteContentText =
        JsonRewriteOp.RewriteString("messages[*].content[*].text", JsonStringTransform.SubagentMarkerStrip);
    private static readonly JsonRewriteOp RemoveEmptiedContentParts =
        JsonRewriteOp.RemoveArrayElementsWhere("messages[*].content", JsonPatchPredicate.SubagentMarkerEmptied);
    private static readonly JsonRewriteOp RemoveEmptiedMessages =
        JsonRewriteOp.RemoveArrayElementsWhere("messages", JsonPatchPredicate.SubagentMarkerEmptied);

    private CopilotChatPatchPlan(
        IReadOnlyList<JsonRewriteOp> requestOps,
        IReadOnlyDictionary<string, string> headers,
        IReadOnlyList<string> effects)
    {
        RequestOps = requestOps;
        Headers = headers;
        Effects = effects;
    }

    public IReadOnlyList<JsonRewriteOp> RequestOps { get; }

    public IReadOnlyDictionary<string, string> Headers { get; }

    public IReadOnlyList<string> Effects { get; }

    public static CopilotChatPatchPlan Build(
        OpenAiChatRequestFacts facts,
        ModelResolutionResult resolution,
        CopilotRequestContext clientContext)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(resolution);
        ArgumentNullException.ThrowIfNull(clientContext);

        var ops = new List<JsonRewriteOp>(48);
        List<string>? effects = null;
        void AddEffect(string effect)
        {
            effects ??= [];
            if (!effects.Contains(effect))
            {
                effects.Add(effect);
            }
        }

        if (resolution.Changed)
        {
            ops.Add(JsonRewriteOp.SetAtPath("model", JsonRewriteValue.Text(resolution.ResolvedModel)));
        }

        bool hasEffectiveMaxTokens = facts.MaxCompletionTokensNonNull || facts.MaxTokensNonNull;

        // Op 0: legacy upgrade.
        if (facts.MaxTokensNonNull)
        {
            AddEffect("deprecated_field_upgraded:max_tokens");
            ops.Add(facts.MaxCompletionTokensNonNull ? RemoveMaxTokensCurrent : RenameMaxTokens);
        }

        if (facts.PromptCacheRetentionPresent)
        {
            if (facts.PromptCacheRetentionNonNull)
            {
                AddEffect("lossy_field_ignored:prompt_cache_retention");
            }

            ops.Add(RemovePromptCacheRetention);
        }

        if (facts.FunctionsNonNull)
        {
            AddEffect("deprecated_field_upgraded:functions");
            if (EffectiveToolDeclarations.Resolve(facts.ToolsNonNull, facts.FunctionsNonNull) == EffectiveToolDeclarations.Source.Tools)
            {
                ops.Add(RemoveFunctions);
            }
            else
            {
                ops.Add(RenameFunctions);
                ops.Add(ReplaceLegacyFunctions);
            }
        }

        if (facts.FunctionCallNonNull)
        {
            AddEffect("deprecated_field_upgraded:function_call");
            if (facts.ToolChoiceNonNull)
            {
                ops.Add(RemoveFunctionCall);
            }
            else
            {
                ops.Add(RenameFunctionCall);
                ops.Add(ReplaceLegacyFunctionCall);
            }
        }

        if (facts.Messages is { } messages)
        {
            for (int index = 0; index < messages.Length; index++)
            {
                OpenAiChatRequestFacts.MessageFact message = messages[index];
                if (message.Role == OpenAiChatRequestFacts.MessageRole.Assistant
                    && (message.Flags & OpenAiChatRequestFacts.MessageFact.FunctionCallObjectFlag) != 0)
                {
                    AddEffect("deprecated_field_upgraded:messages[*].function_call");
                    bool hasCurrentCalls = (message.Flags & OpenAiChatRequestFacts.MessageFact.ToolCallsNonNullFlag) != 0;
                    ops.Add(hasCurrentCalls
                        ? JsonRewriteOp.RemoveAtPath($"messages[{index}].function_call")
                        : JsonRewriteOp.ReplaceSubtree($"messages[{index}]", JsonSubtreeProducer.ChatLegacyFunctionMessage));
                }

                if (message.Role == OpenAiChatRequestFacts.MessageRole.Function)
                {
                    AddEffect("deprecated_field_upgraded:messages[*].role");
                    ops.Add(JsonRewriteOp.ReplaceSubtree($"messages[{index}]", JsonSubtreeProducer.ChatLegacyFunctionMessage));
                }
            }
        }

        // Op 1: top-level allowlist, then null removal.
        ops.Add(ProjectRoot);
        ops.AddRange(NullRemovalOps);

        // Op 2: message projection, content normalization and content part projection.
        ops.Add(ProjectMessages);
        ops.Add(RemoveEmptyToolCalls);
        if (facts.Messages is { } messageFacts)
        {
            for (int index = 0; index < messageFacts.Length; index++)
            {
                OpenAiChatRequestFacts.MessageFact message = messageFacts[index];
                if (message.Role is not (OpenAiChatRequestFacts.MessageRole.Tool or OpenAiChatRequestFacts.MessageRole.Function)
                    && (message.Flags & OpenAiChatRequestFacts.MessageFact.ToolCallIdNonNullFlag) != 0)
                {
                    ops.Add(JsonRewriteOp.RemoveAtPath($"messages[{index}].tool_call_id"));
                }
            }
        }

        ops.Add(ReplaceContentNormalize);
        ops.Add(ProjectContentParts);
        ops.Add(ProjectImageUrl);

        // Op 3: tool_calls projection.
        ops.Add(ProjectToolCalls);
        ops.Add(ProjectToolCallFunction);

        // Op 4: stop, tool and tool_choice normalization.
        ops.Add(ReplaceStop);
        ops.Add(ReplaceTools);
        ops.Add(ReplaceToolChoice);
        ops.Add(ProjectResponseFormat);

        // Op 5: thinking profile.
        if (facts.ThinkingBudgetNonNull)
        {
            (string? effort, double? budget) = CopilotChatRequestShaping.ThinkingProfile(
                resolution.ResolvedModel,
                facts.ThinkingBudgetValue,
                facts.ReasoningEffortNonNull ? facts.ReasoningEffort : null);
            ops.Add(JsonRewriteOp.SetAtPath(CopilotChatRequestShaping.ReasoningEffortKey, JsonRewriteValue.Text(effort!)));
            if (budget is null)
            {
                ops.Add(RemoveThinkingBudget);
            }
        }

        // Op 6: stream_options.
        ops.Add(CopilotChatRequestShaping.StreamOptions(facts.StreamTrue) is null ? RemoveStreamOptions : SetStreamOptions);
        if (facts.StreamOptionsNonNull)
        {
            AddEffect("lossy_field_ignored:stream_options");
        }

        // Op 7: cache checkpoints over the post-removal sequence.
        CopilotChatRequestShaping.ChatCacheCheckpoints checkpoints = CopilotChatRequestShaping.CacheCheckpoints(
            facts.FirstSystemOrDeveloperIndex, facts.LastToolIndex, facts.LastNonUserIndex);
        if (checkpoints.FirstSystemOrDeveloper is { } firstSystemLike)
        {
            ops.Add(JsonRewriteOp.SetAtPath(
                $"messages[{firstSystemLike}].{CopilotChatRequestShaping.CacheControlKey}",
                CopilotChatRequestShaping.CacheControl));
        }

        if (checkpoints.LastToolDeclaration is { } lastTool)
        {
            ops.Add(JsonRewriteOp.SetAtPath(
                $"tools[{lastTool}].{CopilotChatRequestShaping.CacheControlKey}", CopilotChatRequestShaping.CacheControl));
        }

        if (checkpoints.LastNonUser is { } lastNonUser)
        {
            ops.Add(JsonRewriteOp.SetAtPath(
                $"messages[{lastNonUser}].{CopilotChatRequestShaping.CacheControlKey}",
                CopilotChatRequestShaping.CacheControl));
        }

        // Op 8: output-token default from the catalog model limits.
        if (!hasEffectiveMaxTokens
            && resolution.Model?.Capabilities?.Limits?.MaxOutputTokens is { ValueKind: System.Text.Json.JsonValueKind.Number } limit)
        {
            ops.Add(JsonRewriteOp.SetAtPath(
                "max_completion_tokens",
                JsonRewriteValue.FromRawJson(Encoding.UTF8.GetBytes(limit.GetRawText()))));
            AddEffect("chat.max_completion_tokens_defaulted");
        }

        // Op 9: marker strip and emptied removal.
        ops.Add(RewriteContentString);
        ops.Add(RewriteContentText);
        ops.Add(ReplaceContentNormalize);
        ops.Add(RemoveEmptiedContentParts);
        ops.Add(RemoveEmptiedMessages);

        if (facts.LossyEffects is { } lossy)
        {
            foreach (string effect in lossy)
            {
                AddEffect(effect);
            }
        }

        CopilotRequestContext normalizedContext = SubagentMarker.Apply(clientContext, facts.Marker);
        Dictionary<string, string> headers = CopilotChatRequestShaping.Headers(
            normalizedContext,
            facts.HasAssistantOrTool,
            facts.HasImage);

        return new CopilotChatPatchPlan(ops, headers, (IReadOnlyList<string>?)effects ?? Array.Empty<string>());
    }
}
