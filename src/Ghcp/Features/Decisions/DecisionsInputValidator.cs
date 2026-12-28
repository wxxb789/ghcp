using Ghcp.Kernel.Decisions;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.Decisions;

/// <summary>Decisions input item validation: messages, function/custom tool calls and tool outputs.</summary>
internal static class DecisionsInputValidator
{
    internal static DecisionInputItem? ValidateInputItem(
        JsonRewriteNode node,
        IReadOnlyList<object> path,
        List<DecisionsRequestValidator.DecisionIssue> issues)
    {
        if (node.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            DecisionsRequestValidator.AddIssue(issues, path, "invalid_type",
                $"Invalid input: expected object, received {DecisionsRequestValidator.DescribeType(node)}", "object");
            return null;
        }

        string? type = DecisionsRequestValidator.ReadString(node.FindProperty("type"));
        int before = issues.Count;
        if (type == "function_call")
        {
            return ValidateFunctionCall(node, path, issues, before, custom: false);
        }

        if (type == "function_call_output")
        {
            return ValidateToolOutput(node, path, issues, before, custom: false);
        }

        if (type == "custom_tool_call")
        {
            return ValidateFunctionCall(node, path, issues, before, custom: true);
        }

        if (type == "custom_tool_call_output")
        {
            return ValidateToolOutput(node, path, issues, before, custom: true);
        }

        if (type is null or "message")
        {
            return ValidateMessage(node, path, issues, before, type is not null);
        }

        DecisionsRequestValidator.AddIssue(issues, DecisionsRequestValidator.Append(path, "type"), "invalid_union",
            "Invalid discriminator value. Expected 'message' | 'function_call' | 'function_call_output' | 'custom_tool_call' | 'custom_tool_call_output'");
        return null;
    }

    private static DecisionInputItem? ValidateMessage(
        JsonRewriteNode node,
        IReadOnlyList<object> path,
        List<DecisionsRequestValidator.DecisionIssue> issues,
        int before,
        bool typePresent)
    {
        DecisionsRequestValidator.AddUnknownKeyIssue(node, ["type", "role", "content", "phase"], path, issues);
        if (typePresent)
        {
            JsonRewriteNode? typeNode = node.FindProperty("type");
            if (typeNode is null || typeNode.Kind != JsonRewriteNodeKind.StringValue
                || !typeNode.TryGetString(out string? typeValue) || typeValue != "message")
            {
                DecisionsRequestValidator.AddIssue(
                    issues, DecisionsRequestValidator.Append(path, "type"), "invalid_value",
                    "Invalid option: expected one of \"message\"");
            }
        }

        string? role = DecisionsRequestValidator.ValidateEnum(
            node.FindProperty("role"), DecisionsRequestValidator.Append(path, "role"),
            ["user", "developer", "system", "assistant"], issues);
        string? contentText = null;
        List<DecisionContentPart>? contentParts = null;
        JsonRewriteNode? contentNode = node.FindProperty("content");
        IReadOnlyList<object> contentPath = DecisionsRequestValidator.Append(path, "content");
        if (contentNode is null)
        {
            DecisionsRequestValidator.AddUnionTypeIssues(issues, contentPath, "undefined");
        }
        else if (contentNode.Kind == JsonRewriteNodeKind.StringValue)
        {
            contentText = DecisionsRequestValidator.ValidateStringValue(
                contentNode, contentPath, 0, DecisionsRequestValidator.MaxInputString, issues: issues);
        }
        else if (contentNode.Kind == JsonRewriteNodeKind.Array)
        {
            List<JsonRewriteNode> elements = contentNode.Elements ?? [];
            DecisionsRequestValidator.ValidateArrayBounds(elements.Count, 0, 16_384, contentPath, issues);
            contentParts = [];
            int index = 0;
            foreach (JsonRewriteNode element in elements)
            {
                DecisionContentPart? part = DecisionsContentValidator.ValidatePart(
                    element, DecisionsRequestValidator.Append(contentPath, index), issues, questionInstruction: false);
                if (part is not null)
                {
                    contentParts.Add(part);
                }

                index++;
            }
        }
        else
        {
            DecisionsRequestValidator.AddUnionTypeIssues(issues, contentPath, DecisionsRequestValidator.DescribeType(contentNode));
        }

        string? phase = null;
        JsonRewriteNode? phaseNode = node.FindProperty("phase");
        if (phaseNode is not null && phaseNode.Kind != JsonRewriteNodeKind.Null)
        {
            phase = DecisionsRequestValidator.ValidateEnum(
                phaseNode, DecisionsRequestValidator.Append(path, "phase"), ["commentary", "final_answer"], issues);
        }

        if (issues.Count != before)
        {
            return null;
        }

        return DecisionInputItem.ForMessage(role!, contentText, contentParts, phase);
    }

