using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.OpenAiChatProtocol;

public sealed partial class OpenAiChatRequestValidator
{
    private sealed class LegacyFunctionPairing
    {
        public Dictionary<int, (string CallId, string Kind)> Messages { get; } = [];

        public HashSet<int> Orphans { get; } = [];
    }

    private static void ValidateMessages(JsonRewriteNode root, List<OpenAiIssue> issues)
    {
        JsonRewriteNode? node = root.FindProperty("messages");
        if (node is null || node.Kind != JsonRewriteNodeKind.Array)
        {
            AddIssue(
                issues,
                ["messages"],
                "invalid_type",
                $"Invalid input: expected array, received {DescribeType(node)}",
                "array");
            return;
        }

        if (node.Elements!.Count == 0)
        {
            AddIssue(issues, ["messages"], "too_small", "Too small: expected array to have >=1 items");
            return;
        }

        LegacyFunctionPairing pairing = ComputeLegacyFunctionPairing(node);
        for (int index = 0; index < node.Elements.Count; index++)
        {
            ValidateMessage(node.Elements[index], index, pairing, issues);
        }
    }

    private static LegacyFunctionPairing ComputeLegacyFunctionPairing(JsonRewriteNode messages)
    {
        var pairing = new LegacyFunctionPairing();
        var pending = new List<int>();

        for (int index = 0; index < messages.Elements!.Count; index++)
        {
            JsonRewriteNode message = messages.Elements[index];
            if (message.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                continue;
            }

            string? role = message.FindProperty("role") is { Kind: JsonRewriteNodeKind.StringValue } roleNode
                && roleNode.TryGetString(out string? text)
                    ? text
                    : null;

            if (role == "assistant" && message.FindProperty("function_call") is { Kind: JsonRewriteNodeKind.ObjectValue })
            {
                pending.Add(index);
                pairing.Messages[index] = ($"call_fn_{index}", "assistant");
            }
            else if (role == "function")
            {
                if (pending.Count == 0)
                {
                    pairing.Orphans.Add(index);
                }
                else
                {
                    int assistantIndex = pending[^1];
                    pending.RemoveAt(pending.Count - 1);
                    pairing.Messages[index] = ($"call_fn_{assistantIndex}", "function");
                }
            }
        }

        return pairing;
    }

    private static void ValidateMessage(
        JsonRewriteNode message,
        int index,
        LegacyFunctionPairing pairing,
        List<OpenAiIssue> issues)
    {
        IReadOnlyList<object> basePath = ["messages", index];
        if (message.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            AddIssue(
                issues,
                basePath,
                "invalid_type",
                $"Invalid input: expected object, received {DescribeType(message)}",
                "object");
            return;
        }

        int startIssueCount = issues.Count;

        string? role = ValidateMessageRole(message, basePath, issues);
        ValidateMessageContent(message, basePath, issues);
        if (role == "function")
        {
            ValidateNonEmptyString(message.FindProperty("name"), Append(basePath, "name"), issues);
        }
        else
        {
            ValidateOptionalString(message.FindProperty("name"), Append(basePath, "name"), issues);
        }

        ValidateMessageToolCalls(message, basePath, issues);
        ValidateOptionalString(message.FindProperty("tool_call_id"), Append(basePath, "tool_call_id"), issues);
        if (role == "assistant")
        {
            ValidateAssistantFunctionCall(message, basePath, issues);
        }

        bool aborted = false;
        for (int issueIndex = startIssueCount; issueIndex < issues.Count; issueIndex++)
        {
            if (issues[issueIndex].Aborted)
            {
                aborted = true;
                break;
            }
        }

        if (aborted)
        {
            return;
        }

        if (role == "tool")
        {
            JsonRewriteNode? toolCallId = message.FindProperty("tool_call_id");
            bool missing = toolCallId is null
                || (toolCallId.Kind == JsonRewriteNodeKind.StringValue
                    && toolCallId.TryGetString(out string? text)
                    && string.IsNullOrEmpty(text));
            if (missing)
            {
                AddIssue(
                    issues,
                    Append(basePath, "tool_call_id"),
                    "custom",
                    "tool messages require tool_call_id");
            }
        }

        if (role != "assistant" && message.FindPropertyEntry("tool_calls") is { } toolCalls)
        {
            _ = toolCalls;
            AddIssue(
                issues,
                Append(basePath, "tool_calls"),
                "custom",
                "tool_calls are only valid on assistant messages");
        }

        if (pairing.Orphans.Contains(index))
        {
            AddIssue(
                issues,
                basePath,
                "custom",
                "function messages require a preceding assistant function_call");
        }
    }

