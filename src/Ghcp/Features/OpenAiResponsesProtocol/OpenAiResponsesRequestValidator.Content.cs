using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.OpenAiResponsesProtocol;

public sealed partial class OpenAiResponsesRequestValidator
{
    private static void ValidatePromptCacheBreakpoint(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        IssueBuffer issues)
    {
        if (node is null || node.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        ValidateObject(node, path, required: true, issues, (value, valuePath, local) =>
        {
            ValidateLiteral(value.FindProperty("mode"), Append(valuePath, "mode"), "explicit", local);
        });
    }

    private static void ValidateInputTextContent(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (item, itemPath, local) =>
        {
            ValidateEnum(
                item.FindProperty("type"),
                Append(itemPath, "type"),
                ["input_text", "output_text"],
                required: true,
                local);
            ValidateString(item.FindProperty("text"), Append(itemPath, "text"), required: true, minLength1: false, local);
            JsonRewriteNode? breakpoint = item.FindProperty("prompt_cache_breakpoint");
            if (breakpoint is not null)
            {
                ValidatePromptCacheBreakpoint(breakpoint, Append(itemPath, "prompt_cache_breakpoint"), local);
            }
        });
    }

    private static void ValidateInputImageFields(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        IssueBuffer issues,
        bool allowBreakpoint,
        bool requireUrlOrFileId)
    {
        ValidateObject(node, path, required: true, issues, (item, itemPath, local) =>
        {
            ValidateLiteral(item.FindProperty("type"), Append(itemPath, "type"), "input_image", local);
            ValidateString(item.FindProperty("image_url"), Append(itemPath, "image_url"), required: false, minLength1: false, local, nullable: true);
            ValidateString(item.FindProperty("file_id"), Append(itemPath, "file_id"), required: false, minLength1: false, local, nullable: true);
            if (item.FindProperty("detail") is not null)
            {
                ValidateEnum(item.FindProperty("detail"), Append(itemPath, "detail"), ImageDetailValues, required: false, local);
            }

            if (allowBreakpoint && item.FindProperty("prompt_cache_breakpoint") is { } breakpoint)
            {
                ValidatePromptCacheBreakpoint(breakpoint, Append(itemPath, "prompt_cache_breakpoint"), local);
            }

            if (requireUrlOrFileId && !local.HasAborted)
            {
                string? imageUrl = GetString(item, "image_url");
                string? fileId = GetString(item, "file_id");
                if (string.IsNullOrEmpty(imageUrl) && string.IsNullOrEmpty(fileId))
                {
                    AddIssue(local, itemPath, "custom", "input_image requires image_url or file_id");
                }
            }
        });
    }

    private static void ValidateInputImageContent(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        IssueBuffer issues) =>
        ValidateInputImageFields(node, path, issues, allowBreakpoint: true, requireUrlOrFileId: true);

    private static void ValidateFunctionOutputImageContent(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        IssueBuffer issues) =>
        ValidateInputImageFields(node, path, issues, allowBreakpoint: false, requireUrlOrFileId: false);

