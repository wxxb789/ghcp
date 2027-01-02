using System.Text;
using Ghcp.Kernel.JsonProbe;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.AnthropicMessagesProtocol;

/// <summary>
/// The allocation-free, fail-fast twin of the issue-collecting walk, on the request bytes: true exactly
/// when that walk would report no issue. Only a rejected (or disputed) request builds the tree, paths,
/// messages and issue lists, so every error body still comes from the walk. A rule changed in the walk
/// must change here too; the differential test compares the two verdicts.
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

    private static readonly byte[][] ImageMediaTypesUtf8 = Utf8Of(ImageMediaTypes);

    private static readonly byte[][] ServiceTierValuesUtf8 = Utf8Of(ServiceTierValues);

    private static readonly byte[][] ServerToolResultTypesUtf8 = Utf8Of(ServerToolResultTypes);

    private static readonly byte[][] EffortValuesUtf8 = Utf8Of(EffortValues);

    internal static bool IsValidRoot(
        JsonProbeValue root,
        bool acceptToolReference,
        AnthropicMessagesValidationMode mode)
    {
        if (!IsNonEmptyString(root.Property("model"u8))
            || !AreValidMessages(root.Property("messages"u8), acceptToolReference))
        {
            return false;
        }

        JsonProbeValue system = root.Property("system"u8);
        if (system.Exists && !system.IsString && !AreTextBlocks(system, 0))
        {
            return false;
        }

        JsonProbeValue metadata = root.Property("metadata"u8);
        if (metadata.Exists && (!metadata.IsObject || !IsAbsentOrString(metadata.Property("user_id"u8))))
        {
            return false;
        }

        JsonProbeValue maxTokens = root.Property("max_tokens"u8);
        if (!maxTokens.Exists
                ? mode == AnthropicMessagesValidationMode.Normal
                : !TryProbeInteger(maxTokens, out double tokens) || tokens < 0)
        {
            return false;
        }

        JsonProbeValue topK = root.Property("top_k"u8);
        JsonProbeValue legacyFormat = root.Property("output_format"u8);
        JsonProbeValue serviceTier = root.Property("service_tier"u8);
        return AreStopSequences(root.Property("stop_sequences"u8))
            && IsAbsentOrBoolean(root.Property("stream"u8))
            && IsAbsentOrInRange(root.Property("temperature"u8), 0, 2)
            && IsAbsentOrInRange(root.Property("top_p"u8), 0, 1)
            && (!topK.Exists || (TryProbeInteger(topK, out double k) && k > 0))
            && AreValidTools(root.Property("tools"u8))
            && IsValidThinking(root.Property("thinking"u8))
            && IsValidOutputConfig(root.Property("output_config"u8))
            && (!serviceTier.Exists || IsOneOf(serviceTier, ServiceTierValuesUtf8))
            && (!legacyFormat.Exists
                || legacyFormat.IsNull
                || IsValidOutputFormat(legacyFormat))
            && IsValidToolChoice(root, root.Property("tool_choice"u8));
    }

    /// <summary>The effort as the schema's own literal, so reading it allocates nothing.</summary>
    internal static string? ReadEffort(JsonProbeValue effort)
    {
        for (int index = 0; index < EffortValues.Length; index++)
        {
            if (effort.TextEquals(EffortValuesUtf8[index]))
            {
                return EffortValues[index];
            }
        }

        return null;
    }

    private static bool AreValidMessages(JsonProbeValue messages, bool acceptToolReference)
    {
        if (!messages.IsArray || messages.Count == 0)
        {
            return false;
        }

        foreach (JsonProbeValue message in messages.Elements())
        {
            if (!message.IsObject)
            {
                return false;
            }

            JsonProbeValue role = message.Property("role"u8);
            ProbeContent kind;
            if (role.TextEquals("user"u8))
            {
                kind = ProbeContent.User;
            }
            else if (role.TextEquals("assistant"u8))
            {
                kind = ProbeContent.Assistant;
            }
            else if (role.TextEquals("system"u8))
            {
                kind = ProbeContent.System;
            }
            else
            {
                return false;
            }

            if (!IsValidContent(message.Property("content"u8), kind, acceptToolReference))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidContent(JsonProbeValue content, ProbeContent kind, bool acceptToolReference)
    {
        if (content.IsString)
        {
            return true;
        }

        if (!content.IsArray)
        {
            return false;
        }

        foreach (JsonProbeValue block in content.Elements())
        {
            if (!IsValidBlock(block, kind, acceptToolReference))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidBlock(JsonProbeValue block, ProbeContent kind, bool acceptToolReference)
    {
        if (!block.IsObject)
        {
            return false;
        }

        JsonProbeValue type = block.Property("type"u8);
        if (type.TextEquals("text"u8))
        {
            return block.Property("text"u8).IsString;
        }

        return kind switch
        {
            ProbeContent.User => IsValidUserBlock(block, type, acceptToolReference),
            ProbeContent.Assistant => IsValidAssistantBlock(block, type, acceptToolReference),
            ProbeContent.System => IsValidSystemBlock(block, type),
            _ => IsValidToolResultContentBlock(block, type, acceptToolReference),
        };
    }

    private static bool IsValidUserBlock(JsonProbeValue block, JsonProbeValue type, bool acceptToolReference)
    {
        if (type.TextEquals("tool_result"u8) || type.TextEquals("mcp_tool_result"u8))
        {
            return IsValidToolResult(block, acceptToolReference);
        }

        if (type.TextEquals("image"u8))
        {
            return IsValidImage(block);
        }

        if (type.TextEquals("search_result"u8))
        {
            return IsValidSearchResult(block);
        }

        if (type.TextEquals("document"u8))
        {
            return block.Property("source"u8).IsObject;
        }

        return IsValidServerToolResult(block, type);
    }

    private static bool IsValidAssistantBlock(JsonProbeValue block, JsonProbeValue type, bool acceptToolReference)
    {
        if (type.TextEquals("thinking"u8))
        {
            return block.Property("thinking"u8).IsString && IsAbsentOrString(block.Property("signature"u8));
        }

        if (type.TextEquals("redacted_thinking"u8))
        {
            return block.Property("data"u8).IsString;
        }

        if (type.TextEquals("tool_use"u8) || type.TextEquals("server_tool_use"u8))
        {
            return IsValidToolUse(block);
        }

        if (type.TextEquals("mcp_tool_use"u8))
        {
            return IsValidToolUse(block) && IsNonEmptyString(block.Property("server_name"u8));
        }

        if (type.TextEquals("mcp_tool_result"u8))
        {
            return IsValidToolResult(block, acceptToolReference);
        }

        return IsValidServerToolResult(block, type);
    }

    private static bool IsValidSystemBlock(JsonProbeValue block, JsonProbeValue type)
    {
        bool addition = type.TextEquals("tool_addition"u8);
        if (!addition && !type.TextEquals("tool_removal"u8))
        {
            return false;
        }

        JsonProbeValue tool = block.Property("tool"u8);
        if (!tool.IsObject
            || !IsNonEmptyString(tool.Property("type"u8))
            || !IsAbsentOrNonEmptyString(tool.Property("name"u8))
            || !IsAbsentOrNonEmptyString(tool.Property("server_name"u8)))
        {
            return false;
        }

        JsonProbeValue definition = addition ? block.Property("definition"u8) : default;
        return !definition.Exists || definition.IsObject;
    }

    private static bool IsValidToolResultContentBlock(
        JsonProbeValue block,
        JsonProbeValue type,
        bool acceptToolReference)
    {
        if (type.TextEquals("image"u8))
        {
            return IsValidImage(block);
        }

        if (type.TextEquals("search_result"u8))
        {
            return IsValidSearchResult(block);
        }

        if (type.TextEquals("document"u8))
        {
            return block.Property("source"u8).IsObject;
        }

        return acceptToolReference
            && type.TextEquals("tool_reference"u8)
            && IsNonEmptyString(block.Property("tool_name"u8));
    }

    private static bool IsValidToolResult(JsonProbeValue block, bool acceptToolReference) =>
        IsNonEmptyString(block.Property("tool_use_id"u8))
        && IsValidContent(block.Property("content"u8), ProbeContent.ToolResult, acceptToolReference)
        && IsAbsentOrBoolean(block.Property("is_error"u8));

    private static bool IsValidServerToolResult(JsonProbeValue block, JsonProbeValue type) =>
        IsOneOf(type, ServerToolResultTypesUtf8)
        && IsNonEmptyString(block.Property("tool_use_id"u8))
        && block.Property("content"u8).Exists
        && IsAbsentOrBoolean(block.Property("is_error"u8));

    private static bool IsValidToolUse(JsonProbeValue block) =>
        IsNonEmptyString(block.Property("id"u8))
        && IsNonEmptyString(block.Property("name"u8))
        && block.Property("input"u8).IsObject;

    private static bool IsValidImage(JsonProbeValue block)
    {
        JsonProbeValue source = block.Property("source"u8);
        return source.Property("type"u8).TextEquals("base64"u8)
            && IsOneOf(source.Property("media_type"u8), ImageMediaTypesUtf8)
            && IsNonEmptyString(source.Property("data"u8));
    }

    private static bool IsValidSearchResult(JsonProbeValue block)
    {
        JsonProbeValue content = block.Property("content"u8);
        return IsNonEmptyString(block.Property("source"u8))
            && IsNonEmptyString(block.Property("title"u8))
            && content.Exists
            && AreTextBlocks(content, 1);
    }

    private static bool AreTextBlocks(JsonProbeValue node, int minimumItems)
    {
        if (!node.IsArray || node.Count < minimumItems)
        {
            return false;
        }

        foreach (JsonProbeValue block in node.Elements())
        {
            if (!block.IsObject
                || !block.Property("type"u8).TextEquals("text"u8)
                || !block.Property("text"u8).IsString)
            {
                return false;
            }
        }

        return true;
    }

    private static bool AreStopSequences(JsonProbeValue node)
    {
        if (!node.Exists)
        {
            return true;
        }

        if (!node.IsArray)
        {
            return false;
        }

        foreach (JsonProbeValue element in node.Elements())
        {
            if (!element.IsString)
            {
                return false;
            }
        }

        return true;
    }

    private static bool AreValidTools(JsonProbeValue tools)
    {
        if (!tools.Exists)
        {
            return true;
        }

        if (!tools.IsArray)
        {
            return false;
        }

        foreach (JsonProbeValue tool in tools.Elements())
        {
            if (!IsValidTool(tool))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidTool(JsonProbeValue tool)
    {
        if (!tool.IsObject)
        {
            return false;
        }

        JsonProbeValue type = tool.Property("type"u8);
        JsonProbeValue name = tool.Property("name"u8);
        JsonProbeValue inputSchema = tool.Property("input_schema"u8);
        if ((type.Exists && !type.IsNull && !IsNonEmptyString(type))
            || !IsAbsentOrNonEmptyString(name)
            || !IsAbsentOrString(tool.Property("description"u8)))
        {
            return false;
        }

        if (inputSchema.Exists)
        {
            if (!inputSchema.IsObject)
            {
                return false;
            }

            JsonProbeValue schemaType = inputSchema.Property("type"u8);
            if (schemaType.Exists && !schemaType.TextEquals("object"u8))
            {
                return false;
            }
        }

        bool isBuiltin = type.IsString && !type.TextEquals("custom"u8);
        return isBuiltin || (inputSchema.Exists && name.Exists);
    }

    private static bool IsValidToolChoice(JsonProbeValue root, JsonProbeValue choice)
    {
        if (!choice.Exists)
        {
            return true;
        }

        if (!choice.IsObject)
        {
            return false;
        }

        JsonProbeValue type = choice.Property("type"u8);
        if (type.TextEquals("auto"u8) || type.TextEquals("any"u8) || type.TextEquals("none"u8))
        {
            return true;
        }

        JsonProbeValue name = choice.Property("name"u8);
        return type.TextEquals("tool"u8) && IsNonEmptyString(name) && IsDeclaredTool(root, name);
    }

    private static bool IsDeclaredTool(JsonProbeValue root, JsonProbeValue name)
    {
        foreach (JsonProbeValue tool in root.Property("tools"u8).Elements())
        {
            if (tool.Property("name"u8).SameText(name))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsValidThinking(JsonProbeValue thinking)
    {
        if (!thinking.Exists)
        {
            return true;
        }

        if (!thinking.IsObject)
        {
            return false;
        }

        JsonProbeValue type = thinking.Property("type"u8);
        if (type.TextEquals("disabled"u8) || type.TextEquals("adaptive"u8))
        {
            return true;
        }

        return type.TextEquals("enabled"u8)
            && TryProbeInteger(thinking.Property("budget_tokens"u8), out double tokens)
            && tokens > 0;
    }

    private static bool IsValidOutputConfig(JsonProbeValue config)
    {
        if (!config.Exists)
        {
            return true;
        }

        if (!config.IsObject)
        {
            return false;
        }

        JsonProbeValue effort = config.Property("effort"u8);
        JsonProbeValue format = config.Property("format"u8);
        return (!effort.Exists || effort.IsNull || IsOneOf(effort, EffortValuesUtf8))
            && (!format.Exists || IsValidOutputFormat(format));
    }

    private static bool IsValidOutputFormat(JsonProbeValue format)
    {
        if (!format.IsObject
            || !format.Property("type"u8).TextEquals("json_schema"u8)
            || !format.Property("schema"u8).IsObject
            || !IsAbsentOrNonEmptyString(format.Property("name"u8))
            || !IsAbsentOrBoolean(format.Property("strict"u8)))
        {
            return false;
        }

        JsonProbeValue description = format.Property("description"u8);
        if (description.Exists && !description.IsNull && !description.IsString)
        {
            return false;
        }

        foreach (JsonProbeProperty property in format.Properties())
        {
            if (!property.NameIs("type"u8)
                && !property.NameIs("schema"u8)
                && !property.NameIs("name"u8)
                && !property.NameIs("description"u8)
                && !property.NameIs("strict"u8))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsNonEmptyString(JsonProbeValue node) => node.IsNonEmptyString;

    private static bool IsAbsentOrString(JsonProbeValue node) => !node.Exists || node.IsString;

    private static bool IsAbsentOrNonEmptyString(JsonProbeValue node) => !node.Exists || node.IsNonEmptyString;

    private static bool IsAbsentOrBoolean(JsonProbeValue node) => !node.Exists || node.IsBoolean;

    private static bool IsAbsentOrInRange(JsonProbeValue node, double minimum, double maximum) =>
        !node.Exists || (TryProbeNumber(node, out double value) && value >= minimum && value <= maximum);

    private static bool TryProbeNumber(JsonProbeValue node, out double value) =>
        node.TryGetNumber(out value) && double.IsFinite(value);

    private static bool TryProbeInteger(JsonProbeValue node, out double value) =>
        TryProbeNumber(node, out value)
        && value == Math.Truncate(value)
        && Math.Abs(value) <= MaximumSafeInteger;

    private static bool IsOneOf(JsonProbeValue node, byte[][] values)
    {
        foreach (byte[] value in values)
        {
            if (node.TextEquals(value))
            {
                return true;
            }
        }

        return false;
    }

    private static byte[][] Utf8Of(string[] values) => Array.ConvertAll(values, Encoding.UTF8.GetBytes);
}