    private static string? ValidateMessageRole(JsonRewriteNode message, IReadOnlyList<object> basePath, List<OpenAiIssue> issues)
    {
        JsonRewriteNode? role = message.FindProperty("role");
        if (role is not null && role.Kind == JsonRewriteNodeKind.StringValue
            && role.TryGetString(out string? value) && Array.IndexOf(MessageRoles, value) >= 0)
        {
            return value;
        }

        AddIssue(
            issues,
            Append(basePath, "role"),
            "invalid_value",
            "Invalid option: expected one of \"user\"|\"assistant\"|\"system\"|\"tool\"|\"developer\"|\"function\"");
        return null;
    }

    private static void ValidateMessageContent(JsonRewriteNode message, IReadOnlyList<object> basePath, List<OpenAiIssue> issues)
    {
        IReadOnlyList<object> contentPath = Append(basePath, "content");
        JsonRewriteNode? content = message.FindProperty("content");

        if (content is null)
        {
            AddUnionContentTypeIssues(issues, contentPath, null);
            return;
        }

        if (content.Kind is JsonRewriteNodeKind.StringValue or JsonRewriteNodeKind.Null)
        {
            return;
        }

        if (content.Kind != JsonRewriteNodeKind.Array)
        {
            AddUnionContentTypeIssues(issues, contentPath, content);
            return;
        }

        var partIssues = new List<OpenAiIssue>();
        for (int partIndex = 0; partIndex < content.Elements!.Count; partIndex++)
        {
            ValidateContentPart(content.Elements[partIndex], [.. contentPath, partIndex], partIssues);
        }

        if (partIssues.Count == 0)
        {
            return;
        }

        string received = DescribeType(content);
        AddIssue(issues, contentPath, "invalid_type", $"Invalid input: expected string, received {received}", "string");
        AddIssue(issues, contentPath, "invalid_type", $"Invalid input: expected null, received {received}", "null");
        issues.AddRange(partIssues);
    }

    private static void AddUnionContentTypeIssues(List<OpenAiIssue> issues, IReadOnlyList<object> contentPath, JsonRewriteNode? content)
    {
        string received = DescribeType(content);
        AddIssue(issues, contentPath, "invalid_type", $"Invalid input: expected string, received {received}", "string");
        AddIssue(issues, contentPath, "invalid_type", $"Invalid input: expected null, received {received}", "null");
        AddIssue(issues, contentPath, "invalid_type", $"Invalid input: expected array, received {received}", "array");
    }

    private static void ValidateContentPart(JsonRewriteNode part, IReadOnlyList<object> partPath, List<OpenAiIssue> issues)
    {
        var textIssues = new List<OpenAiIssue>();
        var imageIssues = new List<OpenAiIssue>();
        bool textValid = false;
        bool imageValid = false;

        if (part.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            string message = $"Invalid input: expected object, received {DescribeType(part)}";
            AddIssue(textIssues, partPath, "invalid_type", message, "object");
            AddIssue(imageIssues, partPath, "invalid_type", message, "object");
        }
        else
        {
            JsonRewriteNode? type = part.FindProperty("type");
            bool isText = type is { Kind: JsonRewriteNodeKind.StringValue }
                && type.TryGetString(out string? typeText) && typeText == "text";
            if (!isText)
            {
                AddIssue(textIssues, Append(partPath, "type"), "invalid_value", "Invalid input: expected \"text\"");
            }

            JsonRewriteNode? text = part.FindProperty("text");
            if (text is null || text.Kind != JsonRewriteNodeKind.StringValue)
            {
                AddIssue(
                    textIssues,
                    Append(partPath, "text"),
                    "invalid_type",
                    $"Invalid input: expected string, received {DescribeType(text)}",
                    "string");
            }
            else
            {
                textValid = isText;
            }

            bool isImage = type is { Kind: JsonRewriteNodeKind.StringValue }
                && type.TryGetString(out string? imageType) && imageType == "image_url";
            if (!isImage)
            {
                AddIssue(imageIssues, Append(partPath, "type"), "invalid_value", "Invalid input: expected \"image_url\"");
            }

            JsonRewriteNode? imageUrl = part.FindProperty("image_url");
            if (imageUrl is null || imageUrl.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                AddIssue(
                    imageIssues,
                    Append(partPath, "image_url"),
                    "invalid_type",
                    $"Invalid input: expected object, received {DescribeType(imageUrl)}",
                    "object");
            }
            else
            {
                JsonRewriteNode? url = imageUrl.FindProperty("url");
                if (url is null || url.Kind != JsonRewriteNodeKind.StringValue)
                {
                    AddIssue(
                        imageIssues,
                        [.. partPath, "image_url", "url"],
                        "invalid_type",
                        $"Invalid input: expected string, received {DescribeType(url)}",
                        "string");
                }

                JsonRewriteNode? detail = imageUrl.FindProperty("detail");
                if (detail is not null)
                {
                    if (detail.Kind != JsonRewriteNodeKind.StringValue
                        || !detail.TryGetString(out string? detailText)
                        || Array.IndexOf(ImageDetails, detailText) < 0)
                    {
                        AddIssue(
                            imageIssues,
                            [.. partPath, "image_url", "detail"],
                            "invalid_value",
                            "Invalid option: expected one of \"low\"|\"high\"|\"auto\"");
                    }
                }

                imageValid = isImage
                    && url is { Kind: JsonRewriteNodeKind.StringValue }
                    && (detail is null
                        || (detail.Kind == JsonRewriteNodeKind.StringValue
                            && detail.TryGetString(out string? detailValue)
                            && Array.IndexOf(ImageDetails, detailValue) >= 0));
            }
        }

        if (textValid || imageValid)
        {
            return;
        }

        issues.AddRange(textIssues);
        issues.AddRange(imageIssues);
    }

