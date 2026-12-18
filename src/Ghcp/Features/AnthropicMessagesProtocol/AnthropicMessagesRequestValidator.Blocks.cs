using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.AnthropicMessagesProtocol;

public sealed partial class AnthropicMessagesRequestValidator
{
    private static void ValidateMessages(JsonRewriteNode root, List<Issue> issues, bool acceptToolReference)
    {
        JsonRewriteNode? messages = root.FindProperty("messages");
        ValidateArray(
            messages,
            ["messages"],
            required: true,
            minimumItems: 1,
            issues,
            (element, index, elementIssues) =>
                ValidateUnion(
                    element,
                    ["messages", index],
                    elementIssues,
                    (candidate, path, local) => ValidateUserMessage(candidate, path, local, acceptToolReference),
                    (candidate, path, local) => ValidateAssistantMessage(candidate, path, local, acceptToolReference),
                    (candidate, path, local) => ValidateSystemMessage(candidate, path, local, acceptToolReference)));
    }

    private static void ValidateUserMessage(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        List<Issue> issues,
        bool acceptToolReference)
    {
        ValidateObject(
            node,
            path,
            required: true,
            issues,
            (message, messagePath) =>
            {
                ValidateLiteral(message.FindProperty("role"), Append(messagePath, "role"), "user", issues);
                ValidateMessageContent(
                    message.FindProperty("content"),
                    Append(messagePath, "content"),
                    issues,
                    (block, blockPath, local) =>
                        ValidateBlockUnion(
                            block,
                            blockPath,
                            local,
                            [
                                (n, p, l) => ValidateTextBlock(n, p, l),
                                (n, p, l) => ValidateImageBlock(n, p, l),
                                (n, p, l) => ValidateSearchResultBlock(n, p, l),
                                (n, p, l) => ValidateToolResultBlock(n, p, l, "tool_result", acceptToolReference),
                                (n, p, l) => ValidateToolResultBlock(n, p, l, "mcp_tool_result", acceptToolReference),
                                (n, p, l) => ValidateServerToolResultBlock(n, p, l),
                                (n, p, l) => ValidateDocumentBlock(n, p, l),
                            ]));
            });
    }

    private static void ValidateAssistantMessage(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        List<Issue> issues,
        bool acceptToolReference)
    {
        ValidateObject(
            node,
            path,
            required: true,
            issues,
            (message, messagePath) =>
            {
                ValidateLiteral(message.FindProperty("role"), Append(messagePath, "role"), "assistant", issues);
                ValidateMessageContent(
                    message.FindProperty("content"),
                    Append(messagePath, "content"),
                    issues,
                    (block, blockPath, local) =>
                        ValidateBlockUnion(
                            block,
                            blockPath,
                            local,
                            [
                                (n, p, l) => ValidateTextBlock(n, p, l),
                                (n, p, l) => ValidateThinkingBlock(n, p, l),
                                (n, p, l) => ValidateRedactedThinkingBlock(n, p, l),
                                (n, p, l) => ValidateToolUseBlock(n, p, l, "tool_use"),
                                (n, p, l) => ValidateToolUseBlock(n, p, l, "server_tool_use"),
                                (n, p, l) => ValidateMcpToolUseBlock(n, p, l),
                                (n, p, l) => ValidateToolResultBlock(n, p, l, "mcp_tool_result", acceptToolReference),
                                (n, p, l) => ValidateServerToolResultBlock(n, p, l),
                            ]));
            });
    }

    private static void ValidateSystemMessage(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        List<Issue> issues,
        bool acceptToolReference)
    {
        _ = acceptToolReference;
        ValidateObject(
            node,
            path,
            required: true,
            issues,
            (message, messagePath) =>
            {
                ValidateLiteral(message.FindProperty("role"), Append(messagePath, "role"), "system", issues);
                ValidateMessageContent(
                    message.FindProperty("content"),
                    Append(messagePath, "content"),
                    issues,
                    (block, blockPath, local) =>
                        ValidateBlockUnion(
                            block,
                            blockPath,
                            local,
                            [
                                (n, p, l) => ValidateTextBlock(n, p, l),
                                (n, p, l) => ValidateToolAdditionBlock(n, p, l),
                                (n, p, l) => ValidateToolRemovalBlock(n, p, l),
                            ]));
            });
    }

