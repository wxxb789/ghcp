using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.AnthropicMessagesProtocol;

public sealed partial class AnthropicMessagesRequestValidator
{
    private const double MaximumSafeInteger = 9_007_199_254_740_991d;

    private static void ValidateModel(JsonRewriteNode root, List<Issue> issues) =>
        ValidateString(root.FindProperty("model"), ["model"], required: true, minLength1: true, issues);

    private static void ValidateString(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        bool required,
        bool minLength1,
        List<Issue> issues,
        bool nullable = false)
    {
        if (node is null)
        {
            if (required)
            {
                AddIssue(issues, path, "invalid_type", "Invalid input: expected string, received undefined", "string");
            }

            return;
        }

        if (node.Kind == JsonRewriteNodeKind.Null)
        {
            if (!nullable)
            {
                AddIssue(issues, path, "invalid_type", "Invalid input: expected string, received null", "string");
            }

            return;
        }

        if (node.Kind != JsonRewriteNodeKind.StringValue)
        {
            AddIssue(
                issues,
                path,
                "invalid_type",
                $"Invalid input: expected string, received {DescribeType(node)}",
                "string");
            return;
        }

        if (minLength1 && node.RawSpan().Span.SequenceEqual("\"\""u8))
        {
            AddIssue(issues, path, "too_small", "Too small: expected string to have >=1 characters");
        }
    }

    private static void ValidateBoolean(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        bool required,
        List<Issue> issues,
        bool nullable = false)
    {
        if (node is null)
        {
            if (required)
            {
                AddIssue(issues, path, "invalid_type", "Invalid input: expected boolean, received undefined", "boolean");
            }

            return;
        }

        if (node.Kind == JsonRewriteNodeKind.Null)
        {
            if (!nullable)
            {
                AddIssue(issues, path, "invalid_type", "Invalid input: expected boolean, received null", "boolean");
            }

            return;
        }

        if (node.Kind is not (JsonRewriteNodeKind.True or JsonRewriteNodeKind.False))
        {
            AddIssue(
                issues,
                path,
                "invalid_type",
                $"Invalid input: expected boolean, received {DescribeType(node)}",
                "boolean");
        }
    }

    private static void ValidateNumber(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        bool required,
        double? minimum,
        double? maximum,
        List<Issue> issues)
    {
        if (node is null)
        {
            if (required)
            {
                AddIssue(issues, path, "invalid_type", "Invalid input: expected number, received undefined", "number");
            }

            return;
        }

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
        bool required,
        bool positive,
        bool nonnegative,
        List<Issue> issues)
    {
        if (node is null)
        {
            if (required)
            {
                AddIssue(issues, path, "invalid_type", "Invalid input: expected number, received undefined", "number");
            }

            return;
        }

        if (node.Kind == JsonRewriteNodeKind.Null)
        {
            AddIssue(issues, path, "invalid_type", "Invalid input: expected number, received null", "number");
            return;
        }

        if (node.Kind != JsonRewriteNodeKind.Number || !node.TryGetNumber(out double value))
        {
            AddIssue(
                issues,
                path,
                "invalid_type",
                $"Invalid input: expected number, received {DescribeType(node)}",
                "number");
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
            if (!positive && !nonnegative)
            {
                return;
            }
        }

        if (positive && value <= 0)
        {
            AddIssue(issues, path, "too_small", "Too small: expected number to be >0");
        }
        else if (nonnegative && value < 0)
        {
            AddIssue(issues, path, "too_small", "Too small: expected number to be >=0");
        }
    }

    private static void ValidateEnum(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        string[] values,
        bool required,
        List<Issue> issues,
        bool nullable = false)
    {
        if (node is null)
        {
            if (!required)
            {
                return;
            }
        }
        else if (node.Kind == JsonRewriteNodeKind.Null && nullable)
        {
            return;
        }
        else if (node.Kind == JsonRewriteNodeKind.StringValue
            && node.TryGetString(out string? text)
            && text is not null
            && Array.IndexOf(values, text) >= 0)
        {
            return;
        }

        string options = string.Join("|", values.Select(static value => $"\"{value}\""));
        AddIssue(issues, path, "invalid_value", $"Invalid option: expected one of {options}");
    }

    private static void ValidateLiteral(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        string literal,
        List<Issue> issues)
    {
        if (node is not null
            && node.Kind == JsonRewriteNodeKind.StringValue
            && node.TryGetString(out string? text)
            && string.Equals(text, literal, StringComparison.Ordinal))
        {
            return;
        }

        AddIssue(issues, path, "invalid_value", $"Invalid input: expected \"{literal}\"");
    }

    private static void ValidateRequiredUnknown(JsonRewriteNode? node, IReadOnlyList<object> path, List<Issue> issues)
    {
        if (node is null)
        {
            AddIssue(
                issues,
                path,
                "invalid_type",
                "Invalid input: expected nonoptional, received undefined",
                "nonoptional");
        }
    }

    private static bool ValidateObject(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        bool required,
        List<Issue> issues,
        Action<JsonRewriteNode, IReadOnlyList<object>> validateObject)
    {
        if (node is null)
        {
            if (required)
            {
                AddIssue(issues, path, "invalid_type", "Invalid input: expected object, received undefined", "object");
            }

            return false;
        }

        if (node.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            AddIssue(
                issues,
                path,
                "invalid_type",
                $"Invalid input: expected object, received {DescribeType(node)}",
                "object");
            return false;
        }

        validateObject(node, path);
        return true;
    }

