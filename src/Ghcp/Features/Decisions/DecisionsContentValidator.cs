using System.Text;
using System.Text.Json;
using Ghcp.Kernel.Decisions;
using Ghcp.Kernel.JsJson;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.Decisions;

/// <summary>Content-part validation shared by Decisions messages, tool outputs and question instructions.</summary>
internal static class DecisionsContentValidator
{
    internal static DecisionContentPart? ValidatePart(
        JsonRewriteNode node,
        IReadOnlyList<object> path,
        List<DecisionsRequestValidator.DecisionIssue> issues,
        bool questionInstruction,
        bool outputOnly = false)
    {
        if (node.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            DecisionsRequestValidator.AddIssue(issues, path, "invalid_type",
                $"Invalid input: expected object, received {DecisionsRequestValidator.DescribeType(node)}", "object");
            return null;
        }

        string[] allowedTypes = questionInstruction
            ? ["input_text", "input_image", "input_json"]
            : outputOnly ? ["input_text", "input_image"] : ["input_text", "input_image", "input_json", "output_text", "refusal"];
        string? type = DecisionsRequestValidator.ReadString(node.FindProperty("type"));
        if (type is null || Array.IndexOf(allowedTypes, type) < 0)
        {
            string expected = string.Join(" | ", allowedTypes.Select(static value => $"'{value}'"));
            DecisionsRequestValidator.AddIssue(
                issues, DecisionsRequestValidator.Append(path, "type"), "invalid_union",
                $"Invalid discriminator value. Expected {expected}");
            return null;
        }

        int before = issues.Count;
        switch (type)
        {
            case "input_text":
                {
                    DecisionsRequestValidator.AddUnknownKeyIssue(node, ["type", "text", "prompt_cache_breakpoint"], path, issues);
                    string? text = DecisionsRequestValidator.ValidateRequiredString(
                        node.FindProperty("text"), DecisionsRequestValidator.Append(path, "text"), 0,
                        DecisionsRequestValidator.MaxInputString, issues: issues);
                    bool hasBreakpoint = false;
                    string? breakpointMode = null;
                    ValidatePromptCacheBreakpoint(
                        node.FindProperty("prompt_cache_breakpoint"),
                        DecisionsRequestValidator.Append(path, "prompt_cache_breakpoint"),
                        issues, out hasBreakpoint, out breakpointMode);
                    if (issues.Count != before)
                    {
                        return null;
                    }

                    return DecisionContentPart.ForText(text!, hasBreakpoint, breakpointMode);
                }
            case "input_image":
                {
                    DecisionsRequestValidator.AddUnknownKeyIssue(
                        node, ["type", "image_url", "detail", "prompt_cache_breakpoint"], path, issues);
                    string? imageUrl = DecisionsRequestValidator.ValidateRequiredString(
                        node.FindProperty("image_url"), DecisionsRequestValidator.Append(path, "image_url"),
                        1, 1_073_741_824, issues: issues);
                    string? detail = DecisionsRequestValidator.ValidateOptionalNullableEnum(
                        node.FindProperty("detail"), DecisionsRequestValidator.Append(path, "detail"),
                        ["low", "high", "auto", "original"], issues);
                    bool hasBreakpoint = false;
                    string? breakpointMode = null;
                    ValidatePromptCacheBreakpoint(
                        node.FindProperty("prompt_cache_breakpoint"),
                        DecisionsRequestValidator.Append(path, "prompt_cache_breakpoint"),
                        issues, out hasBreakpoint, out breakpointMode);
                    if (issues.Count != before)
                    {
                        return null;
                    }

                    return DecisionContentPart.ForImage(imageUrl!, detail, hasBreakpoint, breakpointMode);
                }
            case "input_json":
                {
                    DecisionsRequestValidator.AddUnknownKeyIssue(node, ["type", "data"], path, issues);
                    JsonRewriteNode? dataNode = node.FindProperty("data");
                    IReadOnlyList<object> dataPath = DecisionsRequestValidator.Append(path, "data");
                    if (dataNode is null)
                    {
                        DecisionsRequestValidator.AddIssue(issues, dataPath, "invalid_type",
                            "Invalid input: expected object, received undefined", "object");
                    }
                    else
                    {
                        ValidateJsonData(dataNode, dataPath, issues);
                    }

                    if (issues.Count != before)
                    {
                        return null;
                    }

                    return DecisionContentPart.ForJson(dataNode!.RawSpan());
                }
            case "output_text":
                {
                    DecisionsRequestValidator.AddUnknownKeyIssue(node, ["type", "text"], path, issues);
                    string? text = DecisionsRequestValidator.ValidateRequiredString(
                        node.FindProperty("text"), DecisionsRequestValidator.Append(path, "text"), 0,
                        DecisionsRequestValidator.MaxInputString, issues: issues);
                    if (issues.Count != before)
                    {
                        return null;
                    }

                    return DecisionContentPart.ForOutputText(text!);
                }
            default:
                {
                    DecisionsRequestValidator.AddUnknownKeyIssue(node, ["type", "refusal"], path, issues);
                    string? refusal = DecisionsRequestValidator.ValidateRequiredString(
                        node.FindProperty("refusal"), DecisionsRequestValidator.Append(path, "refusal"), 0,
                        DecisionsRequestValidator.MaxInputString, issues: issues);
                    if (issues.Count != before)
                    {
                        return null;
                    }

                    return DecisionContentPart.ForRefusal(refusal!);
                }
        }
    }

