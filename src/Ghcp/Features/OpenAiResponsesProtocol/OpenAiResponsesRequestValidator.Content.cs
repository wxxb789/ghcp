using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.OpenAiResponsesProtocol;

public sealed partial class OpenAiResponsesRequestValidator
{
    private static void ValidatePromptCacheBreakpoint(
        JsonRewriteNode? node,
        ResponsesPath path,
        IssueBuffer issues)
    {
        if (node is null || node.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        ValidateObject(node, path, required: true, issues, (value, valuePath, local) =>
        {
            ValidateLiteral(value.FindProperty("mode"), valuePath.Then("mode"), "explicit", local);
        });
    }

    private static void ValidateInputTextContent(
        JsonRewriteNode? node,
        ResponsesPath path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (item, itemPath, local) =>
        {
            ValidateEnum(
                item.FindProperty("type"),
                itemPath.Then("type"),
                InputTextTypes,
                required: true,
                local);
            ValidateString(item.FindProperty("text"), itemPath.Then("text"), required: true, minLength1: false, local);
            JsonRewriteNode? breakpoint = item.FindProperty("prompt_cache_breakpoint");
            if (breakpoint is not null)
            {
                ValidatePromptCacheBreakpoint(breakpoint, itemPath.Then("prompt_cache_breakpoint"), local);
            }
        });
    }

    private static void ValidateInputImageFields(
        JsonRewriteNode? node,
        ResponsesPath path,
        IssueBuffer issues,
        bool allowBreakpoint,
        bool requireUrlOrFileId)
    {
        ValidateObject(node, path, required: true, issues, (item, itemPath, local) =>
        {
            ValidateLiteral(item.FindProperty("type"), itemPath.Then("type"), "input_image", local);
            ValidateString(item.FindProperty("image_url"), itemPath.Then("image_url"), required: false, minLength1: false, local, nullable: true);
            ValidateString(item.FindProperty("file_id"), itemPath.Then("file_id"), required: false, minLength1: false, local, nullable: true);
            if (item.FindProperty("detail") is not null)
            {
                ValidateEnum(item.FindProperty("detail"), itemPath.Then("detail"), ImageDetailValues, required: false, local);
            }

            if (allowBreakpoint && item.FindProperty("prompt_cache_breakpoint") is { } breakpoint)
            {
                ValidatePromptCacheBreakpoint(breakpoint, itemPath.Then("prompt_cache_breakpoint"), local);
            }

            if (requireUrlOrFileId && !local.HasAborted)
            {
                if (!HasText(item, "image_url") && !HasText(item, "file_id"))
                {
                    AddIssue(local, itemPath, "custom", "input_image requires image_url or file_id");
                }
            }
        });
    }

    private static void ValidateInputImageContent(
        JsonRewriteNode? node,
        ResponsesPath path,
        IssueBuffer issues) =>
        ValidateInputImageFields(node, path, issues, allowBreakpoint: true, requireUrlOrFileId: true);

    private static void ValidateFunctionOutputImageContent(
        JsonRewriteNode? node,
        ResponsesPath path,
        IssueBuffer issues) =>
        ValidateInputImageFields(node, path, issues, allowBreakpoint: false, requireUrlOrFileId: false);

