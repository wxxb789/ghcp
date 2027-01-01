using System.Globalization;
using System.Text;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.AnthropicMessagesProtocol;

/// <summary>
/// The allocation-free, fail-fast twin of the issue-collecting walk: true exactly when that walk would
/// report no issue. Only a rejected (or disputed) request pays for paths, messages and issue lists, so
/// every error body still comes from the walk. A rule changed in the walk must change here too; the
/// differential test compares the two verdicts.
/// </summary>
public sealed partial class AnthropicMessagesRequestValidator
{
    private enum ProbeContent
    {
        User,
        Assistant,
        System,
        ToolResult,
    }

    internal static bool IsValidRoot(
        JsonRewriteNode root,
        bool acceptToolReference,
        AnthropicMessagesValidationMode mode)
    {
        if (!IsNonEmptyString(root.FindProperty("model"))
            || !AreValidMessages(root.FindProperty("messages"), acceptToolReference))
        {
            return false;
        }

        JsonRewriteNode? system = root.FindProperty("system");
        if (system is not null && !IsString(system) && !AreTextBlocks(system, 0))
        {
            return false;
        }

        JsonRewriteNode? metadata = root.FindProperty("metadata");
        if (metadata is not null
            && (!IsObject(metadata) || !IsAbsentOrString(metadata.FindProperty("user_id"))))
        {
            return false;
        }

        JsonRewriteNode? maxTokens = root.FindProperty("max_tokens");
        if (maxTokens is null
                ? mode == AnthropicMessagesValidationMode.Normal
                : !TryProbeInteger(maxTokens, out double tokens) || tokens < 0)
        {
            return false;
        }

        JsonRewriteNode? topK = root.FindProperty("top_k");
        JsonRewriteNode? legacyFormat = root.FindProperty(LegacyOutputFormatKey);
        JsonRewriteNode? serviceTier = root.FindProperty("service_tier");
        return AreStopSequences(root.FindProperty("stop_sequences"))
            && IsAbsentOrBoolean(root.FindProperty("stream"))
            && IsAbsentOrInRange(root.FindProperty("temperature"), 0, 2)
            && IsAbsentOrInRange(root.FindProperty("top_p"), 0, 1)
            && (topK is null || (TryProbeInteger(topK, out double k) && k > 0))
            && AreValidTools(root.FindProperty("tools"))
            && IsValidThinking(root.FindProperty("thinking"))
            && IsValidOutputConfig(root.FindProperty("output_config"))
            && (serviceTier is null || IsOneOf(serviceTier, ServiceTierValues))
            && (legacyFormat is null
                || legacyFormat.Kind == JsonRewriteNodeKind.Null
                || IsValidOutputFormat(legacyFormat))
            && IsValidToolChoice(root, root.FindProperty("tool_choice"));
    }

