using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.OpenAiResponsesProtocol;

public sealed partial class OpenAiResponsesRequestValidator
{
    private static void ValidateRoot(
        JsonRewriteNode root,
        IssueBuffer issues,
        bool inputTokensMode,
        bool useFunctionApplyPatch)
    {
        if (root.FindProperty("background") is { } background)
        {
            ValidateBoolean(background, ["background"], required: false, issues, nullable: true);
        }

        if (inputTokensMode)
        {
            ValidateString(root.FindProperty("model"), ["model"], required: false, minLength1: true, issues, nullable: true);
        }
        else
        {
            ValidateString(root.FindProperty("model"), ["model"], required: true, minLength1: true, issues);
        }

        ValidateString(root.FindProperty("instructions"), ["instructions"], required: false, minLength1: false, issues, nullable: true);
        ValidateInput(root, issues);
        ValidateConversation(root, issues);
        ValidateString(root.FindProperty("previous_response_id"), ["previous_response_id"], required: false, minLength1: false, issues, nullable: true);
        ValidateTools(root, issues);
        ValidateToolChoice(root, issues);
        ValidateNumber(root.FindProperty("temperature"), ["temperature"], required: false, minimum: 0, maximum: 2, issues, nullable: true);
        ValidateNumber(root.FindProperty("top_p"), ["top_p"], required: false, minimum: 0, maximum: 1, issues, nullable: true);
        ValidateNonNegativeInteger(root.FindProperty("max_output_tokens"), ["max_output_tokens"], required: false, issues, nullable: true);
        ValidateNonNegativeInteger(root.FindProperty("max_tool_calls"), ["max_tool_calls"], required: false, issues, nullable: true);
        if (root.FindProperty("metadata") is { } metadata)
        {
            ValidateRecordOfString(metadata, ["metadata"], nullable: true, issues);
        }
        if (root.FindProperty("stream") is { } stream)
        {
            ValidateBoolean(stream, ["stream"], required: false, issues, nullable: true);
        }

        ValidateStreamOptions(root, issues);
        ValidateString(root.FindProperty("safety_identifier"), ["safety_identifier"], required: false, minLength1: false, issues, nullable: true);
        ValidateString(root.FindProperty("prompt_cache_key"), ["prompt_cache_key"], required: false, minLength1: false, issues, nullable: true);
        ValidatePromptCacheOptions(root, issues);
        ValidateEnum(root.FindProperty("prompt_cache_retention"), ["prompt_cache_retention"], PromptCacheRetentionValues, required: false, issues, nullable: true);
        ValidateEnum(root.FindProperty("truncation"), ["truncation"], TruncationValues, required: false, issues, nullable: true);
        if (root.FindProperty("parallel_tool_calls") is { } parallelToolCalls)
        {
            ValidateBoolean(parallelToolCalls, ["parallel_tool_calls"], required: false, issues, nullable: true);
        }

        if (root.FindProperty("store") is { } store)
        {
            ValidateBoolean(store, ["store"], required: false, issues, nullable: true);
        }

        ValidateString(root.FindProperty("user"), ["user"], required: false, minLength1: false, issues, nullable: true);
        ValidatePrompt(root, issues);
        ValidateTextConfig(root, issues);
        ValidateReasoning(root, issues);
        ValidateContextManagement(root, issues);
        ValidateInclude(root, issues);
        ValidateEnum(root.FindProperty("service_tier"), ["service_tier"], ServiceTierValues, required: false, issues, nullable: true);

        if (issues.HasAborted)
        {
            return;
        }

        if (root.FindProperty("top_k") is not null)
        {
            AddIssue(
                issues,
                ["top_k"],
                "custom",
                "top_k is not supported by the OpenAI Responses API");
        }

        if (IsTruthy(root.FindProperty("previous_response_id"))
            && IsTruthy(root.FindProperty("conversation")))
        {
            AddIssue(
                issues,
                ["previous_response_id"],
                "custom",
                "previous_response_id cannot be used together with conversation");
        }

        ValidateToolChoiceReference(root, issues, useFunctionApplyPatch);
    }