    private static void ValidateMessageToolCalls(JsonRewriteNode message, IReadOnlyList<object> basePath, List<OpenAiIssue> issues)
    {
        JsonRewriteNode? toolCalls = message.FindProperty("tool_calls");
        if (toolCalls is null)
        {
            return;
        }

        IReadOnlyList<object> toolCallsPath = Append(basePath, "tool_calls");
        if (toolCalls.Kind != JsonRewriteNodeKind.Array)
        {
            AddIssue(
                issues,
                toolCallsPath,
                "invalid_type",
                $"Invalid input: expected array, received {DescribeType(toolCalls)}",
                "array");
            return;
        }

        for (int index = 0; index < toolCalls.Elements!.Count; index++)
        {
            JsonRewriteNode toolCall = toolCalls.Elements[index];
            IReadOnlyList<object> toolCallPath = [.. toolCallsPath, index];
            if (toolCall.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                AddIssue(
                    issues,
                    toolCallPath,
                    "invalid_type",
                    $"Invalid input: expected object, received {DescribeType(toolCall)}",
                    "object");
                continue;
            }

            JsonRewriteNode? id = toolCall.FindProperty("id");
            if (id is null || id.Kind != JsonRewriteNodeKind.StringValue)
            {
                AddIssue(
                    issues,
                    Append(toolCallPath, "id"),
                    "invalid_type",
                    $"Invalid input: expected string, received {DescribeType(id)}",
                    "string");
            }

            JsonRewriteNode? type = toolCall.FindProperty("type");
            if (type is null || type.Kind != JsonRewriteNodeKind.StringValue
                || !type.TryGetString(out string? typeText) || typeText != "function")
            {
                AddIssue(issues, Append(toolCallPath, "type"), "invalid_value", "Invalid input: expected \"function\"");
            }

            JsonRewriteNode? function = toolCall.FindProperty("function");
            if (function is null || function.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                AddIssue(
                    issues,
                    Append(toolCallPath, "function"),
                    "invalid_type",
                    $"Invalid input: expected object, received {DescribeType(function)}",
                    "object");
                continue;
            }

            ValidateNonEmptyString(function.FindProperty("name"), [.. toolCallPath, "function", "name"], issues);
            JsonRewriteNode? arguments = function.FindProperty("arguments");
            if (arguments is null || arguments.Kind != JsonRewriteNodeKind.StringValue)
            {
                AddIssue(
                    issues,
                    [.. toolCallPath, "function", "arguments"],
                    "invalid_type",
                    $"Invalid input: expected string, received {DescribeType(arguments)}",
                    "string");
            }
        }
    }

    private static void ValidateAssistantFunctionCall(JsonRewriteNode message, IReadOnlyList<object> basePath, List<OpenAiIssue> issues)
    {
        JsonRewriteNode? functionCall = message.FindProperty("function_call");
        if (functionCall is null || functionCall.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        IReadOnlyList<object> functionCallPath = Append(basePath, "function_call");
        if (functionCall.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            AddIssue(
                issues,
                functionCallPath,
                "invalid_type",
                $"Invalid input: expected object, received {DescribeType(functionCall)}",
                "object");
            return;
        }

        ValidateNonEmptyString(functionCall.FindProperty("name"), Append(functionCallPath, "name"), issues);
        JsonRewriteNode? arguments = functionCall.FindProperty("arguments");
        if (arguments is null || arguments.Kind != JsonRewriteNodeKind.StringValue)
        {
            AddIssue(
                issues,
                Append(functionCallPath, "arguments"),
                "invalid_type",
                $"Invalid input: expected string, received {DescribeType(arguments)}",
                "string");
        }
    }
}
