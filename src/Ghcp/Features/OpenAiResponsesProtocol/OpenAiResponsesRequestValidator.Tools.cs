using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.OpenAiResponsesProtocol;

public sealed partial class OpenAiResponsesRequestValidator
{
    private static void ValidateFunctionTool(
        JsonRewriteNode? node,
        ResponsesPath path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (tool, toolPath, local) =>
        {
            ValidateLiteral(tool.FindProperty("type"), toolPath.Then("type"), "function", local);
            ValidateString(tool.FindProperty("name"), toolPath.Then("name"), required: true, minLength1: true, local);
            if (tool.FindProperty("parameters") is { } parameters)
            {
                ValidateJsonObject(parameters, toolPath.Then("parameters"), nullable: true, local);
            }

            ValidateBoolean(tool.FindProperty("strict"), toolPath.Then("strict"), required: false, local, nullable: true);
            ValidateString(tool.FindProperty("description"), toolPath.Then("description"), required: false, minLength1: false, local, nullable: true);
        });
    }

    private static void ValidateUnknownTool(
        JsonRewriteNode? node,
        ResponsesPath path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (tool, toolPath, local) =>
        {
            ValidateString(tool.FindProperty("type"), toolPath.Then("type"), required: true, minLength1: true, local);
            if (local.HasAborted)
            {
                return;
            }

            if (IsString(tool, "type", "function"))
            {
                ForwardExplicitSchemaIssues(tool, toolPath, local, ValidateFunctionTool);
            }
        });
    }

    private static void ValidateToolUnion(
        JsonRewriteNode? node,
        ResponsesPath path,
        IssueBuffer issues) =>
        ValidateUnion(node, path, issues, ValidateFunctionTool, ValidateUnknownTool);

    private static void ValidateStringLiteralUnionBranch(
        JsonRewriteNode? node,
        ResponsesPath path,
        IssueBuffer issues,
        string literal) =>
        ValidateLiteral(node, path, literal, issues);

    private static void ValidateAllowedToolsChoice(
        JsonRewriteNode? node,
        ResponsesPath path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (choice, choicePath, local) =>
        {
            ValidateLiteral(choice.FindProperty("type"), choicePath.Then("type"), "allowed_tools", local);
            ValidateEnum(choice.FindProperty("mode"), choicePath.Then("mode"), AllowedToolsModeValues, required: true, local);
            ValidateArray(
                choice.FindProperty("tools"),
                choicePath.Then("tools"),
                required: true,
                local,
                static (element, elementPath, elementIssues) =>
                    ValidateJsonObject(element, elementPath, nullable: false, elementIssues));
        });
    }

    private static void ValidateBuiltInToolChoice(
        JsonRewriteNode? node,
        ResponsesPath path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (choice, choicePath, local) =>
            ValidateEnum(
                choice.FindProperty("type"),
                choicePath.Then("type"),
                BuiltInToolChoiceValues,
                required: true,
                local));
    }

    private static void ValidateFunctionToolChoice(
        JsonRewriteNode? node,
        ResponsesPath path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (choice, choicePath, local) =>
        {
            ValidateLiteral(choice.FindProperty("type"), choicePath.Then("type"), "function", local);
            ValidateString(choice.FindProperty("name"), choicePath.Then("name"), required: true, minLength1: true, local);
        });
    }

    private static void ValidateMcpToolChoice(
        JsonRewriteNode? node,
        ResponsesPath path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (choice, choicePath, local) =>
        {
            ValidateLiteral(choice.FindProperty("type"), choicePath.Then("type"), "mcp", local);
            ValidateString(choice.FindProperty("server_label"), choicePath.Then("server_label"), required: true, minLength1: true, local);
            ValidateString(choice.FindProperty("name"), choicePath.Then("name"), required: false, minLength1: true, local);
        });
    }

    private static void ValidateCustomToolChoice(
        JsonRewriteNode? node,
        ResponsesPath path,
        IssueBuffer issues)
    {
        ValidateObject(node, path, required: true, issues, (choice, choicePath, local) =>
        {
            ValidateLiteral(choice.FindProperty("type"), choicePath.Then("type"), "custom", local);
            ValidateString(choice.FindProperty("name"), choicePath.Then("name"), required: true, minLength1: true, local);
        });
    }

    private static void ValidateToolChoiceUnion(
        JsonRewriteNode? node,
        ResponsesPath path,
        IssueBuffer issues) =>
        ValidateUnion(
            node,
            path,
            issues,
            static (candidate, candidatePath, local) => ValidateStringLiteralUnionBranch(candidate, candidatePath, local, "none"),
            static (candidate, candidatePath, local) => ValidateStringLiteralUnionBranch(candidate, candidatePath, local, "auto"),
            static (candidate, candidatePath, local) => ValidateStringLiteralUnionBranch(candidate, candidatePath, local, "required"),
            ValidateAllowedToolsChoice,
            ValidateBuiltInToolChoice,
            ValidateFunctionToolChoice,
            ValidateMcpToolChoice,
            ValidateCustomToolChoice);
}
