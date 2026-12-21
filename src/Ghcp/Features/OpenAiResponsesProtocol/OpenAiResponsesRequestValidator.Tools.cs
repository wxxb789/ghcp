using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.OpenAiResponsesProtocol;

public sealed partial class OpenAiResponsesRequestValidator
{
    private static void ValidateFunctionTool(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (tool, toolPath, local) =>
        {
            ValidateLiteral(tool.FindProperty("type"), Append(toolPath, "type"), "function", local);
            ValidateString(tool.FindProperty("name"), Append(toolPath, "name"), required: true, minLength1: true, local);
            if (tool.FindProperty("parameters") is { } parameters)
            {
                ValidateJsonObject(parameters, Append(toolPath, "parameters"), nullable: true, local);
            }

            ValidateBoolean(tool.FindProperty("strict"), Append(toolPath, "strict"), required: false, local, nullable: true);
            ValidateString(tool.FindProperty("description"), Append(toolPath, "description"), required: false, minLength1: false, local, nullable: true);
        });
    }

    private static void ValidateUnknownTool(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (tool, toolPath, local) =>
        {
            ValidateString(tool.FindProperty("type"), Append(toolPath, "type"), required: true, minLength1: true, local);
            if (local.HasAborted)
            {
                return;
            }

            if (GetString(tool, "type") == "function")
            {
                ForwardExplicitSchemaIssues(tool, toolPath, local, ValidateFunctionTool);
            }
        });
    }

    private static void ValidateToolUnion(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        IssueBuffer issues) =>
        ValidateUnion(node, path, issues, ValidateFunctionTool, ValidateUnknownTool);

    private static void ValidateStringLiteralUnionBranch(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        IssueBuffer issues,
        string literal) =>
        ValidateLiteral(node, path, literal, issues);

    private static void ValidateAllowedToolsChoice(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (choice, choicePath, local) =>
        {
            ValidateLiteral(choice.FindProperty("type"), Append(choicePath, "type"), "allowed_tools", local);
            ValidateEnum(choice.FindProperty("mode"), Append(choicePath, "mode"), AllowedToolsModeValues, required: true, local);
            ValidateArray(
                choice.FindProperty("tools"),
                Append(choicePath, "tools"),
                required: true,
                local,
                (element, index, elementIssues) =>
                    ValidateJsonObject(element, Append(Append(choicePath, "tools"), index), nullable: false, elementIssues));
        });
    }

    private static void ValidateBuiltInToolChoice(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (choice, choicePath, local) =>
            ValidateEnum(
                choice.FindProperty("type"),
                Append(choicePath, "type"),
                BuiltInToolChoiceValues,
                required: true,
                local));
    }

    private static void ValidateFunctionToolChoice(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (choice, choicePath, local) =>
        {
            ValidateLiteral(choice.FindProperty("type"), Append(choicePath, "type"), "function", local);
            ValidateString(choice.FindProperty("name"), Append(choicePath, "name"), required: true, minLength1: true, local);
        });
    }

    private static void ValidateMcpToolChoice(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (choice, choicePath, local) =>
        {
            ValidateLiteral(choice.FindProperty("type"), Append(choicePath, "type"), "mcp", local);
            ValidateString(choice.FindProperty("server_label"), Append(choicePath, "server_label"), required: true, minLength1: true, local);
            ValidateString(choice.FindProperty("name"), Append(choicePath, "name"), required: false, minLength1: true, local);
        });
    }

    private static void ValidateCustomToolChoice(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (choice, choicePath, local) =>
        {
            ValidateLiteral(choice.FindProperty("type"), Append(choicePath, "type"), "custom", local);
            ValidateString(choice.FindProperty("name"), Append(choicePath, "name"), required: true, minLength1: true, local);
        });
    }

    private static void ValidateToolChoiceUnion(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        IssueBuffer issues) =>
        ValidateUnion(
            node,
            path,
            issues,
            (candidate, candidatePath, local) => ValidateStringLiteralUnionBranch(candidate, candidatePath, local, "none"),
            (candidate, candidatePath, local) => ValidateStringLiteralUnionBranch(candidate, candidatePath, local, "auto"),
            (candidate, candidatePath, local) => ValidateStringLiteralUnionBranch(candidate, candidatePath, local, "required"),
            ValidateAllowedToolsChoice,
            ValidateBuiltInToolChoice,
            ValidateFunctionToolChoice,
            ValidateMcpToolChoice,
            ValidateCustomToolChoice);
}