    private static void ValidateMessageContent(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        List<Issue> issues,
        Action<JsonRewriteNode, IReadOnlyList<object>, List<Issue>> validateBlock)
    {
        ValidateUnion(
            node,
            path,
            issues,
            (candidate, unionPath, local) =>
                ValidateString(candidate, unionPath, required: true, minLength1: false, local),
            (candidate, unionPath, local) =>
                ValidateArray(
                    candidate,
                    unionPath,
                    required: true,
                    minimumItems: 0,
                    local,
                    (element, index, elementIssues) =>
                        validateBlock(element, Append(unionPath, index), elementIssues)));
    }

    private static void ValidateBlockUnion(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        List<Issue> issues,
        Action<JsonRewriteNode?, IReadOnlyList<object>, List<Issue>>[] branches) =>
        ValidateUnion(node, path, issues, branches);

    private static void ValidateTextBlock(JsonRewriteNode? node, IReadOnlyList<object> path, List<Issue> issues) =>
        ValidateObject(
            node,
            path,
            required: true,
            issues,
            (block, blockPath) =>
            {
                ValidateLiteral(block.FindProperty("type"), Append(blockPath, "type"), "text", issues);
                ValidateString(
                    block.FindProperty("text"),
                    Append(blockPath, "text"),
                    required: true,
                    minLength1: false,
                    issues);
            });

    private static void ValidateImageBlock(JsonRewriteNode? node, IReadOnlyList<object> path, List<Issue> issues) =>
        ValidateObject(
            node,
            path,
            required: true,
            issues,
            (block, blockPath) =>
            {
                ValidateLiteral(block.FindProperty("type"), Append(blockPath, "type"), "image", issues);
                ValidateObject(
                    block.FindProperty("source"),
                    Append(blockPath, "source"),
                    required: true,
                    issues,
                    (source, sourcePath) =>
                    {
                        ValidateLiteral(source.FindProperty("type"), Append(sourcePath, "type"), "base64", issues);
                        ValidateEnum(
                            source.FindProperty("media_type"),
                            Append(sourcePath, "media_type"),
                            ImageMediaTypes,
                            required: true,
                            issues);
                        ValidateString(
                            source.FindProperty("data"),
                            Append(sourcePath, "data"),
                            required: true,
                            minLength1: true,
                            issues);
                    });
            });

    private static void ValidateSearchResultBlock(JsonRewriteNode? node, IReadOnlyList<object> path, List<Issue> issues) =>
        ValidateObject(
            node,
            path,
            required: true,
            issues,
            (block, blockPath) =>
            {
                ValidateLiteral(block.FindProperty("type"), Append(blockPath, "type"), "search_result", issues);
                ValidateString(block.FindProperty("source"), Append(blockPath, "source"), required: true, minLength1: true, issues);
                ValidateString(block.FindProperty("title"), Append(blockPath, "title"), required: true, minLength1: true, issues);
                ValidateArray(
                    block.FindProperty("content"),
                    Append(blockPath, "content"),
                    required: true,
                    minimumItems: 1,
                    issues,
                    (element, index, elementIssues) =>
                        ValidateTextBlock(element, Append(Append(blockPath, "content"), index), elementIssues));
            });

    private static void ValidateThinkingBlock(JsonRewriteNode? node, IReadOnlyList<object> path, List<Issue> issues) =>
        ValidateObject(
            node,
            path,
            required: true,
            issues,
            (block, blockPath) =>
            {
                ValidateLiteral(block.FindProperty("type"), Append(blockPath, "type"), "thinking", issues);
                ValidateString(block.FindProperty("thinking"), Append(blockPath, "thinking"), required: true, minLength1: false, issues);
                JsonRewriteNode? signature = block.FindProperty("signature");
                if (signature is not null)
                {
                    ValidateString(signature, Append(blockPath, "signature"), required: false, minLength1: false, issues);
                }
            });