    private static bool ValidateArray(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        bool required,
        int minimumItems,
        List<Issue> issues,
        Action<JsonRewriteNode, int, List<Issue>> validateElement)
    {
        if (node is null)
        {
            if (required)
            {
                AddIssue(issues, path, "invalid_type", "Invalid input: expected array, received undefined", "array");
            }

            return false;
        }

        if (node.Kind != JsonRewriteNodeKind.Array)
        {
            AddIssue(
                issues,
                path,
                "invalid_type",
                $"Invalid input: expected array, received {DescribeType(node)}",
                "array");
            return false;
        }

        if (minimumItems > 0 && node.Elements!.Count < minimumItems)
        {
            AddIssue(issues, path, "too_small", $"Too small: expected array to have >={minimumItems} items");
        }

        for (int index = 0; index < node.Elements!.Count; index++)
        {
            validateElement(node.Elements[index], index, issues);
        }

        return true;
    }

    private static void ValidateUnion(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        List<Issue> issues,
        params Action<JsonRewriteNode?, IReadOnlyList<object>, List<Issue>>[] branches)
    {
        var results = new List<List<Issue>>(branches.Length);
        foreach (Action<JsonRewriteNode?, IReadOnlyList<object>, List<Issue>> branch in branches)
        {
            var local = new List<Issue>();
            branch(node, path, local);
            if (local.Count == 0)
            {
                return;
            }

            results.Add(local);
        }

        List<List<Issue>> nonAborted = results.Where(static result => !result.Any(static issue => issue.Aborted)).ToList();
        if (nonAborted.Count == 1)
        {
            issues.AddRange(nonAborted[0]);
            return;
        }

        foreach (List<Issue> result in results)
        {
            issues.AddRange(result);
        }
    }

    private static void ValidateJsonObject(JsonRewriteNode? node, IReadOnlyList<object> path, List<Issue> issues) =>
        ValidateObject(node, path, required: true, issues, static (_, _) => { });

    private static void ValidateOptionalString(
        JsonRewriteNode root,
        IReadOnlyList<object> path,
        string property,
        List<Issue> issues,
        bool minLength1 = false,
        bool nullable = false)
    {
        JsonRewriteNode? node = root.FindProperty(property);
        if (node is not null)
        {
            ValidateString(node, Append(path, property), required: false, minLength1, issues, nullable);
        }
    }

    private static void ValidateOptionalBoolean(
        JsonRewriteNode root,
        IReadOnlyList<object> path,
        string property,
        List<Issue> issues)
    {
        JsonRewriteNode? node = root.FindProperty(property);
        if (node is not null)
        {
            ValidateBoolean(node, Append(path, property), required: false, issues);
        }
    }

    private static void ValidateSystem(JsonRewriteNode root, List<Issue> issues)
    {
        JsonRewriteNode? node = root.FindProperty("system");
        if (node is null)
        {
            return;
        }

        ValidateUnion(
            node,
            ["system"],
            issues,
            (candidate, path, local) => ValidateString(candidate, path, required: true, minLength1: false, local),
            (candidate, path, local) => ValidateArray(
                candidate,
                path,
                required: true,
                minimumItems: 0,
                local,
                (element, index, elementIssues) =>
                    ValidateTextBlock(element, Append(path, index), elementIssues)));
    }

    private static void ValidateMetadata(JsonRewriteNode root, List<Issue> issues)
    {
        JsonRewriteNode? node = root.FindProperty("metadata");
        if (node is null)
        {
            return;
        }

        ValidateObject(
            node,
            ["metadata"],
            required: true,
            issues,
            (metadata, path) =>
            {
                JsonRewriteNode? userId = metadata.FindProperty("user_id");
                if (userId is not null)
                {
                    ValidateString(userId, Append(path, "user_id"), required: false, minLength1: false, issues);
                }
            });
    }

    private static void ValidateStopSequences(JsonRewriteNode root, List<Issue> issues)
    {
        JsonRewriteNode? node = root.FindProperty("stop_sequences");
        if (node is null)
        {
            return;
        }

        ValidateArray(
            node,
            ["stop_sequences"],
            required: true,
            minimumItems: 0,
            issues,
            (element, index, elementIssues) =>
                ValidateString(element, ["stop_sequences", index], required: true, minLength1: false, elementIssues));
    }

    private static void ValidateStream(JsonRewriteNode root, List<Issue> issues) =>
        ValidateOptionalBoolean(root, [], "stream", issues);

    private static void ValidateTemperature(JsonRewriteNode root, List<Issue> issues)
    {
        JsonRewriteNode? node = root.FindProperty("temperature");
        if (node is not null)
        {
            ValidateNumber(node, ["temperature"], required: false, 0, 2, issues);
        }
    }

    private static void ValidateTopP(JsonRewriteNode root, List<Issue> issues)
    {
        JsonRewriteNode? node = root.FindProperty("top_p");
        if (node is not null)
        {
            ValidateNumber(node, ["top_p"], required: false, 0, 1, issues);
        }
    }

    private static void ValidateTopK(JsonRewriteNode root, List<Issue> issues)
    {
        JsonRewriteNode? node = root.FindProperty("top_k");
        if (node is not null)
        {
            ValidateInteger(node, ["top_k"], required: false, positive: true, nonnegative: false, issues);
        }
    }

    private static void ValidateMaxTokens(JsonRewriteNode root, List<Issue> issues, bool required) =>
        ValidateInteger(root.FindProperty("max_tokens"), ["max_tokens"], required, positive: false, nonnegative: true, issues);

    private static void ValidateServiceTier(JsonRewriteNode root, List<Issue> issues)
    {
        JsonRewriteNode? node = root.FindProperty("service_tier");
        if (node is not null)
        {
            ValidateEnum(node, ["service_tier"], ServiceTierValues, required: false, issues);
        }
    }
}