    private static void ValidateInputFileContent(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (item, itemPath, local) =>
        {
            ValidateLiteral(item.FindProperty("type"), Append(itemPath, "type"), "input_file", local);
            ValidateString(item.FindProperty("file_id"), Append(itemPath, "file_id"), required: false, minLength1: false, local, nullable: true);
            ValidateString(item.FindProperty("file_url"), Append(itemPath, "file_url"), required: false, minLength1: false, local, nullable: true);
            ValidateString(item.FindProperty("file_data"), Append(itemPath, "file_data"), required: false, minLength1: false, local, nullable: true);
            ValidateString(item.FindProperty("filename"), Append(itemPath, "filename"), required: false, minLength1: false, local, nullable: true);

            if (local.HasAborted)
            {
                return;
            }

            string? fileId = GetString(item, "file_id");
            string? fileUrl = GetString(item, "file_url");
            string? fileData = GetString(item, "file_data");
            string? filename = GetString(item, "filename");
            if (string.IsNullOrEmpty(fileId) && string.IsNullOrEmpty(fileUrl) && string.IsNullOrEmpty(fileData))
            {
                AddIssue(local, itemPath, "custom", "input_file requires file_id, file_url, or file_data");
            }

            if (!string.IsNullOrEmpty(fileData) && string.IsNullOrEmpty(filename))
            {
                AddIssue(local, itemPath, "custom", "input_file with file_data requires filename");
            }
        });
    }

    private static void ForwardExplicitSchemaIssues(
        JsonRewriteNode node,
        IReadOnlyList<object> path,
        IssueBuffer issues,
        Action<JsonRewriteNode?, IReadOnlyList<object>, IssueBuffer> schema)
    {
        var forwarded = new IssueBuffer();
        schema(node, path, forwarded);
        issues.AddForwardedFrom(forwarded);
    }

    private static void ValidateUnknownContent(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        IssueBuffer issues,
        bool functionOutput)
    {
        ValidateObject(node, path, required: true, issues, (item, itemPath, local) =>
        {
            ValidateString(item.FindProperty("type"), Append(itemPath, "type"), required: true, minLength1: true, local);
            if (local.HasAborted)
            {
                return;
            }

            string? type = GetString(item, "type");
            if (type is null)
            {
                return;
            }

            Action<JsonRewriteNode?, IReadOnlyList<object>, IssueBuffer>? explicitSchema = type switch
            {
                "input_text" or "output_text" => ValidateInputTextContent,
                "input_image" => functionOutput
                    ? ValidateFunctionOutputImageContent
                    : ValidateInputImageContent,
                "input_file" => ValidateInputFileContent,
                _ => null,
            };
            if (explicitSchema is not null)
            {
                ForwardExplicitSchemaIssues(item, itemPath, local, explicitSchema);
            }
        });
    }

    private static void ValidateInputContentUnion(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        IssueBuffer issues) =>
        ValidateUnion(
            node,
            path,
            issues,
            ValidateInputTextContent,
            ValidateInputImageContent,
            ValidateInputFileContent,
            (candidate, itemPath, local) => ValidateUnknownContent(candidate, itemPath, local, functionOutput: false));

    private static void ValidateFunctionCallOutputContentUnion(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        IssueBuffer issues) =>
        ValidateUnion(
            node,
            path,
            issues,
            ValidateInputTextContent,
            ValidateFunctionOutputImageContent,
            ValidateInputFileContent,
            (candidate, itemPath, local) => ValidateUnknownContent(candidate, itemPath, local, functionOutput: true));

    private static void ValidateMessageItem(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (item, itemPath, local) =>
        {
            if (item.FindProperty("type") is not null)
            {
                ValidateLiteral(item.FindProperty("type"), Append(itemPath, "type"), "message", local);
            }

            ValidateEnum(item.FindProperty("role"), Append(itemPath, "role"), MessageRoles, required: true, local);
            if (item.FindProperty("content") is not null)
            {
                ValidateUnion(
                    item.FindProperty("content"),
                    Append(itemPath, "content"),
                    local,
                    (candidate, contentPath, contentIssues) =>
                        ValidateString(candidate, contentPath, required: true, minLength1: false, contentIssues),
                    (candidate, contentPath, contentIssues) =>
                        ValidateArray(
                            candidate,
                            contentPath,
                            required: true,
                            contentIssues,
                            (element, index, elementIssues) =>
                                ValidateInputContentUnion(element, Append(contentPath, index), elementIssues)));
            }

            ValidateString(item.FindProperty("status"), Append(itemPath, "status"), required: false, minLength1: false, local);
            if (item.FindProperty("phase") is not null)
            {
                ValidateEnum(item.FindProperty("phase"), Append(itemPath, "phase"), MessagePhases, required: false, local);
            }
        });
    }

    private static void ValidateFunctionCallItem(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (item, itemPath, local) =>
        {
            ValidateLiteral(item.FindProperty("type"), Append(itemPath, "type"), "function_call", local);
            ValidateString(item.FindProperty("call_id"), Append(itemPath, "call_id"), required: true, minLength1: true, local);
            ValidateString(item.FindProperty("name"), Append(itemPath, "name"), required: true, minLength1: true, local);
            ValidateString(item.FindProperty("arguments"), Append(itemPath, "arguments"), required: true, minLength1: false, local);
            if (item.FindProperty("status") is not null)
            {
                ValidateEnum(item.FindProperty("status"), Append(itemPath, "status"), ItemStatusValues, required: false, local);
            }
        });
    }

    private static void ValidateFunctionCallOutputItem(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (item, itemPath, local) =>
        {
            ValidateLiteral(item.FindProperty("type"), Append(itemPath, "type"), "function_call_output", local);
            ValidateString(item.FindProperty("call_id"), Append(itemPath, "call_id"), required: false, minLength1: true, local, nullable: true);
            ValidateUnion(
                item.FindProperty("output"),
                Append(itemPath, "output"),
                local,
                (candidate, outputPath, outputIssues) =>
                    ValidateString(candidate, outputPath, required: true, minLength1: false, outputIssues),
                (candidate, outputPath, outputIssues) =>
                    ValidateArray(
                        candidate,
                        outputPath,
                        required: true,
                        outputIssues,
                        (element, index, elementIssues) =>
                            ValidateFunctionCallOutputContentUnion(element, Append(outputPath, index), elementIssues)));
            if (item.FindProperty("status") is not null)
            {
                ValidateEnum(item.FindProperty("status"), Append(itemPath, "status"), ItemStatusValues, required: false, local, nullable: true);
            }
        });
    }

    private static void ValidateReasoningSummaryItem(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (item, itemPath, local) =>
        {
            ValidateLiteral(item.FindProperty("type"), Append(itemPath, "type"), "summary_text", local);
            ValidateString(item.FindProperty("text"), Append(itemPath, "text"), required: true, minLength1: false, local);
        });
    }

    private static void ValidateReasoningItem(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (item, itemPath, local) =>
        {
            ValidateString(item.FindProperty("id"), Append(itemPath, "id"), required: false, minLength1: false, local);
            ValidateLiteral(item.FindProperty("type"), Append(itemPath, "type"), "reasoning", local);
            if (item.FindProperty("summary") is not null)
            {
                ValidateArray(
                    item.FindProperty("summary"),
                    Append(itemPath, "summary"),
                    required: false,
                    local,
                    (element, index, elementIssues) =>
                        ValidateReasoningSummaryItem(element, Append(Append(itemPath, "summary"), index), elementIssues));
            }

            ValidateString(item.FindProperty("encrypted_content"), Append(itemPath, "encrypted_content"), required: false, minLength1: false, local, nullable: true);
            if (item.FindProperty("status") is not null)
            {
                ValidateEnum(item.FindProperty("status"), Append(itemPath, "status"), ItemStatusValues, required: false, local);
            }
        });
    }

    private static void ValidateCompactionItem(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (item, itemPath, local) =>
        {
            ValidateString(item.FindProperty("id"), Append(itemPath, "id"), required: true, minLength1: true, local);
            ValidateLiteral(item.FindProperty("type"), Append(itemPath, "type"), "compaction", local);
            ValidateString(item.FindProperty("encrypted_content"), Append(itemPath, "encrypted_content"), required: true, minLength1: true, local);
        });
    }

    private static void ValidateItemReferenceItem(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (item, itemPath, local) =>
        {
            ValidateLiteral(item.FindProperty("type"), Append(itemPath, "type"), "item_reference", local);
            ValidateString(item.FindProperty("id"), Append(itemPath, "id"), required: true, minLength1: true, local);
        });
    }

    private static void ValidateUnknownInputItem(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (item, itemPath, local) =>
        {
            ValidateString(item.FindProperty("type"), Append(itemPath, "type"), required: true, minLength1: true, local);
            if (local.HasAborted)
            {
                return;
            }

            string? type = GetString(item, "type");
            Action<JsonRewriteNode?, IReadOnlyList<object>, IssueBuffer>? explicitSchema = type switch
            {
                "message" => ValidateMessageItem,
                "function_call" => ValidateFunctionCallItem,
                "function_call_output" => ValidateFunctionCallOutputItem,
                "reasoning" => ValidateReasoningItem,
                "compaction" => ValidateCompactionItem,
                "item_reference" => ValidateItemReferenceItem,
                _ => null,
            };
            if (explicitSchema is not null)
            {
                ForwardExplicitSchemaIssues(item, itemPath, local, explicitSchema);
            }
        });
    }

    private static void ValidateInputItemUnion(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        IssueBuffer issues) =>
        ValidateUnion(
            node,
            path,
            issues,
            ValidateMessageItem,
            ValidateFunctionCallItem,
            ValidateFunctionCallOutputItem,
            ValidateReasoningItem,
            ValidateCompactionItem,
            ValidateItemReferenceItem,
            ValidateUnknownInputItem);
}