    private static void ValidateRedactedThinkingBlock(JsonRewriteNode? node, IReadOnlyList<object> path, List<Issue> issues) =>
        ValidateObject(
            node,
            path,
            required: true,
            issues,
            (block, blockPath) =>
            {
                ValidateLiteral(block.FindProperty("type"), Append(blockPath, "type"), "redacted_thinking", issues);
                ValidateString(block.FindProperty("data"), Append(blockPath, "data"), required: true, minLength1: false, issues);
            });

    private static void ValidateToolUseBlock(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        List<Issue> issues,
        string typeName) =>
        ValidateObject(
            node,
            path,
            required: true,
            issues,
            (block, blockPath) =>
            {
                ValidateLiteral(block.FindProperty("type"), Append(blockPath, "type"), typeName, issues);
                ValidateString(block.FindProperty("id"), Append(blockPath, "id"), required: true, minLength1: true, issues);
                ValidateString(block.FindProperty("name"), Append(blockPath, "name"), required: true, minLength1: true, issues);
                ValidateJsonObject(block.FindProperty("input"), Append(blockPath, "input"), issues);
            });

    private static void ValidateMcpToolUseBlock(JsonRewriteNode? node, IReadOnlyList<object> path, List<Issue> issues) =>
        ValidateObject(
            node,
            path,
            required: true,
            issues,
            (block, blockPath) =>
            {
                ValidateLiteral(block.FindProperty("type"), Append(blockPath, "type"), "mcp_tool_use", issues);
                ValidateString(block.FindProperty("id"), Append(blockPath, "id"), required: true, minLength1: true, issues);
                ValidateString(block.FindProperty("name"), Append(blockPath, "name"), required: true, minLength1: true, issues);
                ValidateJsonObject(block.FindProperty("input"), Append(blockPath, "input"), issues);
                ValidateString(block.FindProperty("server_name"), Append(blockPath, "server_name"), required: true, minLength1: true, issues);
            });

    private static void ValidateDocumentBlock(JsonRewriteNode? node, IReadOnlyList<object> path, List<Issue> issues) =>
        ValidateObject(
            node,
            path,
            required: true,
            issues,
            (block, blockPath) =>
            {
                ValidateLiteral(block.FindProperty("type"), Append(blockPath, "type"), "document", issues);
                ValidateJsonObject(block.FindProperty("source"), Append(blockPath, "source"), issues);
            });

    private static void ValidateToolResultBlock(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        List<Issue> issues,
        string typeName,
        bool acceptToolReference) =>
        ValidateObject(
            node,
            path,
            required: true,
            issues,
            (block, blockPath) =>
            {
                ValidateLiteral(block.FindProperty("type"), Append(blockPath, "type"), typeName, issues);
                ValidateString(
                    block.FindProperty("tool_use_id"),
                    Append(blockPath, "tool_use_id"),
                    required: true,
                    minLength1: true,
                    issues);
                IReadOnlyList<object> contentPath = Append(blockPath, "content");
                ValidateUnion(
                    block.FindProperty("content"),
                    contentPath,
                    issues,
                    (candidate, unionPath, local) =>
                        ValidateString(candidate, unionPath, required: true, minLength1: false, local),
                    (candidate, unionPath, local) =>
                        ValidateArray(
                            candidate,
                            unionPath,
                            required: true,
                            minimumItems: 0,
                            local,
                            (element, index, elementIssues) =>
                                ValidateBlockUnion(
                                    element,
                                    Append(unionPath, index),
                                    elementIssues,
                                    [
                                        (n, p, l) => ValidateTextBlock(n, p, l),
                                        (n, p, l) => ValidateImageBlock(n, p, l),
                                        (n, p, l) => ValidateSearchResultBlock(n, p, l),
                                        (n, p, l) => ValidateDocumentBlock(n, p, l),
                                        (n, p, l) => ValidateToolReferenceBlock(n, p, l, acceptToolReference),
                                    ])));
                JsonRewriteNode? isError = block.FindProperty("is_error");
                if (isError is not null)
                {
                    ValidateBoolean(isError, Append(blockPath, "is_error"), required: false, issues);
                }
            });