    private static void ValidateToolChoiceReference(
        JsonRewriteNode root,
        IssueBuffer issues,
        bool useFunctionApplyPatch)
    {
        JsonRewriteNode? toolChoice = root.FindProperty("tool_choice");
        if (toolChoice is not { Kind: JsonRewriteNodeKind.ObjectValue }
            || GetString(toolChoice, "name") is not { } choiceName
            || root.FindProperty("tools") is not { Kind: JsonRewriteNodeKind.Array } tools)
        {
            return;
        }

        string? choiceType = GetString(toolChoice, "type");
        bool hasDeclaredTool = false;
        foreach (JsonRewriteNode tool in tools.Elements!)
        {
            if (tool.Kind != JsonRewriteNodeKind.ObjectValue
                || GetString(tool, "name") != choiceName)
            {
                continue;
            }

            string? toolType = GetString(tool, "type");
            if (choiceType == "custom")
            {
                hasDeclaredTool = toolType == "custom";
            }
            else
            {
                hasDeclaredTool = toolType == "function"
                    || (useFunctionApplyPatch && toolType == "custom" && choiceName == "apply_patch");
            }

            if (hasDeclaredTool)
            {
                break;
            }
        }

        if (!hasDeclaredTool)
        {
            AddIssue(
                issues,
                ["tool_choice", "name"],
                "custom",
                choiceType == "custom"
                    ? "tool_choice.name must reference a declared custom tool"
                    : "tool_choice.name must reference a declared function tool");
        }
    }

    private static void ValidateInput(JsonRewriteNode root, IssueBuffer issues)
    {
        if (root.FindProperty("input") is not { } input)
        {
            return;
        }

        ValidateUnion(
            input,
            ["input"],
            issues,
            (candidate, path, local) => ValidateString(candidate, path, required: true, minLength1: false, local),
            (candidate, path, local) => ValidateArray(
                candidate,
                path,
                required: true,
                local,
                (element, index, elementIssues) =>
                    ValidateInputItemUnion(element, Append(path, index), elementIssues)),
            ValidateNullLiteral);
    }

