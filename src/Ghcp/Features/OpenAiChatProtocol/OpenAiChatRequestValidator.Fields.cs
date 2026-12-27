using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.OpenAiChatProtocol;

public sealed partial class OpenAiChatRequestValidator
{
    private const double MaximumSafeInteger = 9_007_199_254_740_991d;

    private static void ValidateModel(JsonRewriteNode root, List<OpenAiIssue> issues)
    {
        JsonRewriteNode? node = root.FindProperty("model");
        ValidateNonEmptyString(node, ["model"], issues);
    }

    private static void ValidateNonEmptyString(JsonRewriteNode? node, IReadOnlyList<object> path, List<OpenAiIssue> issues)
    {
        if (node is null)
        {
            AddIssue(issues, path, "invalid_type", "Invalid input: expected string, received undefined", "string");
            return;
        }

        if (node.Kind != JsonRewriteNodeKind.StringValue)
        {
            AddIssue(issues, path, "invalid_type", $"Invalid input: expected string, received {DescribeType(node)}", "string");
            return;
        }

        if (node.RawSpan().Span.SequenceEqual("\"\""u8))
        {
            AddIssue(issues, path, "too_small", "Too small: expected string to have >=1 characters");
        }
    }

    private static void ValidateOptionalString(JsonRewriteNode? node, IReadOnlyList<object> path, List<OpenAiIssue> issues)
    {
        if (node is null)
        {
            return;
        }

        if (node.Kind != JsonRewriteNodeKind.StringValue)
        {
            AddIssue(issues, path, "invalid_type", $"Invalid input: expected string, received {DescribeType(node)}", "string");
        }
    }