    private static void ValidateServerToolResultBlock(JsonRewriteNode? node, IReadOnlyList<object> path, List<Issue> issues) =>
        ValidateObject(
            node,
            path,
            required: true,
            issues,
            (block, blockPath) =>
            {
                ValidateEnum(
                    block.FindProperty("type"),
                    Append(blockPath, "type"),
                    ServerToolResultTypes,
                    required: true,
                    issues);
                ValidateString(
                    block.FindProperty("tool_use_id"),
                    Append(blockPath, "tool_use_id"),
                    required: true,
                    minLength1: true,
                    issues);
                ValidateRequiredUnknown(block.FindProperty("content"), Append(blockPath, "content"), issues);
                JsonRewriteNode? isError = block.FindProperty("is_error");
                if (isError is not null)
                {
                    ValidateBoolean(isError, Append(blockPath, "is_error"), required: false, issues);
                }
            });

    private static void ValidateToolAdditionBlock(JsonRewriteNode? node, IReadOnlyList<object> path, List<Issue> issues) =>
        ValidateObject(
            node,
            path,
            required: true,
            issues,
            (block, blockPath) =>
            {
                ValidateLiteral(block.FindProperty("type"), Append(blockPath, "type"), "tool_addition", issues);
                ValidateToolChange(block.FindProperty("tool"), Append(blockPath, "tool"), issues);
                JsonRewriteNode? definition = block.FindProperty("definition");
                if (definition is not null)
                {
                    ValidateJsonObject(definition, Append(blockPath, "definition"), issues);
                }
            });

    private static void ValidateToolRemovalBlock(JsonRewriteNode? node, IReadOnlyList<object> path, List<Issue> issues) =>
        ValidateObject(
            node,
            path,
            required: true,
            issues,
            (block, blockPath) =>
            {
                ValidateLiteral(block.FindProperty("type"), Append(blockPath, "type"), "tool_removal", issues);
                ValidateToolChange(block.FindProperty("tool"), Append(blockPath, "tool"), issues);
            });

    private static void ValidateToolChange(JsonRewriteNode? node, IReadOnlyList<object> path, List<Issue> issues) =>
        ValidateObject(
            node,
            path,
            required: true,
            issues,
            (tool, toolPath) =>
            {
                ValidateString(tool.FindProperty("type"), Append(toolPath, "type"), required: true, minLength1: true, issues);
                ValidateOptionalString(tool, toolPath, "name", issues, minLength1: true);
                ValidateOptionalString(tool, toolPath, "server_name", issues, minLength1: true);
            });

    private static void ValidateToolReferenceBlock(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        List<Issue> issues,
        bool acceptToolReference)
    {
        int start = issues.Count;
        ValidateObject(
            node,
            path,
            required: true,
            issues,
            (block, blockPath) =>
            {
                ValidateLiteral(block.FindProperty("type"), Append(blockPath, "type"), "tool_reference", issues);
                ValidateString(block.FindProperty("tool_name"), Append(blockPath, "tool_name"), required: true, minLength1: true, issues);
            });
        if (!acceptToolReference && !AnyAborted(issues, start))
        {
            AddIssue(
                issues,
                path,
                "custom",
                "tool_reference blocks require acceptToolReference in config.json");
        }
    }

    private static bool AnyAborted(List<Issue> issues, int start)
    {
        for (int index = start; index < issues.Count; index++)
        {
            if (issues[index].Aborted)
            {
                return true;
            }
        }

        return false;
    }

    private static void ValidateTools(JsonRewriteNode root, List<Issue> issues)
    {
        JsonRewriteNode? tools = root.FindProperty("tools");
        if (tools is null)
        {
            return;
        }

        ValidateArray(
            tools,
            ["tools"],
            required: true,
            minimumItems: 0,
            issues,
            (element, index, elementIssues) => ValidateTool(element, ["tools", index], elementIssues));
    }

