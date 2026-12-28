using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.Embeddings;

/// <summary>
/// ghc-proxy's embeddings schema (src/ingest/validation/embeddings.ts:9-21) with zod 4 details:
/// input string or string[], nonempty model, optional non-negative integer dimensions, optional
/// float|base64 encoding_format and optional nonempty user; unknown top-level fields pass through.
/// </summary>
public static class EmbeddingsRequestValidator
{
    public const int MaximumDetails = 200;
    public const string Context = "openai.embeddings";
    private const double MaximumSafeInteger = 9_007_199_254_740_991d;

    public static bool IsJsonContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return false;
        }

        int semicolon = contentType.IndexOf(';');
        string mediaType = (semicolon >= 0 ? contentType[..semicolon] : contentType).Trim();
        return string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase);
    }

    public static JsonRewriteParseResult? ParseSyntax(ReadOnlyMemory<byte> body, string? contentType) =>
        IsJsonContentType(contentType) ? JsonRewriteParser.Parse(body, rejectDuplicateKeys: true) : null;

    public static EmbeddingsRequest Validate(ReadOnlyMemory<byte> body, string? contentType) =>
        Validate(body, contentType, ParseSyntax(body, contentType));

    public static EmbeddingsRequest Validate(
        ReadOnlyMemory<byte> body,
        string? contentType,
        JsonRewriteParseResult? parsed)
    {
        if (!IsJsonContentType(contentType))
        {
            string received = contentType is null ? "undefined" : "string";
            throw ValidationFailure(
                [new EmbeddingsIssue([], "invalid_type", $"Invalid input: expected object, received {received}", "object")]);
        }

        if (parsed is not { Success: true })
        {
            throw new ProxyErrorException(ProxyError.InvalidRequest(400, "Bad Request"));
        }

        JsonRewriteNode root = parsed.Root!;
        if (root.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            throw ValidationFailure(
                [new EmbeddingsIssue([], "invalid_type", $"Invalid input: expected object, received {DescribeType(root)}", "object")]);
        }

        var issues = new List<EmbeddingsIssue>();
        ValidateInput(root, issues);
        ValidateModel(root, issues);
        ValidateDimensions(root, issues);
        ValidateEncodingFormat(root, issues);
        ValidateUser(root, issues);
        if (issues.Count > 0)
        {
            throw ValidationFailure(issues);
        }

        JsonRewriteNode modelNode = root.FindProperty("model")!;
        if (!modelNode.TryGetString(out string? model) || model is null)
        {
            throw ValidationFailure(
                [new EmbeddingsIssue(["model"], "invalid_type", "Invalid input: expected string, received undefined", "string")]);
        }

        JsonRewriteNode inputNode = root.FindProperty("input")!;
        bool inputIsString = inputNode.Kind == JsonRewriteNodeKind.StringValue;
        int start = inputIsString ? inputNode.Start : 0;
        int length = inputIsString ? inputNode.End - inputNode.Start : 0;
        return new EmbeddingsRequest(model, inputIsString, start, length, parsed.HadBom);
    }

    private static void ValidateInput(JsonRewriteNode root, List<EmbeddingsIssue> issues)
    {
        JsonRewriteNode? node = root.FindProperty("input");
        if (node is null)
        {
            AddUnionTypeIssues(issues, "undefined");
            return;
        }

        if (node.Kind == JsonRewriteNodeKind.StringValue)
        {
            return;
        }

        if (node.Kind == JsonRewriteNodeKind.Array)
        {
            bool invalid = false;
            foreach (JsonRewriteNode element in node.Elements ?? [])
            {
                if (element.Kind != JsonRewriteNodeKind.StringValue)
                {
                    invalid = true;
                    break;
                }
            }

            if (!invalid)
            {
                return;
            }

            issues.Add(new EmbeddingsIssue(["input"], "invalid_type", "Invalid input: expected string, received array", "string"));
            int index = 0;
            foreach (JsonRewriteNode element in node.Elements ?? [])
            {
                if (element.Kind != JsonRewriteNodeKind.StringValue)
                {
                    issues.Add(new EmbeddingsIssue(
                        ["input", index],
                        "invalid_type",
                        $"Invalid input: expected string, received {DescribeType(element)}",
                        "string"));
                }

                index++;
            }

            return;
        }

        AddUnionTypeIssues(issues, DescribeType(node));
    }

    private static void AddUnionTypeIssues(List<EmbeddingsIssue> issues, string received)
    {
        issues.Add(new EmbeddingsIssue(
            ["input"],
            "invalid_type",
            $"Invalid input: expected string, received {received}",
            "string"));
        issues.Add(new EmbeddingsIssue(
            ["input"],
            "invalid_type",
            $"Invalid input: expected array, received {received}",
            "array"));
    }

    private static void ValidateModel(JsonRewriteNode root, List<EmbeddingsIssue> issues)
    {
        JsonRewriteNode? node = root.FindProperty("model");
        if (node is null)
        {
            AddIssue(issues, ["model"], "invalid_type", "Invalid input: expected string, received undefined", "string");
            return;
        }

        if (node.Kind != JsonRewriteNodeKind.StringValue)
        {
            AddIssue(issues, ["model"], "invalid_type",
                $"Invalid input: expected string, received {DescribeType(node)}", "string");
            return;
        }

        if (IsEmptyString(node))
        {
            AddIssue(issues, ["model"], "too_small", "Too small: expected string to have >=1 characters");
        }
    }

    private static void ValidateDimensions(JsonRewriteNode root, List<EmbeddingsIssue> issues)
    {
        JsonRewriteNode? node = root.FindProperty("dimensions");
        if (node is null)
        {
            return;
        }

        if (node.Kind != JsonRewriteNodeKind.Number || !node.TryGetNumber(out double value) || !double.IsFinite(value))
        {
            string received = node.Kind == JsonRewriteNodeKind.Number ? "Infinity" : DescribeType(node);
            AddIssue(issues, ["dimensions"], "invalid_type",
                $"Invalid input: expected number, received {received}", "number");
            return;
        }

        if (value != Math.Truncate(value))
        {
            AddIssue(issues, ["dimensions"], "invalid_type", "Invalid input: expected int, received number", "int");
            return;
        }

        if (value > MaximumSafeInteger)
        {
            AddIssue(issues, ["dimensions"], "too_big", "Too big: expected int to be <=9007199254740991");
            return;
        }

        if (value < -MaximumSafeInteger)
        {
            AddIssue(issues, ["dimensions"], "too_small", "Too small: expected int to be >=-9007199254740991");
            return;
        }

        if (value < 0)
        {
            AddIssue(issues, ["dimensions"], "too_small", "Too small: expected number to be >=0");
        }
    }

    private static void ValidateEncodingFormat(JsonRewriteNode root, List<EmbeddingsIssue> issues)
    {
        JsonRewriteNode? node = root.FindProperty("encoding_format");
        if (node is null)
        {
            return;
        }

        if (node.Kind == JsonRewriteNodeKind.StringValue
            && node.TryGetString(out string? value)
            && value is "float" or "base64")
        {
            return;
        }

        AddIssue(issues, ["encoding_format"], "invalid_value",
            "Invalid option: expected one of \"float\"|\"base64\"");
    }

    private static void ValidateUser(JsonRewriteNode root, List<EmbeddingsIssue> issues)
    {
        JsonRewriteNode? node = root.FindProperty("user");
        if (node is null)
        {
            return;
        }

        if (node.Kind != JsonRewriteNodeKind.StringValue)
        {
            AddIssue(issues, ["user"], "invalid_type",
                $"Invalid input: expected string, received {DescribeType(node)}", "string");
            return;
        }

        if (IsEmptyString(node))
        {
            AddIssue(issues, ["user"], "too_small", "Too small: expected string to have >=1 characters");
        }
    }

    private static bool IsEmptyString(JsonRewriteNode node) =>
        node.RawSpan().Span.SequenceEqual("\"\""u8);

    private static string DescribeType(JsonRewriteNode? node) =>
        node switch
        {
            null => "undefined",
            { Kind: JsonRewriteNodeKind.ObjectValue } => "object",
            { Kind: JsonRewriteNodeKind.Array } => "array",
            { Kind: JsonRewriteNodeKind.StringValue } => "string",
            { Kind: JsonRewriteNodeKind.Number } => "number",
            { Kind: JsonRewriteNodeKind.True or JsonRewriteNodeKind.False } => "boolean",
            { Kind: JsonRewriteNodeKind.Null } => "null",
            _ => "undefined",
        };

    private static void AddIssue(
        List<EmbeddingsIssue> issues,
        IReadOnlyList<object> path,
        string code,
        string message,
        string? expected = null) =>
        issues.Add(new EmbeddingsIssue(path, code, message, expected));

    private static ProxyErrorException ValidationFailure(IReadOnlyList<EmbeddingsIssue> issues) =>
        new(ProxyError.Validation("Invalid request payload", Context, FormatIssues(issues)));

    private static List<ProxyErrorDetail> FormatIssues(IReadOnlyList<EmbeddingsIssue> issues)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var details = new List<ProxyErrorDetail>();
        foreach (EmbeddingsIssue issue in issues)
        {
            string pathKey = string.Join('\u001E', issue.Path.Select(static segment =>
                segment is int index ? "#" + index : "$" + segment));
            string key = pathKey + "\u001F" + issue.Message + "\u001F" + issue.Code + "\u001F" + issue.Expected;
            if (!seen.Add(key))
            {
                continue;
            }

            details.Add(new ProxyErrorDetail(issue.Path, issue.Message, issue.Code, issue.Expected));
            if (details.Count >= MaximumDetails)
            {
                details.Add(new ProxyErrorDetail(
                    [],
                    $"Validation issue details truncated at {MaximumDetails} entries.",
                    "too_many_issues"));
                break;
            }
        }

        return details;
    }

    private sealed class EmbeddingsIssue
    {
        public EmbeddingsIssue(IReadOnlyList<object> path, string code, string message, string? expected = null)
        {
            Path = path;
            Code = code;
            Message = message;
            Expected = expected;
        }

        public IReadOnlyList<object> Path { get; }

        public string Code { get; }

        public string Message { get; }

        public string? Expected { get; }
    }
}
