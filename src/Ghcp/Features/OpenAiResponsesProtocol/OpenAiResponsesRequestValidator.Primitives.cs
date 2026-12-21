using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.OpenAiResponsesProtocol;

public sealed partial class OpenAiResponsesRequestValidator
{
    private const double MaximumSafeInteger = 9_007_199_254_740_991d;

    private static void ValidateString(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        bool required,
        bool minLength1,
        IssueBuffer issues,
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

        if (minLength1 && IsEmptyString(node))
        {
            AddIssue(issues, path, "too_small", "Too small: expected string to have >=1 characters");
        }
    }

    private static bool IsEmptyString(JsonRewriteNode node) =>
        node.RawSpan().Span.SequenceEqual("\"\""u8);

    private static void ValidateBoolean(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        bool required,
        IssueBuffer issues,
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
        IssueBuffer issues,
        bool nullable = false)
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
            if (!nullable)
            {
                AddIssue(issues, path, "invalid_type", "Invalid input: expected number, received null", "number");
            }

            return;
        }

        if (node.Kind != JsonRewriteNodeKind.Number || !node.TryGetNumber(out double value) || !double.IsFinite(value))
        {
            string received = node.Kind == JsonRewriteNodeKind.Number ? (node.TryGetNumber(out double parsed) && parsed < 0 ? "-Infinity" : "Infinity") : DescribeType(node);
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

    private static void ValidateNonNegativeInteger(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        bool required,
        IssueBuffer issues,
        bool nullable = false)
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
            if (!nullable)
            {
                AddIssue(issues, path, "invalid_type", "Invalid input: expected number, received null", "number");
            }

            return;
        }

        if (node.Kind != JsonRewriteNodeKind.Number || !node.TryGetNumber(out double value) || !double.IsFinite(value))
        {
            string received = node.Kind == JsonRewriteNodeKind.Number ? (node.TryGetNumber(out double parsed) && parsed < 0 ? "-Infinity" : "Infinity") : DescribeType(node);
            AddIssue(issues, path, "invalid_type", $"Invalid input: expected number, received {received}", "number");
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
        }

        if (value < 0)
        {
            AddIssue(issues, path, "too_small", "Too small: expected number to be >=0");
        }
    }

    private static void ValidateEnum(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        string[] values,
        bool required,
        IssueBuffer issues,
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
        IssueBuffer issues)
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

    private static void ValidateNullLiteral(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        IssueBuffer issues)
    {
        if (node is { Kind: JsonRewriteNodeKind.Null })
        {
            return;
        }

        AddIssue(
            issues,
            path,
            "invalid_type",
            $"Invalid input: expected null, received {DescribeType(node)}",
            "null");
    }

    private static bool ValidateObject(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        bool required,
        IssueBuffer issues,
        Action<JsonRewriteNode, IReadOnlyList<object>, IssueBuffer> validateObject)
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

        validateObject(node, path, issues);
        return true;
    }

    private static bool ValidateArray(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        bool required,
        IssueBuffer issues,
        Action<JsonRewriteNode, int, IssueBuffer> validateElement)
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

        for (int index = 0; index < node.Elements!.Count; index++)
        {
            validateElement(node.Elements[index], index, issues);
        }

        return true;
    }

    private static void ValidateUnion(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        IssueBuffer issues,
        params Action<JsonRewriteNode?, IReadOnlyList<object>, IssueBuffer>[] branches)
    {
        var results = new List<IssueBuffer>(branches.Length);
        foreach (Action<JsonRewriteNode?, IReadOnlyList<object>, IssueBuffer> branch in branches)
        {
            var local = new IssueBuffer();
            branch(node, path, local);
            if (local.Count == 0)
            {
                return;
            }

            results.Add(local);
        }

        List<IssueBuffer> nonAborted = results.Where(static result => !result.HasAborted).ToList();
        if (nonAborted.Count == 1)
        {
            issues.MergeFrom(nonAborted[0]);
            return;
        }

        foreach (IssueBuffer result in results)
        {
            issues.MergeFrom(result);
        }
    }

    private static void ValidateJsonObject(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        bool nullable,
        IssueBuffer issues)
    {
        if (node is { Kind: JsonRewriteNodeKind.Null } && nullable)
        {
            return;
        }

        ValidateObject(node, path, required: true, issues, static (_, _, _) => { });
    }

    private static void ValidateRecordOfUnknown(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        bool nullable,
        IssueBuffer issues)
    {
        if (node is { Kind: JsonRewriteNodeKind.Null } && nullable)
        {
            return;
        }

        ValidateRecord(node, path, issues);
    }

    private static void ValidateRecordOfString(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        bool nullable,
        IssueBuffer issues)
    {
        if (node is { Kind: JsonRewriteNodeKind.Null } && nullable)
        {
            return;
        }

        ValidateRecord(node, path, issues);
        if (node is not { Kind: JsonRewriteNodeKind.ObjectValue })
        {
            return;
        }

        ValidateObject(node, path, required: true, issues, (record, recordPath, local) =>
        {
            var indexed = new List<(ulong Index, JsonRewriteProperty Property)>();
            var ordered = new List<JsonRewriteProperty>();
            foreach (JsonRewriteProperty property in record.Properties!)
            {
                if (TryGetJsArrayIndex(property.Name, out ulong index))
                {
                    indexed.Add((index, property));
                }
                else
                {
                    ordered.Add(property);
                }
            }

            indexed.Sort(static (left, right) => left.Index.CompareTo(right.Index));
            foreach ((ulong _, JsonRewriteProperty property) in indexed)
            {
                ValidateString(
                    property.Value,
                    Append(recordPath, property.Name),
                    required: true,
                    minLength1: false,
                    local);
            }

            foreach (JsonRewriteProperty property in ordered)
            {
                ValidateString(
                    property.Value,
                    Append(recordPath, property.Name),
                    required: true,
                    minLength1: false,
                    local);
            }
        });
    }

    private static bool TryGetJsArrayIndex(string name, out ulong index)
    {
        index = 0;
        if (name.Length == 0 || name.Length > 10 || (name.Length > 1 && name[0] == '0'))
        {
            return false;
        }

        foreach (char character in name)
        {
            if (character is < '0' or > '9')
            {
                return false;
            }

            index = (index * 10) + (ulong)(character - '0');
        }

        return index <= 4_294_967_294ul;
    }

    private static void ValidateRecord(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        IssueBuffer issues)
    {
        if (node is null)
        {
            AddIssue(issues, path, "invalid_type", "Invalid input: expected record, received undefined", "record");
            return;
        }

        if (node.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            AddIssue(
                issues,
                path,
                "invalid_type",
                $"Invalid input: expected record, received {DescribeType(node)}",
                "record");
        }
    }
}