    private static void ValidateTool(JsonRewriteNode? node, IReadOnlyList<object> path, List<Issue> issues)
    {
        ValidateObject(
            node,
            path,
            required: true,
            issues,
            (tool, toolPath) =>
            {
                int start = issues.Count;
                JsonRewriteNode? type = tool.FindProperty("type");
                if (type is not null)
                {
                    ValidateString(type, Append(toolPath, "type"), required: false, minLength1: true, issues, nullable: true);
                }

                JsonRewriteNode? name = tool.FindProperty("name");
                if (name is not null)
                {
                    ValidateString(name, Append(toolPath, "name"), required: false, minLength1: true, issues);
                }

                JsonRewriteNode? description = tool.FindProperty("description");
                if (description is not null)
                {
                    ValidateString(description, Append(toolPath, "description"), required: false, minLength1: false, issues);
                }

                JsonRewriteNode? inputSchema = tool.FindProperty("input_schema");
                if (inputSchema is not null)
                {
                    IReadOnlyList<object> inputSchemaPath = Append(toolPath, "input_schema");
                    ValidateObject(
                        inputSchema,
                        inputSchemaPath,
                        required: true,
                        issues,
                        (schema, schemaPath) =>
                        {
                            JsonRewriteNode? schemaType = schema.FindProperty("type");
                            if (schemaType is not null
                                && !(schemaType.Kind == JsonRewriteNodeKind.StringValue
                                    && schemaType.TryGetString(out string? typeValue)
                                    && string.Equals(typeValue, "object", StringComparison.Ordinal)))
                            {
                                AddIssue(issues, schemaPath, "custom", "tool input_schema must describe an object");
                            }
                        });
                }

                if (AnyAborted(issues, start))
                {
                    return;
                }

                bool isBuiltin = type is { Kind: JsonRewriteNodeKind.StringValue }
                    && type.TryGetString(out string? typeText)
                    && !string.Equals(typeText, "custom", StringComparison.Ordinal);
                if (isBuiltin)
                {
                    return;
                }

                if (inputSchema is null)
                {
                    AddIssue(
                        issues,
                        Append(toolPath, "input_schema"),
                        "custom",
                        "tool input_schema must describe an object");
                }

                if (name is null)
                {
                    AddIssue(issues, Append(toolPath, "name"), "custom", "function tools require a name");
                }
            });
    }

    private static void ValidateToolChoice(JsonRewriteNode root, List<Issue> issues)
    {
        JsonRewriteNode? node = root.FindProperty("tool_choice");
        if (node is null)
        {
            return;
        }

        ValidateUnion(
            node,
            ["tool_choice"],
            issues,
            (candidate, path, local) => ValidateToolChoiceLiteral(candidate, path, local, "auto"),
            (candidate, path, local) => ValidateToolChoiceLiteral(candidate, path, local, "any"),
            (candidate, path, local) => ValidateToolChoiceLiteral(candidate, path, local, "none"),
            (candidate, path, local) => ValidateObject(
                candidate,
                path,
                required: true,
                local,
                (choice, choicePath) =>
                {
                    ValidateLiteral(choice.FindProperty("type"), Append(choicePath, "type"), "tool", local);
                    ValidateString(choice.FindProperty("name"), Append(choicePath, "name"), required: true, minLength1: true, local);
                }));
    }

    private static void ValidateToolChoiceLiteral(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        List<Issue> issues,
        string typeName) =>
        ValidateObject(
            node,
            path,
            required: true,
            issues,
            (choice, choicePath) =>
                ValidateLiteral(choice.FindProperty("type"), Append(choicePath, "type"), typeName, issues));

