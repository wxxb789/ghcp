using System.Globalization;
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
    private const string EphemeralCacheControl = "{\"type\":\"ephemeral\"}";
    private const string StreamIncludeUsage = "{\"include_usage\":true}";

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
        "reasoning_effort",
        "thinking_budget",
        "stream_options",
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
        "reasoning_effort",
        "thinking_budget",
        "stream_options",
    ];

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

        JsonRewriteNode root = facts.Root;
        var ops = new List<JsonRewriteOp>();
        var effects = new List<string>();
        var effectSet = new HashSet<string>(StringComparer.Ordinal);
        void AddEffect(string effect)
        {
            if (effectSet.Add(effect))
            {
                effects.Add(effect);
            }
        }

        if (resolution.Changed)
        {
            ops.Add(JsonRewriteOp.SetAtPath("model", JsonRewriteValue.Text(resolution.ResolvedModel)));
        }

        JsonRewriteNode? maxTokens = root.FindProperty(OpenAiChatRequestValidator.LegacyMaxTokensKey);
        JsonRewriteNode? maxCompletionTokens = root.FindProperty("max_completion_tokens");
        bool currentMaxPresent = IsNonNull(maxCompletionTokens);
        bool clientMaxTokensNonNull = IsNonNull(maxTokens);
        bool hasEffectiveMaxTokens = currentMaxPresent || clientMaxTokensNonNull;

        // Op 0: legacy upgrade.
        if (clientMaxTokensNonNull)
        {
            AddEffect("deprecated_field_upgraded:max_tokens");
            ops.Add(currentMaxPresent
                ? JsonRewriteOp.RemoveAtPath(OpenAiChatRequestValidator.LegacyMaxTokensKey, JsonPatchPredicate.CurrentSpellingPresent)
                : JsonRewriteOp.RenameKey(OpenAiChatRequestValidator.LegacyMaxTokensKey, "max_completion_tokens"));
        }

        if (root.FindPropertyEntry("prompt_cache_retention") is { } retention)
        {
            if (retention.Value.Kind != JsonRewriteNodeKind.Null)
            {
                AddEffect("lossy_field_ignored:prompt_cache_retention");
            }

            ops.Add(JsonRewriteOp.RemoveAtPath("prompt_cache_retention"));
        }

        JsonRewriteNode? functions = root.FindProperty("functions");
        JsonRewriteNode? tools = root.FindProperty("tools");
        bool currentToolsPresent = IsNonNull(tools);
        if (IsNonNull(functions))
        {
            AddEffect("deprecated_field_upgraded:functions");
            if (currentToolsPresent)
            {
                ops.Add(JsonRewriteOp.RemoveAtPath("functions"));
            }
            else
            {
                ops.Add(JsonRewriteOp.RenameKey("functions", "tools"));
                ops.Add(JsonRewriteOp.ReplaceSubtree("tools", JsonSubtreeProducer.ChatLegacyFunctionsToTools));
            }
        }

        JsonRewriteNode? legacyFunctionCall = root.FindProperty("function_call");
        JsonRewriteNode? toolChoice = root.FindProperty("tool_choice");
        bool currentToolChoicePresent = IsNonNull(toolChoice);
        if (IsNonNull(legacyFunctionCall))
        {
            AddEffect("deprecated_field_upgraded:function_call");
            if (currentToolChoicePresent)
            {
                ops.Add(JsonRewriteOp.RemoveAtPath("function_call"));
            }
            else
            {
                ops.Add(JsonRewriteOp.RenameKey("function_call", "tool_choice"));
                ops.Add(JsonRewriteOp.ReplaceSubtree("tool_choice", JsonSubtreeProducer.ChatLegacyFunctionCallToToolChoice));
            }
        }

        JsonRewriteNode messages = root.FindProperty("messages")!;
        for (int index = 0; index < messages.Elements!.Count; index++)
        {
            JsonRewriteNode message = messages.Elements[index];
            if (message.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                continue;
            }

            string? role = GetString(message, "role");
            if (role == "assistant" && message.FindProperty("function_call") is { Kind: JsonRewriteNodeKind.ObjectValue } functionCall)
            {
                _ = functionCall;
                AddEffect("deprecated_field_upgraded:messages[*].function_call");
                bool hasCurrentCalls = IsNonNull(message.FindProperty("tool_calls"));
                if (hasCurrentCalls)
                {
                    ops.Add(JsonRewriteOp.RemoveAtPath($"messages[{index}].function_call"));
                }
                else
                {
                    ops.Add(JsonRewriteOp.ReplaceSubtree($"messages[{index}]", JsonSubtreeProducer.ChatLegacyFunctionMessage));
                }
            }

            if (role == "function")
            {
                AddEffect("deprecated_field_upgraded:messages[*].role");
                ops.Add(JsonRewriteOp.ReplaceSubtree($"messages[{index}]", JsonSubtreeProducer.ChatLegacyFunctionMessage));
            }
        }

        // Op 1: top-level allowlist, then null removal.
        ops.Add(JsonRewriteOp.ProjectObject(string.Empty, Allowlist));
        foreach (string key in NullableRemovedKeys)
        {
            ops.Add(JsonRewriteOp.RemoveAtPath(key, JsonPatchPredicate.Null));
        }

        // Op 2: message projection, content normalization and content part projection.
        ops.Add(JsonRewriteOp.ProjectObject("messages[*]", "role", "content", "tool_calls", "tool_call_id"));
        ops.Add(JsonRewriteOp.RemoveAtPath("messages[*].tool_calls", JsonPatchPredicate.ChatEmptyToolCalls));
        for (int index = 0; index < messages.Elements.Count; index++)
        {
            JsonRewriteNode message = messages.Elements[index];
            if (message.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                continue;
            }

            string? role = GetString(message, "role");
            if (role != "tool" && role != "function"
                && message.FindPropertyEntry("tool_call_id") is { Value.Kind: not JsonRewriteNodeKind.Null })
            {
                ops.Add(JsonRewriteOp.RemoveAtPath($"messages[{index}].tool_call_id"));
            }
        }

        ops.Add(JsonRewriteOp.ReplaceSubtree("messages[*].content", JsonSubtreeProducer.ChatMessageContentNormalize));
        ops.Add(JsonRewriteOp.ProjectObject("messages[*].content[*]", "type", "text", "image_url"));
        ops.Add(JsonRewriteOp.ProjectObject("messages[*].content[*].image_url", "url", "detail"));

        // Op 3: tool_calls projection.
        ops.Add(JsonRewriteOp.ProjectObject("messages[*].tool_calls[*]", "id", "type", "function"));
        ops.Add(JsonRewriteOp.ProjectObject("messages[*].tool_calls[*].function", "name", "arguments"));

        // Op 4: stop, tool and tool_choice normalization.
        ops.Add(JsonRewriteOp.ReplaceSubtree("stop", JsonSubtreeProducer.ChatStopToArray));
        ops.Add(JsonRewriteOp.ReplaceSubtree("tools[*]", JsonSubtreeProducer.ChatToolNormalize));
        ops.Add(JsonRewriteOp.ReplaceSubtree("tool_choice", JsonSubtreeProducer.ChatToolChoiceNormalize));
        ops.Add(JsonRewriteOp.ProjectObject("response_format", "type"));

        // Op 5: thinking profile.
        JsonRewriteNode? thinkingBudget = root.FindProperty("thinking_budget");
        bool claudeProfile = resolution.ResolvedModel.StartsWith("claude", StringComparison.Ordinal);
        if (IsNonNull(thinkingBudget) && thinkingBudget!.TryGetNumber(out double budget))
        {
            JsonRewriteNode? effortNode = root.FindProperty("reasoning_effort");
            string effort = IsNonNull(effortNode) && effortNode!.TryGetString(out string? explicitEffort) && explicitEffort is not null
                ? explicitEffort
                : budget <= 8000 ? "low" : budget <= 24000 ? "medium" : "high";
            ops.Add(JsonRewriteOp.SetAtPath("reasoning_effort", JsonRewriteValue.Text(effort)));
            if (!claudeProfile)
            {
                ops.Add(JsonRewriteOp.RemoveAtPath("thinking_budget"));
            }
        }

        // Op 6: stream_options.
        bool streamTrue = root.FindProperty("stream") is { Kind: JsonRewriteNodeKind.True };
        if (streamTrue)
        {
            ops.Add(JsonRewriteOp.SetAtPath("stream_options", JsonRewriteValue.FromRawJson(StreamIncludeUsage)));
        }
        else
        {
            ops.Add(JsonRewriteOp.RemoveAtPath("stream_options"));
        }

        if (root.FindProperty("stream_options") is { Kind: not JsonRewriteNodeKind.Null })
        {
            AddEffect("lossy_field_ignored:stream_options");
        }

        // Op 7: cache checkpoints over the post-removal sequence.
        if (facts.FirstSystemOrDeveloperIndex is { } firstSystemLike)
        {
            ops.Add(JsonRewriteOp.SetAtPath(
                $"messages[{firstSystemLike}].copilot_cache_control",
                JsonRewriteValue.FromRawJson(EphemeralCacheControl)));
        }

        if (facts.LastToolIndex is { } lastTool)
        {
            ops.Add(JsonRewriteOp.SetAtPath(
                $"tools[{lastTool}].copilot_cache_control",
                JsonRewriteValue.FromRawJson(EphemeralCacheControl)));
        }

        if (facts.LastNonUserIndex is { } lastNonUser)
        {
            ops.Add(JsonRewriteOp.SetAtPath(
                $"messages[{lastNonUser}].copilot_cache_control",
                JsonRewriteValue.FromRawJson(EphemeralCacheControl)));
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
        ops.Add(JsonRewriteOp.RewriteString("messages[*].content", JsonStringTransform.SubagentMarkerStrip));
        ops.Add(JsonRewriteOp.RewriteString("messages[*].content[*].text", JsonStringTransform.SubagentMarkerStrip));
        ops.Add(JsonRewriteOp.ReplaceSubtree("messages[*].content", JsonSubtreeProducer.ChatMessageContentNormalize));
        ops.Add(JsonRewriteOp.RemoveArrayElementsWhere("messages[*].content", JsonPatchPredicate.SubagentMarkerEmptied));
        ops.Add(JsonRewriteOp.RemoveArrayElementsWhere("messages", JsonPatchPredicate.SubagentMarkerEmptied));

        CollectLossyEffects(root, messages, AddEffect);

        CopilotRequestContext normalizedContext = SubagentMarker.Apply(clientContext, facts.Marker);
        Dictionary<string, string> headers = InitiatorResolution.BuildChatHeaders(
            normalizedContext,
            facts.HasAssistantOrTool,
            facts.HasImage);

        return new CopilotChatPatchPlan(ops, headers, effects);
    }

    private static bool IsNonNull(JsonRewriteNode? node) =>
        node is not null && node.Kind != JsonRewriteNodeKind.Null;

    private static string? GetString(JsonRewriteNode node, string name) =>
        node.FindProperty(name) is { Kind: JsonRewriteNodeKind.StringValue } value
        && value.TryGetString(out string? text)
            ? text
            : null;

    private static void CollectLossyEffects(JsonRewriteNode root, JsonRewriteNode messages, Action<string> addEffect)
    {
        foreach (JsonRewriteProperty property in root.Properties!)
        {
            if (Array.IndexOf(Allowlist, property.Name) >= 0
                || property.Name == OpenAiChatRequestValidator.LegacyMaxTokensKey || property.Name is "functions" or "function_call" or "prompt_cache_retention" or "stream_options")
            {
                continue;
            }

            if (property.Value.Kind != JsonRewriteNodeKind.Null)
            {
                addEffect("lossy_field_ignored:" + property.Name);
            }
        }

        foreach (JsonRewriteNode message in messages.Elements!)
        {
            if (message.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                continue;
            }

            string? role = GetString(message, "role");
            foreach (JsonRewriteProperty property in message.Properties!)
            {
                if (property.Value.Kind == JsonRewriteNodeKind.Null)
                {
                    continue;
                }

                switch (property.Name)
                {
                    case "role":
                    case "content":
                    case "tool_calls":
                        if (property.Name == "tool_calls")
                        {
                            CollectToolCallLossy(property.Value, addEffect);
                        }

                        break;
                    case "tool_call_id":
                        if (role != "tool")
                        {
                            addEffect("lossy_field_ignored:messages[*].tool_call_id");
                        }

                        break;
                    case "name":
                        if (role != "function")
                        {
                            addEffect("lossy_field_ignored:messages[*].name");
                        }

                        break;
                    case "function_call":
                        if (role != "assistant")
                        {
                            addEffect("lossy_field_ignored:messages[*].function_call");
                        }

                        break;
                    default:
                        addEffect($"lossy_field_ignored:messages[*].{property.Name}");
                        break;
                }
            }

            if (message.FindProperty("content") is { Kind: JsonRewriteNodeKind.Array } content)
            {
                foreach (JsonRewriteNode part in content.Elements!)
                {
                    if (part.Kind != JsonRewriteNodeKind.ObjectValue)
                    {
                        continue;
                    }

                    foreach (JsonRewriteProperty property in part.Properties!)
                    {
                        if (property.Name is "type" or "text" or "image_url" || property.Value.Kind == JsonRewriteNodeKind.Null)
                        {
                            continue;
                        }

                        addEffect($"lossy_field_ignored:messages[*].content[*].{property.Name}");
                    }

                    if (part.FindProperty("image_url") is { Kind: JsonRewriteNodeKind.ObjectValue } image)
                    {
                        foreach (JsonRewriteProperty property in image.Properties!)
                        {
                            if (property.Name is "url" or "detail" || property.Value.Kind == JsonRewriteNodeKind.Null)
                            {
                                continue;
                            }

                            addEffect($"lossy_field_ignored:messages[*].content[*].image_url.{property.Name}");
                        }
                    }
                }
            }
        }

        CollectToolLossy(root.FindProperty("tools"), addEffect);
        CollectLegacyFunctionLossy(root.FindProperty("functions"), addEffect);

        if (root.FindProperty("response_format") is { Kind: JsonRewriteNodeKind.ObjectValue } responseFormat)
        {
            foreach (JsonRewriteProperty property in responseFormat.Properties!)
            {
                if (property.Name != "type" && property.Value.Kind != JsonRewriteNodeKind.Null)
                {
                    addEffect($"lossy_field_ignored:response_format.{property.Name}");
                }
            }
        }
    }

    private static void CollectToolCallLossy(JsonRewriteNode toolCalls, Action<string> addEffect)
    {
        if (toolCalls.Kind != JsonRewriteNodeKind.Array)
        {
            return;
        }

        foreach (JsonRewriteNode toolCall in toolCalls.Elements!)
        {
            if (toolCall.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                continue;
            }

            foreach (JsonRewriteProperty property in toolCall.Properties!)
            {
                if (property.Name is not ("id" or "type" or "function") && property.Value.Kind != JsonRewriteNodeKind.Null)
                {
                    addEffect($"lossy_field_ignored:messages[*].tool_calls[*].{property.Name}");
                }
            }

            if (toolCall.FindProperty("function") is { Kind: JsonRewriteNodeKind.ObjectValue } function)
            {
                foreach (JsonRewriteProperty property in function.Properties!)
                {
                    if (property.Name is not ("name" or "arguments") && property.Value.Kind != JsonRewriteNodeKind.Null)
                    {
                        addEffect($"lossy_field_ignored:messages[*].tool_calls[*].function.{property.Name}");
                    }
                }
            }
        }
    }

    private static void CollectToolLossy(JsonRewriteNode? tools, Action<string> addEffect)
    {
        if (tools is not { Kind: JsonRewriteNodeKind.Array })
        {
            return;
        }

        foreach (JsonRewriteNode tool in tools.Elements!)
        {
            if (tool.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                continue;
            }

            foreach (JsonRewriteProperty property in tool.Properties!)
            {
                if (property.Name is not ("type" or "function") && property.Value.Kind != JsonRewriteNodeKind.Null)
                {
                    addEffect($"lossy_field_ignored:tools[*].{property.Name}");
                }
            }

            if (tool.FindProperty("function") is { Kind: JsonRewriteNodeKind.ObjectValue } function)
            {
                foreach (JsonRewriteProperty property in function.Properties!)
                {
                    if (property.Name is not ("name" or "description" or "parameters") && property.Value.Kind != JsonRewriteNodeKind.Null)
                    {
                        addEffect($"lossy_field_ignored:tools[*].function.{property.Name}");
                    }
                }
            }
        }
    }

    private static void CollectLegacyFunctionLossy(JsonRewriteNode? functions, Action<string> addEffect)
    {
        if (functions is not { Kind: JsonRewriteNodeKind.Array })
        {
            return;
        }

        foreach (JsonRewriteNode function in functions.Elements!)
        {
            if (function.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                continue;
            }

            foreach (JsonRewriteProperty property in function.Properties!)
            {
                if (property.Name is not ("name" or "description" or "parameters") && property.Value.Kind != JsonRewriteNodeKind.Null)
                {
                    addEffect($"lossy_field_ignored:functions[*].{property.Name}");
                }
            }
        }
    }
}