    private static bool AreValidMessages(JsonRewriteNode? messages, bool acceptToolReference)
    {
        if (messages is not { Kind: JsonRewriteNodeKind.Array } || messages.Elements!.Count == 0)
        {
            return false;
        }

        foreach (JsonRewriteNode message in messages.Elements)
        {
            if (!IsObject(message))
            {
                return false;
            }

            JsonRewriteNode? role = message.FindProperty("role");
            ProbeContent kind;
            if (IsText(role, "user"))
            {
                kind = ProbeContent.User;
            }
            else if (IsText(role, "assistant"))
            {
                kind = ProbeContent.Assistant;
            }
            else if (IsText(role, "system"))
            {
                kind = ProbeContent.System;
            }
            else
            {
                return false;
            }

            if (!IsValidContent(message.FindProperty("content"), kind, acceptToolReference))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidContent(JsonRewriteNode? content, ProbeContent kind, bool acceptToolReference)
    {
        if (IsString(content))
        {
            return true;
        }

        if (content is not { Kind: JsonRewriteNodeKind.Array })
        {
            return false;
        }

        foreach (JsonRewriteNode block in content.Elements!)
        {
            if (!IsValidBlock(block, kind, acceptToolReference))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidBlock(JsonRewriteNode block, ProbeContent kind, bool acceptToolReference)
    {
        if (!IsObject(block))
        {
            return false;
        }

        JsonRewriteNode? type = block.FindProperty("type");
        if (IsText(type, "text"))
        {
            return IsString(block.FindProperty("text"));
        }

        return kind switch
        {
            ProbeContent.User => IsValidUserBlock(block, type, acceptToolReference),
            ProbeContent.Assistant => IsValidAssistantBlock(block, type, acceptToolReference),
            ProbeContent.System => IsValidSystemBlock(block, type),
            _ => IsValidToolResultContentBlock(block, type, acceptToolReference),
        };
    }

    private static bool IsValidUserBlock(JsonRewriteNode block, JsonRewriteNode? type, bool acceptToolReference)
    {
        if (IsText(type, "tool_result") || IsText(type, "mcp_tool_result"))
        {
            return IsValidToolResult(block, acceptToolReference);
        }

        if (IsText(type, "image"))
        {
            return IsValidImage(block);
        }

        if (IsText(type, "search_result"))
        {
            return IsValidSearchResult(block);
        }

        if (IsText(type, "document"))
        {
            return IsObject(block.FindProperty("source"));
        }

        return IsValidServerToolResult(block, type);
    }

    private static bool IsValidAssistantBlock(JsonRewriteNode block, JsonRewriteNode? type, bool acceptToolReference)
    {
        if (IsText(type, "thinking"))
        {
            return IsString(block.FindProperty("thinking")) && IsAbsentOrString(block.FindProperty("signature"));
        }

        if (IsText(type, "redacted_thinking"))
        {
            return IsString(block.FindProperty("data"));
        }

        if (IsText(type, "tool_use") || IsText(type, "server_tool_use"))
        {
            return IsValidToolUse(block);
        }

        if (IsText(type, "mcp_tool_use"))
        {
            return IsValidToolUse(block) && IsNonEmptyString(block.FindProperty("server_name"));
        }

        if (IsText(type, "mcp_tool_result"))
        {
            return IsValidToolResult(block, acceptToolReference);
        }

        return IsValidServerToolResult(block, type);
    }

    private static bool IsValidSystemBlock(JsonRewriteNode block, JsonRewriteNode? type)
    {
        bool addition = IsText(type, "tool_addition");
        if (!addition && !IsText(type, "tool_removal"))
        {
            return false;
        }

        JsonRewriteNode? tool = block.FindProperty("tool");
        if (!IsObject(tool)
            || !IsNonEmptyString(tool!.FindProperty("type"))
            || !IsAbsentOrNonEmptyString(tool.FindProperty("name"))
            || !IsAbsentOrNonEmptyString(tool.FindProperty("server_name")))
        {
            return false;
        }

        JsonRewriteNode? definition = addition ? block.FindProperty("definition") : null;
        return definition is null || IsObject(definition);
    }

    private static bool IsValidToolResultContentBlock(
        JsonRewriteNode block,
        JsonRewriteNode? type,
        bool acceptToolReference)
    {
        if (IsText(type, "image"))
        {
            return IsValidImage(block);
        }

        if (IsText(type, "search_result"))
        {
            return IsValidSearchResult(block);
        }

        if (IsText(type, "document"))
        {
            return IsObject(block.FindProperty("source"));
        }

        return acceptToolReference
            && IsText(type, "tool_reference")
            && IsNonEmptyString(block.FindProperty("tool_name"));
    }

    private static bool IsValidToolResult(JsonRewriteNode block, bool acceptToolReference) =>
        IsNonEmptyString(block.FindProperty("tool_use_id"))
        && IsValidContent(block.FindProperty("content"), ProbeContent.ToolResult, acceptToolReference)
        && IsAbsentOrBoolean(block.FindProperty("is_error"));

    private static bool IsValidServerToolResult(JsonRewriteNode block, JsonRewriteNode? type) =>
        IsOneOf(type, ServerToolResultTypes)
        && IsNonEmptyString(block.FindProperty("tool_use_id"))
        && block.FindProperty("content") is not null
        && IsAbsentOrBoolean(block.FindProperty("is_error"));

    private static bool IsValidToolUse(JsonRewriteNode block) =>
        IsNonEmptyString(block.FindProperty("id"))
        && IsNonEmptyString(block.FindProperty("name"))
        && IsObject(block.FindProperty("input"));

    private static bool IsValidImage(JsonRewriteNode block)
    {
        JsonRewriteNode? source = block.FindProperty("source");
        return IsObject(source)
            && IsText(source!.FindProperty("type"), "base64")
            && IsOneOf(source.FindProperty("media_type"), ImageMediaTypes)
            && IsNonEmptyString(source.FindProperty("data"));
    }

    private static bool IsValidSearchResult(JsonRewriteNode block)
    {
        JsonRewriteNode? content = block.FindProperty("content");
        return IsNonEmptyString(block.FindProperty("source"))
            && IsNonEmptyString(block.FindProperty("title"))
            && content is not null
            && AreTextBlocks(content, 1);
    }

    private static bool AreTextBlocks(JsonRewriteNode node, int minimumItems)
    {
        if (node.Kind != JsonRewriteNodeKind.Array || node.Elements!.Count < minimumItems)
        {
            return false;
        }

        foreach (JsonRewriteNode block in node.Elements!)
        {
            if (!IsObject(block)
                || !IsText(block.FindProperty("type"), "text")
                || !IsString(block.FindProperty("text")))
            {
                return false;
            }
        }

        return true;
    }

    private static bool AreStopSequences(JsonRewriteNode? node)
    {
        if (node is null)
        {
            return true;
        }

        if (node.Kind != JsonRewriteNodeKind.Array)
        {
            return false;
        }

        foreach (JsonRewriteNode element in node.Elements!)
        {
            if (!IsString(element))
            {
                return false;
            }
        }

        return true;
    }

    private static bool AreValidTools(JsonRewriteNode? tools)
    {
        if (tools is null)
        {
            return true;
        }

        if (tools.Kind != JsonRewriteNodeKind.Array)
        {
            return false;
        }

        foreach (JsonRewriteNode tool in tools.Elements!)
        {
            if (!IsValidTool(tool))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidTool(JsonRewriteNode tool)
    {
        if (!IsObject(tool))
        {
            return false;
        }

        JsonRewriteNode? type = tool.FindProperty("type");
        JsonRewriteNode? name = tool.FindProperty("name");
        JsonRewriteNode? inputSchema = tool.FindProperty("input_schema");
        if ((type is not null && type.Kind != JsonRewriteNodeKind.Null && !IsNonEmptyString(type))
            || !IsAbsentOrNonEmptyString(name)
            || !IsAbsentOrString(tool.FindProperty("description")))
        {
            return false;
        }

        if (inputSchema is not null)
        {
            if (!IsObject(inputSchema))
            {
                return false;
            }

            JsonRewriteNode? schemaType = inputSchema.FindProperty("type");
            if (schemaType is not null && !IsText(schemaType, "object"))
            {
                return false;
            }
        }

        bool isBuiltin = IsString(type) && !IsText(type, "custom");
        return isBuiltin || (inputSchema is not null && name is not null);
    }

    private static bool IsValidToolChoice(JsonRewriteNode root, JsonRewriteNode? choice)
    {
        if (choice is null)
        {
            return true;
        }

        if (!IsObject(choice))
        {
            return false;
        }

        JsonRewriteNode? type = choice.FindProperty("type");
        if (IsText(type, "auto") || IsText(type, "any") || IsText(type, "none"))
        {
            return true;
        }

        JsonRewriteNode? name = choice.FindProperty("name");
        return IsText(type, "tool") && IsNonEmptyString(name) && IsDeclaredTool(root, name!);
    }

    private static bool IsDeclaredTool(JsonRewriteNode root, JsonRewriteNode name)
    {
        if (root.FindProperty("tools") is not { Kind: JsonRewriteNodeKind.Array } tools)
        {
            return false;
        }

        foreach (JsonRewriteNode tool in tools.Elements!)
        {
            if (IsObject(tool)
                && tool.FindProperty("name") is { Kind: JsonRewriteNodeKind.StringValue } declared
                && AreSameText(declared, name))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsValidThinking(JsonRewriteNode? thinking)
    {
        if (thinking is null)
        {
            return true;
        }

        if (!IsObject(thinking))
        {
            return false;
        }

        JsonRewriteNode? type = thinking.FindProperty("type");
        if (IsText(type, "disabled") || IsText(type, "adaptive"))
        {
            return true;
        }

        return IsText(type, "enabled")
            && thinking.FindProperty("budget_tokens") is { } budget
            && TryProbeInteger(budget, out double tokens)
            && tokens > 0;
    }

    private static bool IsValidOutputConfig(JsonRewriteNode? config)
    {
        if (config is null)
        {
            return true;
        }

        if (!IsObject(config))
        {
            return false;
        }

        JsonRewriteNode? effort = config.FindProperty("effort");
        JsonRewriteNode? format = config.FindProperty("format");
        return (effort is null || effort.Kind == JsonRewriteNodeKind.Null || IsOneOf(effort, EffortValues))
            && (format is null || IsValidOutputFormat(format));
    }

    private static bool IsValidOutputFormat(JsonRewriteNode format)
    {
        if (!IsObject(format)
            || !IsText(format.FindProperty("type"), "json_schema")
            || !IsObject(format.FindProperty("schema"))
            || !IsAbsentOrNonEmptyString(format.FindProperty("name"))
            || !IsAbsentOrBoolean(format.FindProperty("strict")))
        {
            return false;
        }

        JsonRewriteNode? description = format.FindProperty("description");
        if (description is not null
            && description.Kind != JsonRewriteNodeKind.Null
            && !IsString(description))
        {
            return false;
        }

        foreach (JsonRewriteProperty property in format.Properties!)
        {
            if (property.Name is not ("type" or "schema" or "name" or "description" or "strict"))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsObject(JsonRewriteNode? node) => node is { Kind: JsonRewriteNodeKind.ObjectValue };

    private static bool IsString(JsonRewriteNode? node) => node is { Kind: JsonRewriteNodeKind.StringValue };

    private static bool IsNonEmptyString(JsonRewriteNode? node) =>
        IsString(node) && !node!.RawSpan().Span.SequenceEqual("\"\""u8);

    private static bool IsAbsentOrString(JsonRewriteNode? node) => node is null || IsString(node);

    private static bool IsAbsentOrNonEmptyString(JsonRewriteNode? node) => node is null || IsNonEmptyString(node);

    private static bool IsAbsentOrBoolean(JsonRewriteNode? node) =>
        node is null or { Kind: JsonRewriteNodeKind.True or JsonRewriteNodeKind.False };

    private static bool IsAbsentOrInRange(JsonRewriteNode? node, double minimum, double maximum) =>
        node is null || (TryProbeNumber(node, out double value) && value >= minimum && value <= maximum);

    private static bool TryProbeNumber(JsonRewriteNode node, out double value)
    {
        value = 0;
        return node.Kind == JsonRewriteNodeKind.Number
            && double.TryParse(node.RawSpan().Span, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value);
    }

    private static bool TryProbeInteger(JsonRewriteNode node, out double value) =>
        TryProbeNumber(node, out value)
        && value == Math.Truncate(value)
        && Math.Abs(value) <= MaximumSafeInteger;

    private static bool IsOneOf(JsonRewriteNode? node, string[] values)
    {
        foreach (string value in values)
        {
            if (IsText(node, value))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Compares a string node with an ASCII literal; only an escaped spelling is decoded.</summary>
    private static bool IsText(JsonRewriteNode? node, string expected)
    {
        if (!IsString(node))
        {
            return false;
        }

        ReadOnlySpan<byte> raw = node!.RawSpan().Span;
        if (!raw.Contains((byte)'\\'))
        {
            return Ascii.Equals(raw[1..^1], expected);
        }

        return node.TryGetString(out string? text) && string.Equals(text, expected, StringComparison.Ordinal);
    }

    private static bool AreSameText(JsonRewriteNode left, JsonRewriteNode right)
    {
        ReadOnlySpan<byte> leftRaw = left.RawSpan().Span;
        ReadOnlySpan<byte> rightRaw = right.RawSpan().Span;
        if (!leftRaw.Contains((byte)'\\') && !rightRaw.Contains((byte)'\\'))
        {
            return leftRaw.SequenceEqual(rightRaw);
        }

        return left.TryGetString(out string? leftText)
            && right.TryGetString(out string? rightText)
            && string.Equals(leftText, rightText, StringComparison.Ordinal);
    }
}