    private static void ValidatePromptCacheBreakpoint(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        List<DecisionsRequestValidator.DecisionIssue> issues,
        out bool hasBreakpoint,
        out string? mode)
    {
        hasBreakpoint = false;
        mode = null;
        if (node is null || node.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        hasBreakpoint = true;
        if (node.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            DecisionsRequestValidator.AddIssue(issues, path, "invalid_type",
                $"Invalid input: expected object, received {DecisionsRequestValidator.DescribeType(node)}", "object");
            return;
        }

        DecisionsRequestValidator.AddUnknownKeyIssue(node, ["mode"], path, issues);
        JsonRewriteNode? modeNode = node.FindProperty("mode");
        if (modeNode is null || modeNode.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        mode = DecisionsRequestValidator.ValidateEnum(
            modeNode, DecisionsRequestValidator.Append(path, "mode"), ["explicit"], issues);
    }

    private static void ValidateJsonData(
        JsonRewriteNode dataNode,
        IReadOnlyList<object> path,
        List<DecisionsRequestValidator.DecisionIssue> issues)
    {
        bool shapeOk = dataNode.Kind == JsonRewriteNodeKind.ObjectValue
            || (dataNode.Kind == JsonRewriteNodeKind.Array
                && (dataNode.Elements ?? []).All(static element => element.Kind == JsonRewriteNodeKind.ObjectValue));
        if (!shapeOk)
        {
            DecisionsRequestValidator.AddIssue(
                issues, path, "custom", "input_json.data must be an object or an array of objects");
            return;
        }

        int values = 0;
        int maxDepth = 0;
        bool depthOverflow = false;
        bool valueOverflow = false;
        void Walk(JsonRewriteNode value, int depth)
        {
            values++;
            if (depth > DecisionsRequestValidator.MaxJsonContainerLevels)
            {
                depthOverflow = true;
                maxDepth = depth;
                return;
            }

            if (values > DecisionsRequestValidator.MaxJsonValues)
            {
                valueOverflow = true;
                return;
            }

            if (value.Kind is JsonRewriteNodeKind.ObjectValue or JsonRewriteNodeKind.Array)
            {
                maxDepth = Math.Max(maxDepth, depth);
                if (value.Kind == JsonRewriteNodeKind.Array)
                {
                    foreach (JsonRewriteNode item in value.Elements ?? [])
                    {
                        Walk(item, depth + 1);
                    }

                    return;
                }

                foreach (JsonRewriteProperty property in value.Properties!)
                {
                    Walk(property.Value, depth + 1);
                }
            }
        }

        Walk(dataNode, 1);
        if (depthOverflow || maxDepth > DecisionsRequestValidator.MaxJsonContainerLevels)
        {
            DecisionsRequestValidator.AddIssue(issues, path, "custom",
                $"input_json.data exceeds {DecisionsRequestValidator.MaxJsonContainerLevels} container levels");
        }

        if (valueOverflow || values > DecisionsRequestValidator.MaxJsonValues)
        {
            DecisionsRequestValidator.AddIssue(issues, path, "custom",
                $"input_json.data exceeds {DecisionsRequestValidator.MaxJsonValues} values");
        }

        if (depthOverflow || valueOverflow)
        {
            return;
        }

        try
        {
            string compact = JsJsonWriter.Stringify(dataNode.RawSpan().Span);
            if (Encoding.UTF8.GetByteCount(compact) > DecisionsRequestValidator.MaxJsonPartBytes)
            {
                DecisionsRequestValidator.AddIssue(issues, path, "custom",
                    $"input_json.data exceeds {DecisionsRequestValidator.MaxJsonPartBytes} compact UTF-8 bytes");
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or EncoderFallbackException)
        {
            DecisionsRequestValidator.AddIssue(issues, path, "custom", "input_json.data is not serializable JSON");
        }
    }
}