    private static DecisionInputItem? ValidateFunctionCall(
        JsonRewriteNode node,
        IReadOnlyList<object> path,
        List<DecisionsRequestValidator.DecisionIssue> issues,
        int before,
        bool custom)
    {
        DecisionsRequestValidator.AddUnknownKeyIssue(
            node, ["type", custom ? "input" : "arguments", "call_id", "name", "id", "namespace", "status"], path, issues);
        string? arguments = DecisionsRequestValidator.ValidateRequiredString(
            node.FindProperty(custom ? "input" : "arguments"),
            DecisionsRequestValidator.Append(path, custom ? "input" : "arguments"), 0, 1_048_576, issues: issues);
        string? callId = DecisionsRequestValidator.ValidateRequiredString(
            node.FindProperty("call_id"), DecisionsRequestValidator.Append(path, "call_id"), 1, 64, issues: issues);
        string? name = DecisionsRequestValidator.ValidateRequiredString(
            node.FindProperty("name"), DecisionsRequestValidator.Append(path, "name"), 1, custom ? 64 : 128,
            pattern: custom ? "^[\\w-]+$" : "^[\\w.-]+$", issues: issues);
        string? id = DecisionsRequestValidator.ValidateOptionalNullableString(
            node.FindProperty("id"), DecisionsRequestValidator.Append(path, "id"), 1_048_576, issues);
        string? namespaceValue = DecisionsRequestValidator.ValidateOptionalNullableString(
            node.FindProperty("namespace"), DecisionsRequestValidator.Append(path, "namespace"), 64,
            issues, pattern: "^[\\w-]+$");
        string? status = DecisionsRequestValidator.ValidateOptionalNullableEnum(
            node.FindProperty("status"), DecisionsRequestValidator.Append(path, "status"),
            ["in_progress", "completed", "incomplete"], issues);
        if (issues.Count != before)
        {
            return null;
        }

        return custom
            ? DecisionInputItem.ForCustomToolCall(arguments!, callId!, name!, id, namespaceValue, status)
            : DecisionInputItem.ForFunctionCall(arguments!, callId!, name!, id, namespaceValue, status);
    }

    private static DecisionInputItem? ValidateToolOutput(
        JsonRewriteNode node,
        IReadOnlyList<object> path,
        List<DecisionsRequestValidator.DecisionIssue> issues,
        int before,
        bool custom)
    {
        DecisionsRequestValidator.AddUnknownKeyIssue(node, ["type", "output", "call_id", "id", "status"], path, issues);
        string? outputText = null;
        List<DecisionContentPart>? outputParts = null;
        JsonRewriteNode? outputNode = node.FindProperty("output");
        IReadOnlyList<object> outputPath = DecisionsRequestValidator.Append(path, "output");
        if (outputNode is null)
        {
            DecisionsRequestValidator.AddUnionTypeIssues(issues, outputPath, "undefined");
        }
        else if (outputNode.Kind == JsonRewriteNodeKind.StringValue)
        {
            outputText = DecisionsRequestValidator.ValidateStringValue(
                outputNode, outputPath, 0, DecisionsRequestValidator.MaxInputString, issues: issues);
        }
        else if (outputNode.Kind == JsonRewriteNodeKind.Array)
        {
            List<JsonRewriteNode> elements = outputNode.Elements ?? [];
            DecisionsRequestValidator.ValidateArrayBounds(elements.Count, 0, 16_384, outputPath, issues);
            outputParts = [];
            int index = 0;
            foreach (JsonRewriteNode element in elements)
            {
                DecisionContentPart? part = DecisionsContentValidator.ValidatePart(
                    element, DecisionsRequestValidator.Append(outputPath, index), issues,
                    questionInstruction: false, outputOnly: true);
                if (part is not null)
                {
                    outputParts.Add(part);
                }

                index++;
            }
        }
        else
        {
            DecisionsRequestValidator.AddUnionTypeIssues(
                issues, outputPath, DecisionsRequestValidator.DescribeType(outputNode));
        }

        string? callId = DecisionsRequestValidator.ValidateRequiredString(
            node.FindProperty("call_id"), DecisionsRequestValidator.Append(path, "call_id"), 1, 64, issues: issues);
        string? id = DecisionsRequestValidator.ValidateOptionalNullableString(
            node.FindProperty("id"), DecisionsRequestValidator.Append(path, "id"), 1_048_576, issues);
        string? status = DecisionsRequestValidator.ValidateOptionalNullableEnum(
            node.FindProperty("status"), DecisionsRequestValidator.Append(path, "status"),
            ["in_progress", "completed", "incomplete"], issues);
        if (issues.Count != before)
        {
            return null;
        }

        return custom
            ? DecisionInputItem.ForCustomToolCallOutput(callId!, outputText, outputParts, id, status)
            : DecisionInputItem.ForFunctionCallOutput(callId!, outputText, outputParts, id, status);
    }
}