    private static void ValidateInputFileContent(
        JsonRewriteNode? node,
        ResponsesPath path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (item, itemPath, local) =>
        {
            ValidateLiteral(item.FindProperty("type"), itemPath.Then("type"), "input_file", local);
            ValidateString(item.FindProperty("file_id"), itemPath.Then("file_id"), required: false, minLength1: false, local, nullable: true);
            ValidateString(item.FindProperty("file_url"), itemPath.Then("file_url"), required: false, minLength1: false, local, nullable: true);
            ValidateString(item.FindProperty("file_data"), itemPath.Then("file_data"), required: false, minLength1: false, local, nullable: true);
            ValidateString(item.FindProperty("filename"), itemPath.Then("filename"), required: false, minLength1: false, local, nullable: true);

            if (local.HasAborted)
            {
                return;
            }

            bool hasFileData = HasText(item, "file_data");
            if (!HasText(item, "file_id") && !HasText(item, "file_url") && !hasFileData)
            {
                AddIssue(local, itemPath, "custom", "input_file requires file_id, file_url, or file_data");
            }

            if (hasFileData && !HasText(item, "filename"))
            {
                AddIssue(local, itemPath, "custom", "input_file with file_data requires filename");
            }
        });
    }

    private static void ForwardExplicitSchemaIssues(
        JsonRewriteNode node,
        ResponsesPath path,
        IssueBuffer issues,
        Action<JsonRewriteNode?, ResponsesPath, IssueBuffer> schema)
    {
        if (issues.IsProbe)
        {
            // A probe only asks whether anything fails, so forwarding has nothing to rewrite.
            schema(node, path, issues);
            return;
        }

        var forwarded = new IssueBuffer();
        schema(node, path, forwarded);
        issues.AddForwardedFrom(forwarded);
    }

    private static void ValidateUnknownContent(
        JsonRewriteNode? node,
        ResponsesPath path,
        IssueBuffer issues,
        bool functionOutput)
    {
        ValidateObject(node, path, required: true, issues, (item, itemPath, local) =>
        {
            ValidateString(item.FindProperty("type"), itemPath.Then("type"), required: true, minLength1: true, local);
            if (local.HasAborted)
            {
                return;
            }

            JsonRewriteNode? type = item.FindProperty("type");
            Action<JsonRewriteNode?, ResponsesPath, IssueBuffer>? explicitSchema = null;
            if (IsString(type, "input_text") || IsString(type, "output_text"))
            {
                explicitSchema = ValidateInputTextContent;
            }
            else if (IsString(type, "input_image"))
            {
                explicitSchema = functionOutput
                    ? ValidateFunctionOutputImageContent
                    : ValidateInputImageContent;
            }
            else if (IsString(type, "input_file"))
            {
                explicitSchema = ValidateInputFileContent;
            }

            if (explicitSchema is not null)
            {
                ForwardExplicitSchemaIssues(item, itemPath, local, explicitSchema);
            }
        });
    }

    private static void ValidateInputContentUnion(
        JsonRewriteNode? node,
        ResponsesPath path,
        IssueBuffer issues) =>
        ValidateUnion(
            node,
            path,
            issues,
            ValidateInputTextContent,
            ValidateInputImageContent,
            ValidateInputFileContent,
            static (candidate, itemPath, local) => ValidateUnknownContent(candidate, itemPath, local, functionOutput: false));

    private static void ValidateFunctionCallOutputContentUnion(
        JsonRewriteNode? node,
        ResponsesPath path,
        IssueBuffer issues) =>
        ValidateUnion(
            node,
            path,
            issues,
            ValidateInputTextContent,
            ValidateFunctionOutputImageContent,
            ValidateInputFileContent,
            static (candidate, itemPath, local) => ValidateUnknownContent(candidate, itemPath, local, functionOutput: true));

    private static void ValidateMessageItem(
        JsonRewriteNode? node,
        ResponsesPath path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (item, itemPath, local) =>
        {
            if (item.FindProperty("type") is not null)
            {
                ValidateLiteral(item.FindProperty("type"), itemPath.Then("type"), "message", local);
            }

            ValidateEnum(item.FindProperty("role"), itemPath.Then("role"), MessageRoles, required: true, local);
            if (item.FindProperty("content") is not null)
            {
                ValidateUnion(
                    item.FindProperty("content"),
                    itemPath.Then("content"),
                    local,
                    static (candidate, contentPath, contentIssues) =>
                        ValidateString(candidate, contentPath, required: true, minLength1: false, contentIssues),
                    static (candidate, contentPath, contentIssues) =>
                        ValidateArray(candidate, contentPath, required: true, contentIssues, ValidateInputContentUnion));
            }

            ValidateString(item.FindProperty("status"), itemPath.Then("status"), required: false, minLength1: false, local);
            if (item.FindProperty("phase") is not null)
            {
                ValidateEnum(item.FindProperty("phase"), itemPath.Then("phase"), MessagePhases, required: false, local);
            }
        });
    }

    private static void ValidateFunctionCallItem(
        JsonRewriteNode? node,
        ResponsesPath path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (item, itemPath, local) =>
        {
            ValidateLiteral(item.FindProperty("type"), itemPath.Then("type"), "function_call", local);
            ValidateString(item.FindProperty("call_id"), itemPath.Then("call_id"), required: true, minLength1: true, local);
            ValidateString(item.FindProperty("name"), itemPath.Then("name"), required: true, minLength1: true, local);
            ValidateString(item.FindProperty("arguments"), itemPath.Then("arguments"), required: true, minLength1: false, local);
            if (item.FindProperty("status") is not null)
            {
                ValidateEnum(item.FindProperty("status"), itemPath.Then("status"), ItemStatusValues, required: false, local);
            }
        });
    }

    private static void ValidateFunctionCallOutputItem(
        JsonRewriteNode? node,
        ResponsesPath path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (item, itemPath, local) =>
        {
            ValidateLiteral(item.FindProperty("type"), itemPath.Then("type"), "function_call_output", local);
            ValidateString(item.FindProperty("call_id"), itemPath.Then("call_id"), required: false, minLength1: true, local, nullable: true);
            ValidateUnion(
                item.FindProperty("output"),
                itemPath.Then("output"),
                local,
                static (candidate, outputPath, outputIssues) =>
                    ValidateString(candidate, outputPath, required: true, minLength1: false, outputIssues),
                static (candidate, outputPath, outputIssues) =>
                    ValidateArray(candidate, outputPath, required: true, outputIssues, ValidateFunctionCallOutputContentUnion));
            if (item.FindProperty("status") is not null)
            {
                ValidateEnum(item.FindProperty("status"), itemPath.Then("status"), ItemStatusValues, required: false, local, nullable: true);
            }
        });
    }

    private static void ValidateReasoningSummaryItem(
        JsonRewriteNode? node,
        ResponsesPath path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (item, itemPath, local) =>
        {
            ValidateLiteral(item.FindProperty("type"), itemPath.Then("type"), "summary_text", local);
            ValidateString(item.FindProperty("text"), itemPath.Then("text"), required: true, minLength1: false, local);
        });
    }

    private static void ValidateReasoningItem(
        JsonRewriteNode? node,
        ResponsesPath path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (item, itemPath, local) =>
        {
            ValidateString(item.FindProperty("id"), itemPath.Then("id"), required: false, minLength1: false, local);
            ValidateLiteral(item.FindProperty("type"), itemPath.Then("type"), "reasoning", local);
            if (item.FindProperty("summary") is not null)
            {
                ValidateArray(
                    item.FindProperty("summary"),
                    itemPath.Then("summary"),
                    required: false,
                    local,
                    ValidateReasoningSummaryItem);
            }

            ValidateString(item.FindProperty("encrypted_content"), itemPath.Then("encrypted_content"), required: false, minLength1: false, local, nullable: true);
            if (item.FindProperty("status") is not null)
            {
                ValidateEnum(item.FindProperty("status"), itemPath.Then("status"), ItemStatusValues, required: false, local);
            }
        });
    }

    private static void ValidateCompactionItem(
        JsonRewriteNode? node,
        ResponsesPath path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (item, itemPath, local) =>
        {
            ValidateString(item.FindProperty("id"), itemPath.Then("id"), required: true, minLength1: true, local);
            ValidateLiteral(item.FindProperty("type"), itemPath.Then("type"), "compaction", local);
            ValidateString(item.FindProperty("encrypted_content"), itemPath.Then("encrypted_content"), required: true, minLength1: true, local);
        });
    }

    private static void ValidateItemReferenceItem(
        JsonRewriteNode? node,
        ResponsesPath path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (item, itemPath, local) =>
        {
            ValidateLiteral(item.FindProperty("type"), itemPath.Then("type"), "item_reference", local);
            ValidateString(item.FindProperty("id"), itemPath.Then("id"), required: true, minLength1: true, local);
        });
    }

    private static void ValidateUnknownInputItem(
        JsonRewriteNode? node,
        ResponsesPath path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (item, itemPath, local) =>
        {
            ValidateString(item.FindProperty("type"), itemPath.Then("type"), required: true, minLength1: true, local);
            if (local.HasAborted)
            {
                return;
            }

            JsonRewriteNode? type = item.FindProperty("type");
            Action<JsonRewriteNode?, ResponsesPath, IssueBuffer>? explicitSchema = null;
            if (IsString(type, "message"))
            {
                explicitSchema = ValidateMessageItem;
            }
            else if (IsString(type, "function_call"))
            {
                explicitSchema = ValidateFunctionCallItem;
            }
            else if (IsString(type, "function_call_output"))
            {
                explicitSchema = ValidateFunctionCallOutputItem;
            }
            else if (IsString(type, "reasoning"))
            {
                explicitSchema = ValidateReasoningItem;
            }
            else if (IsString(type, "compaction"))
            {
                explicitSchema = ValidateCompactionItem;
            }
            else if (IsString(type, "item_reference"))
            {
                explicitSchema = ValidateItemReferenceItem;
            }

            if (explicitSchema is not null)
            {
                ForwardExplicitSchemaIssues(item, itemPath, local, explicitSchema);
            }
        });
    }

    private static void ValidateInputItemUnion(
        JsonRewriteNode? node,
        ResponsesPath path,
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