    private static void ValidateNullableString(JsonRewriteNode? node, IReadOnlyList<object> path, List<OpenAiIssue> issues)
    {
        if (node is null || node.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        if (node.Kind != JsonRewriteNodeKind.StringValue)
        {
            AddIssue(issues, path, "invalid_type", $"Invalid input: expected string, received {DescribeType(node)}", "string");
        }
    }

    private static void ValidateNullableBoolean(JsonRewriteNode? node, IReadOnlyList<object> path, List<OpenAiIssue> issues)
    {
        if (node is null || node.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        if (node.Kind is not (JsonRewriteNodeKind.True or JsonRewriteNodeKind.False))
        {
            AddIssue(issues, path, "invalid_type", $"Invalid input: expected boolean, received {DescribeType(node)}", "boolean");
        }
    }

    private static void ValidateNullableNumber(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        double? minimum,
        double? maximum,
        List<OpenAiIssue> issues)
    {
        if (node is null || node.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        ValidateNumberValue(node, path, minimum, maximum, issues);
    }

    private static void ValidateNumberValue(
        JsonRewriteNode node,
        IReadOnlyList<object> path,
        double? minimum,
        double? maximum,
        List<OpenAiIssue> issues)
    {
        if (node.Kind != JsonRewriteNodeKind.Number || !node.TryGetNumber(out double value) || !double.IsFinite(value))
        {
            string received = node.Kind == JsonRewriteNodeKind.Number ? "Infinity" : DescribeType(node);
            AddIssue(issues, path, "invalid_type", $"Invalid input: expected number, received {received}", "number");
            return;
        }

        if (minimum is { } min && value < min)
        {
            AddIssue(issues, path, "too_small", $"Too small: expected number to be >={min}");
        }
        else if (maximum is { } max && value > max)
        {
            AddIssue(issues, path, "too_big", $"Too big: expected number to be <={max}");
        }
    }

    private static void ValidateInteger(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        bool nullable,
        int? minimum,
        bool positive,
        List<OpenAiIssue> issues)
    {
        if (node is null || (nullable && node.Kind == JsonRewriteNodeKind.Null))
        {
            return;
        }

        if (node.Kind == JsonRewriteNodeKind.Null)
        {
            AddIssue(issues, path, "invalid_type", "Invalid input: expected number, received null", "number");
            return;
        }

        if (node.Kind != JsonRewriteNodeKind.Number || !node.TryGetNumber(out double value))
        {
            AddIssue(issues, path, "invalid_type", $"Invalid input: expected number, received {DescribeType(node)}", "number");
            return;
        }

        if (!double.IsFinite(value))
        {
            AddIssue(issues, path, "invalid_type", "Invalid input: expected number, received Infinity", "number");
            return;
        }

        if (value != Math.Truncate(value))
        {
            AddIssue(issues, path, "invalid_type", "Invalid input: expected int, received number", "int");
            return;
        }

        if (value > MaximumSafeInteger)
        {
            AddIssue(issues, path, "too_big", "Too big: expected int to be <=9007199254740991");
            return;
        }

        if (value < -MaximumSafeInteger)
        {
            AddIssue(issues, path, "too_small", "Too small: expected int to be >=-9007199254740991");
            if (!positive && minimum is null)
            {
                return;
            }
        }

        if (positive && value <= 0)
        {
            AddIssue(issues, path, "too_small", "Too small: expected number to be >0");
        }
        else if (minimum is { } min && value < min)
        {
            AddIssue(issues, path, "too_small", $"Too small: expected number to be >={min}");
        }
    }

    private static void ValidateTemperature(JsonRewriteNode root, List<OpenAiIssue> issues) =>
        ValidateNullableNumber(root.FindProperty("temperature"), ["temperature"], 0, 2, issues);

    private static void ValidateTopP(JsonRewriteNode root, List<OpenAiIssue> issues) =>
        ValidateNullableNumber(root.FindProperty("top_p"), ["top_p"], 0, 1, issues);

    private static void ValidateMaxTokens(
        JsonRewriteNode root,
        List<OpenAiIssue> issues,
        IReadOnlyList<object> path,
        string name) =>
        ValidateInteger(root.FindProperty(name), path, nullable: true, minimum: 0, positive: false, issues);

    private static void ValidateStop(JsonRewriteNode root, List<OpenAiIssue> issues)
    {
        JsonRewriteNode? node = root.FindProperty("stop");
        if (node is null || node.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        if (node.Kind == JsonRewriteNodeKind.StringValue)
        {
            return;
        }

        if (node.Kind == JsonRewriteNodeKind.Array)
        {
            bool hasInvalidElement = false;
            var elementIssues = new List<OpenAiIssue>();
            for (int index = 0; index < node.Elements!.Count; index++)
            {
                JsonRewriteNode element = node.Elements[index];
                if (element.Kind != JsonRewriteNodeKind.StringValue)
                {
                    hasInvalidElement = true;
                    elementIssues.Add(new OpenAiIssue(
                        ["stop", index],
                        "invalid_type",
                        $"Invalid input: expected string, received {DescribeType(element)}",
                        "string"));
                }
            }

            if (hasInvalidElement)
            {
                AddIssue(issues, ["stop"], "invalid_type", "Invalid input: expected string, received array", "string");
                issues.AddRange(elementIssues);
            }

            return;
        }

        string received = DescribeType(node);
        AddIssue(issues, ["stop"], "invalid_type", $"Invalid input: expected string, received {received}", "string");
        AddIssue(issues, ["stop"], "invalid_type", $"Invalid input: expected array, received {received}", "array");
    }

    private static void ValidateN(JsonRewriteNode root, List<OpenAiIssue> issues) =>
        ValidateInteger(root.FindProperty("n"), ["n"], nullable: true, minimum: null, positive: true, issues);

    private static void ValidateStream(JsonRewriteNode root, List<OpenAiIssue> issues) =>
        ValidateNullableBoolean(root.FindProperty("stream"), ["stream"], issues);

    private static void ValidatePenalty(
        JsonRewriteNode root,
        List<OpenAiIssue> issues,
        IReadOnlyList<object> path,
        string name) =>
        ValidateNullableNumber(root.FindProperty(name), path, -2, 2, issues);

    private static void ValidateLogitBias(JsonRewriteNode root, List<OpenAiIssue> issues)
    {
        JsonRewriteNode? node = root.FindProperty("logit_bias");
        if (node is null || node.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        if (node.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            AddIssue(issues, ["logit_bias"], "invalid_type", $"Invalid input: expected record, received {DescribeType(node)}", "record");
            return;
        }

        foreach (JsonRewriteProperty property in node.Properties!)
        {
            if (!IsDigits(property.Name))
            {
                AddIssue(
                    issues,
                    ["logit_bias", property.Name],
                    "invalid_format",
                    "Invalid string: must match pattern /^\\d+$/");
                continue;
            }

            ValidateNumberValue(property.Value, ["logit_bias", property.Name], -100, 100, issues);
        }
    }

    private static bool IsDigits(string value)
    {
        if (value.Length == 0)
        {
            return false;
        }

        foreach (char character in value)
        {
            if (character is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }

    private static void ValidateLogprobs(JsonRewriteNode root, List<OpenAiIssue> issues) =>
        ValidateNullableBoolean(root.FindProperty("logprobs"), ["logprobs"], issues);

    private static void ValidateResponseFormat(
        JsonRewriteNode root,
        List<OpenAiIssue> issues,
        bool allowTranslatedResponseFormat)
    {
        JsonRewriteNode? node = root.FindProperty("response_format");
        if (node is null || node.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        if (node.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            AddIssue(
                issues,
                ["response_format"],
                "invalid_type",
                $"Invalid input: expected object, received {DescribeType(node)}",
                "object");
            return;
        }

        JsonRewriteNode? type = node.FindProperty("type");
        string? typeText = type is { Kind: JsonRewriteNodeKind.StringValue } && type.TryGetString(out string? text)
            ? text
            : null;
        if (!allowTranslatedResponseFormat)
        {
            if (typeText != "json_object")
            {
                AddIssue(issues, ["response_format", "type"], "invalid_value", "Invalid input: expected \"json_object\"");
            }

            return;
        }

        if (typeText == "json_schema")
        {
            ValidateChatJsonSchema(node.FindProperty("json_schema"), issues);
            return;
        }

        if (typeText is not ("text" or "json_object"))
        {
            AddIssue(
                issues,
                ["response_format", "type"],
                "invalid_value",
                "Invalid input: expected \"text\", \"json_object\", or \"json_schema\"");
        }
    }

    private static void ValidateChatJsonSchema(JsonRewriteNode? schema, List<OpenAiIssue> issues)
    {
        if (schema is not { Kind: JsonRewriteNodeKind.ObjectValue } value)
        {
            AddIssue(
                issues,
                ["response_format", "json_schema"],
                "invalid_type",
                $"Invalid input: expected json_schema object, received {DescribeType(schema)}",
                "object");
            return;
        }

        JsonRewriteNode? name = value.FindProperty("name");
        if (name is not { Kind: JsonRewriteNodeKind.StringValue }
            || !name.TryGetString(out string? nameText)
            || string.IsNullOrEmpty(nameText))
        {
            AddIssue(
                issues,
                ["response_format", "json_schema", "name"],
                "invalid_value",
                "Invalid input: expected non-empty string for json_schema.name");
        }

        JsonRewriteNode? rootSchema = value.FindProperty("schema");
        if (rootSchema is not { Kind: JsonRewriteNodeKind.ObjectValue })
        {
            AddIssue(
                issues,
                ["response_format", "json_schema", "schema"],
                "invalid_type",
                $"Invalid input: expected object for json_schema.schema, received {DescribeType(rootSchema)}",
                "object");
        }
    }

    private static void ValidateSeed(JsonRewriteNode root, List<OpenAiIssue> issues) =>
        ValidateInteger(root.FindProperty("seed"), ["seed"], nullable: true, minimum: null, positive: false, issues);

    private static void ValidateTools(JsonRewriteNode root, List<OpenAiIssue> issues)
    {
        JsonRewriteNode? node = root.FindProperty("tools");
        if (node is null || node.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        if (node.Kind != JsonRewriteNodeKind.Array)
        {
            AddIssue(issues, ["tools"], "invalid_type", $"Invalid input: expected array, received {DescribeType(node)}", "array");
            return;
        }

        for (int index = 0; index < node.Elements!.Count; index++)
        {
            ValidateToolSchema(node.Elements[index], ["tools", index], issues);
        }
    }

    private static void ValidateToolSchema(JsonRewriteNode node, IReadOnlyList<object> path, List<OpenAiIssue> issues)
    {
        if (node.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            AddIssue(issues, path, "invalid_type", $"Invalid input: expected object, received {DescribeType(node)}", "object");
            return;
        }

        JsonRewriteNode? type = node.FindProperty("type");
        if (type is null || type.Kind != JsonRewriteNodeKind.StringValue || !type.TryGetString(out string? typeText) || typeText != "function")
        {
            AddIssue(issues, Append(path, "type"), "invalid_value", "Invalid input: expected \"function\"");
        }

        JsonRewriteNode? function = node.FindProperty("function");
        if (function is null || function.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            AddIssue(
                issues,
                Append(path, "function"),
                "invalid_type",
                $"Invalid input: expected object, received {DescribeType(function)}",
                "object");
            return;
        }

        ValidateNonEmptyString(function.FindProperty("name"), Append(Append(path, "function"), "name"), issues);
        ValidateOptionalString(function.FindProperty("description"), Append(Append(path, "function"), "description"), issues);
        JsonRewriteNode? parameters = function.FindProperty("parameters");
        IReadOnlyList<object> parametersPath = Append(Append(path, "function"), "parameters");
        if (parameters is null || parameters.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            AddIssue(
                issues,
                parametersPath,
                "invalid_type",
                $"Invalid input: expected object, received {DescribeType(parameters)}",
                "object");
            return;
        }

        ValidateObjectSchemaType(parameters, parametersPath, issues);
    }

    private static void ValidateObjectSchemaType(JsonRewriteNode parameters, IReadOnlyList<object> path, List<OpenAiIssue> issues)
    {
        JsonRewriteNode? type = parameters.FindProperty("type");
        if (type is null)
        {
            return;
        }

        if (type.Kind != JsonRewriteNodeKind.StringValue || !type.TryGetString(out string? text) || text != "object")
        {
            AddIssue(issues, path, "custom", "tool function.parameters must describe an object");
        }
    }

    private static void ValidateFunctions(JsonRewriteNode root, List<OpenAiIssue> issues)
    {
        JsonRewriteNode? node = root.FindProperty("functions");
        if (node is null || node.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        if (node.Kind != JsonRewriteNodeKind.Array)
        {
            AddIssue(issues, ["functions"], "invalid_type", $"Invalid input: expected array, received {DescribeType(node)}", "array");
            return;
        }

        for (int index = 0; index < node.Elements!.Count; index++)
        {
            ValidateLegacyFunction(node.Elements[index], ["functions", index], issues);
        }
    }

    private static void ValidateLegacyFunction(JsonRewriteNode node, IReadOnlyList<object> path, List<OpenAiIssue> issues)
    {
        if (node.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            AddIssue(issues, path, "invalid_type", $"Invalid input: expected object, received {DescribeType(node)}", "object");
            return;
        }

        ValidateNonEmptyString(node.FindProperty("name"), Append(path, "name"), issues);
        ValidateOptionalString(node.FindProperty("description"), Append(path, "description"), issues);
        JsonRewriteNode? parameters = node.FindProperty("parameters");
        if (parameters is null)
        {
            return;
        }

        IReadOnlyList<object> parametersPath = Append(path, "parameters");
        if (parameters.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            AddIssue(
                issues,
                parametersPath,
                "invalid_type",
                $"Invalid input: expected object, received {DescribeType(parameters)}",
                "object");
            return;
        }

        ValidateObjectSchemaType(parameters, parametersPath, issues);
    }

    private static void ValidateToolChoice(JsonRewriteNode root, List<OpenAiIssue> issues)
    {
        JsonRewriteNode? node = root.FindProperty("tool_choice");
        if (node is null || node.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        if (node.Kind == JsonRewriteNodeKind.StringValue && node.TryGetString(out string? choice)
            && choice is "none" or "auto" or "required")
        {
            return;
        }

        if (node.Kind == JsonRewriteNodeKind.ObjectValue)
        {
            var objectIssues = new List<OpenAiIssue>();
            JsonRewriteNode? type = node.FindProperty("type");
            if (type is null || type.Kind != JsonRewriteNodeKind.StringValue || !type.TryGetString(out string? typeText) || typeText != "function")
            {
                AddIssue(objectIssues, ["tool_choice", "type"], "invalid_value", "Invalid input: expected \"function\"");
            }

            JsonRewriteNode? function = node.FindProperty("function");
            if (function is null || function.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                AddIssue(
                    objectIssues,
                    ["tool_choice", "function"],
                    "invalid_type",
                    $"Invalid input: expected object, received {DescribeType(function)}",
                    "object");
            }
            else
            {
                ValidateNonEmptyString(
                    function.FindProperty("name"),
                    ["tool_choice", "function", "name"],
                    objectIssues);
            }

            if (objectIssues.Count == 0)
            {
                return;
            }

            if (objectIssues.Any(static issue => issue.Aborted))
            {
                AddLiteralChoiceIssues(issues, node);
                issues.AddRange(objectIssues);
            }
            else
            {
                issues.AddRange(objectIssues);
            }

            return;
        }

        AddLiteralChoiceIssues(issues, node);
        string received = DescribeType(node);
        AddIssue(issues, ["tool_choice"], "invalid_type", $"Invalid input: expected object, received {received}", "object");

        static void AddLiteralChoiceIssues(List<OpenAiIssue> target, JsonRewriteNode ignored)
        {
            _ = ignored;
            AddIssue(target, ["tool_choice"], "invalid_value", "Invalid input: expected \"none\"");
            AddIssue(target, ["tool_choice"], "invalid_value", "Invalid input: expected \"auto\"");
            AddIssue(target, ["tool_choice"], "invalid_value", "Invalid input: expected \"required\"");
        }
    }

    private static void ValidateFunctionCall(JsonRewriteNode root, List<OpenAiIssue> issues)
    {
        JsonRewriteNode? node = root.FindProperty("function_call");
        if (node is null || node.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        JsonRewriteNode? toolChoice = root.FindProperty("tool_choice");
        if (toolChoice is not null && toolChoice.Kind != JsonRewriteNodeKind.Null)
        {
            return;
        }

        if (node.Kind == JsonRewriteNodeKind.StringValue)
        {
            if (!node.TryGetString(out string? text) || text is not ("none" or "auto"))
            {
                AddIssue(issues, ["function_call"], "invalid_value", "Invalid input: expected \"none\"");
            }

            return;
        }

        if (node.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            AddIssue(issues, ["function_call"], "invalid_type", $"Invalid input: expected object, received {DescribeType(node)}", "object");
            return;
        }

        ValidateNonEmptyString(node.FindProperty("name"), ["function_call", "name"], issues);
    }

    private static void ValidateUser(JsonRewriteNode root, List<OpenAiIssue> issues) =>
        ValidateNullableString(root.FindProperty("user"), ["user"], issues);

    private static void ValidateReasoningEffort(JsonRewriteNode root, List<OpenAiIssue> issues)
    {
        JsonRewriteNode? node = root.FindProperty("reasoning_effort");
        if (node is null || node.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        if (node.Kind != JsonRewriteNodeKind.StringValue || !node.TryGetString(out string? value)
            || Array.IndexOf(ReasoningEfforts, value) < 0)
        {
            AddIssue(
                issues,
                ["reasoning_effort"],
                "invalid_value",
                "Invalid option: expected one of \"none\"|\"minimal\"|\"low\"|\"medium\"|\"high\"|\"xhigh\"|\"max\"");
        }
    }

    private static void ValidateThinkingBudget(JsonRewriteNode root, List<OpenAiIssue> issues) =>
        ValidateInteger(root.FindProperty("thinking_budget"), ["thinking_budget"], nullable: true, minimum: null, positive: true, issues);

    private static bool DeclaresTool(JsonRewriteNode root, string? name) =>
        EffectiveToolDeclarations.Declares(root, name);

    private static void ValidateFunctionCallReference(JsonRewriteNode root, List<OpenAiIssue> issues)
    {
        JsonRewriteNode? functionCall = root.FindProperty("function_call");
        if (functionCall is null || functionCall.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return;
        }

        JsonRewriteNode? toolChoice = root.FindProperty("tool_choice");
        if (toolChoice is not null && toolChoice.Kind != JsonRewriteNodeKind.Null)
        {
            return;
        }

        string? name = functionCall.FindProperty("name") is { Kind: JsonRewriteNodeKind.StringValue } nameNode
            && nameNode.TryGetString(out string? text)
                ? text
                : null;

        if (!DeclaresTool(root, name))
        {
            AddIssue(
                issues,
                ["function_call", "name"],
                "custom",
                "function_call.name must reference a declared function");
        }
    }

    private static void ValidateToolChoiceReference(JsonRewriteNode root, List<OpenAiIssue> issues)
    {
        JsonRewriteNode? toolChoice = root.FindProperty("tool_choice");
        if (toolChoice is null || toolChoice.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return;
        }

        JsonRewriteNode? function = toolChoice.FindProperty("function");
        if (function is null)
        {
            return;
        }

        string? name = function.FindProperty("name") is { Kind: JsonRewriteNodeKind.StringValue } nameNode
            && nameNode.TryGetString(out string? text)
                ? text
                : null;

        bool declared = DeclaresTool(root, name);

        if (!declared)
        {
            AddIssue(
                issues,
                ["tool_choice", "function", "name"],
                "custom",
                "tool_choice.function.name must reference a declared tool");
        }
    }
}