    private static void ValidateThinking(JsonRewriteNode root, List<Issue> issues)
    {
        JsonRewriteNode? node = root.FindProperty("thinking");
        if (node is null)
        {
            return;
        }

        ValidateUnion(
            node,
            ["thinking"],
            issues,
            (candidate, path, local) => ValidateThinkingLiteral(candidate, path, local, "disabled"),
            (candidate, path, local) => ValidateThinkingLiteral(candidate, path, local, "adaptive"),
            (candidate, path, local) => ValidateObject(
                candidate,
                path,
                required: true,
                local,
                (thinking, thinkingPath) =>
                {
                    ValidateLiteral(thinking.FindProperty("type"), Append(thinkingPath, "type"), "enabled", local);
                    ValidateInteger(
                        thinking.FindProperty("budget_tokens"),
                        Append(thinkingPath, "budget_tokens"),
                        required: true,
                        positive: true,
                        nonnegative: false,
                        local);
                }));
    }

    private static void ValidateThinkingLiteral(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        List<Issue> issues,
        string typeName) =>
        ValidateObject(
            node,
            path,
            required: true,
            issues,
            (thinking, thinkingPath) =>
                ValidateLiteral(thinking.FindProperty("type"), Append(thinkingPath, "type"), typeName, issues));

    private static void ValidateOutputConfig(JsonRewriteNode root, List<Issue> issues)
    {
        JsonRewriteNode? node = root.FindProperty("output_config");
        if (node is null)
        {
            return;
        }

        ValidateObject(
            node,
            ["output_config"],
            required: true,
            issues,
            (config, configPath) =>
            {
                JsonRewriteNode? effort = config.FindProperty("effort");
                if (effort is not null)
                {
                    ValidateEnum(
                        effort,
                        Append(configPath, "effort"),
                        EffortValues,
                        required: false,
                        issues,
                        nullable: true);
                }

                JsonRewriteNode? format = config.FindProperty("format");
                if (format is not null)
                {
                    ValidateOutputFormat(format, Append(configPath, "format"), issues, allowNull: false);
                }
            });
    }

    private static void ValidateLegacyOutputFormat(JsonRewriteNode root, List<Issue> issues)
    {
        JsonRewriteNode? node = root.FindProperty(LegacyOutputFormatKey);
        if (node is null || node.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        ValidateOutputFormat(node, [LegacyOutputFormatKey], issues, allowNull: false);
    }

    private static void ValidateOutputFormat(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        List<Issue> issues,
        bool allowNull)
    {
        if (node is not null && node.Kind == JsonRewriteNodeKind.Null && allowNull)
        {
            return;
        }

        ValidateObject(
            node,
            path,
            required: true,
            issues,
            (format, formatPath) =>
            {
                ValidateLiteral(format.FindProperty("type"), Append(formatPath, "type"), "json_schema", issues);
                ValidateJsonObject(format.FindProperty("schema"), Append(formatPath, "schema"), issues);
                JsonRewriteNode? name = format.FindProperty("name");
                if (name is not null)
                {
                    ValidateString(name, Append(formatPath, "name"), required: false, minLength1: true, issues);
                }

                JsonRewriteNode? description = format.FindProperty("description");
                if (description is not null)
                {
                    ValidateString(
                        description,
                        Append(formatPath, "description"),
                        required: false,
                        minLength1: false,
                        issues,
                        nullable: true);
                }

                JsonRewriteNode? strict = format.FindProperty("strict");
                if (strict is not null)
                {
                    ValidateBoolean(strict, Append(formatPath, "strict"), required: false, issues);
                }

                var unknown = new List<string>();
                foreach (JsonRewriteProperty property in format.Properties!)
                {
                    if (property.Name is not ("type" or "schema" or "name" or "description" or "strict"))
                    {
                        unknown.Add(property.Name);
                    }
                }

                if (unknown.Count > 0)
                {
                    string message = unknown.Count == 1
                        ? $"Unrecognized key: \"{unknown[0]}\""
                        : "Unrecognized keys: " + string.Join(", ", unknown.Select(static key => $"\"{key}\""));
                    AddIssue(issues, formatPath, "unrecognized_keys", message);
                }
            });
    }
}