    private static void ValidateConversation(JsonRewriteNode root, IssueBuffer issues)
    {
        if (root.FindProperty("conversation") is not { } conversation || conversation.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        ValidateUnion(
            conversation,
            ["conversation"],
            issues,
            (candidate, path, local) => ValidateString(candidate, path, required: true, minLength1: true, local),
            (candidate, path, local) => ValidateObject(candidate, path, required: true, local, (value, valuePath, valueIssues) =>
                ValidateString(value.FindProperty("id"), Append(valuePath, "id"), required: true, minLength1: true, valueIssues)));
    }

    private static void ValidateTools(JsonRewriteNode root, IssueBuffer issues)
    {
        if (root.FindProperty("tools") is not { } tools || tools.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        ValidateArray(
            tools,
            ["tools"],
            required: true,
            issues,
            (element, index, elementIssues) =>
                ValidateToolUnion(element, ["tools", index], elementIssues));
    }

    private static void ValidateToolChoice(JsonRewriteNode root, IssueBuffer issues)
    {
        if (root.FindProperty("tool_choice") is not { } toolChoice || toolChoice.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        ValidateToolChoiceUnion(toolChoice, ["tool_choice"], issues);
    }

    private static void ValidateStreamOptions(JsonRewriteNode root, IssueBuffer issues)
    {
        if (root.FindProperty("stream_options") is not { } options || options.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        ValidateObject(options, ["stream_options"], required: true, issues, (value, path, local) =>
            ValidateBoolean(value.FindProperty("include_obfuscation"), Append(path, "include_obfuscation"), required: false, local, nullable: true));
    }

    private static void ValidatePromptCacheOptions(JsonRewriteNode root, IssueBuffer issues)
    {
        if (root.FindProperty("prompt_cache_options") is not { } options || options.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        ValidateObject(options, ["prompt_cache_options"], required: true, issues, (value, path, local) =>
        {
            if (value.FindProperty("mode") is not null)
            {
                ValidateEnum(value.FindProperty("mode"), Append(path, "mode"), PromptCacheModeValues, required: false, local);
            }

            if (value.FindProperty("ttl") is not null)
            {
                ValidateLiteral(value.FindProperty("ttl"), Append(path, "ttl"), "30m", local);
            }
        });
    }

    private static void ValidatePrompt(JsonRewriteNode root, IssueBuffer issues)
    {
        if (root.FindProperty("prompt") is not { } prompt || prompt.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        ValidateObject(prompt, ["prompt"], required: true, issues, (value, path, local) =>
        {
            ValidateString(value.FindProperty("id"), Append(path, "id"), required: true, minLength1: true, local);
            if (value.FindProperty("variables") is { } variables)
            {
                ValidateRecordOfUnknown(variables, Append(path, "variables"), nullable: false, local);
            }

            ValidateString(value.FindProperty("version"), Append(path, "version"), required: false, minLength1: true, local);
        });
    }

    private static void ValidateTextConfig(JsonRewriteNode root, IssueBuffer issues)
    {
        if (root.FindProperty("text") is not { } text || text.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        ValidateObject(text, ["text"], required: true, issues, (value, path, local) =>
        {
            if (value.FindProperty("format") is { } format && format.Kind != JsonRewriteNodeKind.Null)
            {
                ValidateUnion(
                    format,
                    Append(path, "format"),
                    local,
                    ValidateTextFormatText,
                    ValidateTextFormatJsonObject,
                    ValidateTextFormatJsonSchema);
            }

            ValidateEnum(value.FindProperty("verbosity"), Append(path, "verbosity"), TextVerbosityValues, required: false, local, nullable: true);
        });
    }

    private static void ValidateTextFormatText(JsonRewriteNode? node, IReadOnlyList<object> path, IssueBuffer issues) =>
        ValidateObject(node, path, required: true, issues, (value, valuePath, local) =>
            ValidateLiteral(value.FindProperty("type"), Append(valuePath, "type"), "text", local));

    private static void ValidateTextFormatJsonObject(JsonRewriteNode? node, IReadOnlyList<object> path, IssueBuffer issues) =>
        ValidateObject(node, path, required: true, issues, (value, valuePath, local) =>
            ValidateLiteral(value.FindProperty("type"), Append(valuePath, "type"), "json_object", local));

    private static void ValidateTextFormatJsonSchema(JsonRewriteNode? node, IReadOnlyList<object> path, IssueBuffer issues) =>
        ValidateObject(node, path, required: true, issues, (value, valuePath, local) =>
        {
            ValidateLiteral(value.FindProperty("type"), Append(valuePath, "type"), "json_schema", local);
            ValidateString(value.FindProperty("name"), Append(valuePath, "name"), required: true, minLength1: true, local);
            ValidateJsonObject(value.FindProperty("schema"), Append(valuePath, "schema"), nullable: false, local);
            ValidateString(value.FindProperty("description"), Append(valuePath, "description"), required: false, minLength1: false, local, nullable: true);
            ValidateBoolean(value.FindProperty("strict"), Append(valuePath, "strict"), required: false, local);
        });

    private static void ValidateReasoning(JsonRewriteNode root, IssueBuffer issues)
    {
        if (root.FindProperty("reasoning") is not { } reasoning || reasoning.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        ValidateObject(reasoning, ["reasoning"], required: true, issues, (value, path, local) =>
        {
            ValidateEnum(value.FindProperty("effort"), Append(path, "effort"), ReasoningEffortValues, required: false, local, nullable: true);
            ValidateEnum(value.FindProperty("generate_summary"), Append(path, "generate_summary"), ReasoningSummaryValues, required: false, local, nullable: true);
            ValidateEnum(value.FindProperty("summary"), Append(path, "summary"), ReasoningSummaryValues, required: false, local, nullable: true);
        });
    }

    private static void ValidateContextManagement(JsonRewriteNode root, IssueBuffer issues)
    {
        if (root.FindProperty("context_management") is not { } contextManagement
            || contextManagement.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        ValidateArray(
            contextManagement,
            ["context_management"],
            required: true,
            issues,
            (element, index, elementIssues) =>
                ValidateObject(element, ["context_management", index], required: true, elementIssues, (value, path, local) =>
                {
                    ValidateLiteral(value.FindProperty("type"), Append(path, "type"), "compaction", local);
                    ValidateNonNegativeInteger(value.FindProperty("compact_threshold"), Append(path, "compact_threshold"), required: true, local);
                }));
    }

    private static void ValidateInclude(JsonRewriteNode root, IssueBuffer issues)
    {
        if (root.FindProperty("include") is not { } include || include.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        ValidateArray(
            include,
            ["include"],
            required: true,
            issues,
            (element, index, elementIssues) =>
                ValidateString(element, ["include", index], required: true, minLength1: true, elementIssues));
    }
}
