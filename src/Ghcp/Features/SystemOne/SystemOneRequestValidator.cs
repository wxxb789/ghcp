using System.Text.Json;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.SystemOne;

/// <summary>
/// ghc-proxy's strict System One keyed passthrough schema (src/ingest/validation/systemone.ts:7-96)
/// with the systemone validation context and zod 4 details.
/// </summary>
public static class SystemOneRequestValidator
{
    public const int MaximumDetails = 200;
    public const string Context = "systemone";

    private const int MaxModel = 1_048_576;
    private const int MaxInputString = 10_485_760;
    private const int MaxQuestionInstruction = 1_048_576;
    private const int MaxJsonContainerLevels = 32;
    private const int MaxJsonValues = 10_000;

    public sealed class ValidatedRequest
    {
        internal ValidatedRequest(
            string model,
            ReadOnlyMemory<byte> rawBody,
            int modelValueStart,
            int modelValueLength,
            IReadOnlyList<string> questionKeys)
        {
            Model = model;
            RawBody = rawBody;
            ModelValueStart = modelValueStart;
            ModelValueLength = modelValueLength;
            QuestionKeys = questionKeys;
        }

        public string Model { get; }

        public ReadOnlyMemory<byte> RawBody { get; }

        public int ModelValueStart { get; }

        public int ModelValueLength { get; }

        public IReadOnlyList<string> QuestionKeys { get; }
    }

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

    public static ValidatedRequest Validate(ReadOnlyMemory<byte> body, string? contentType) =>
        Validate(body, contentType, ParseSyntax(body, contentType));

    public static ValidatedRequest Validate(
        ReadOnlyMemory<byte> body,
        string? contentType,
        JsonRewriteParseResult? parsed)
    {
        if (!IsJsonContentType(contentType))
        {
            string received = contentType is null ? "undefined" : "string";
            throw ValidationFailure(
                [new SystemOneIssue([], "invalid_type", $"Invalid input: expected object, received {received}", "object")]);
        }

        if (parsed is not { Success: true })
        {
            throw new ProxyErrorException(ProxyError.InvalidRequest(400, "Bad Request"));
        }

        JsonRewriteNode root = parsed.Root!;
        if (root.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            throw ValidationFailure([new SystemOneIssue([], "custom", "Expected a plain JSON object")]);
        }

        var issues = new List<SystemOneIssue>();
        AddUnknownKeyIssue(root, ["model", "state", "questions"], [], issues);
        string? model = ValidateRequiredString(root.FindProperty("model"), ["model"], 1, MaxModel, issues);
        ValidateState(root.FindProperty("state"), issues);
        IReadOnlyList<string> questionKeys = ValidateQuestions(root.FindProperty("questions"), issues);
        if (issues.Count > 0)
        {
            throw ValidationFailure(issues);
        }

        JsonRewriteNode modelNode = root.FindProperty("model")!;
        return new ValidatedRequest(
            model!,
            parsed.Source,
            modelNode.Start,
            modelNode.End - modelNode.Start,
            questionKeys);
    }

    public static ReadOnlyMemory<byte> RewriteModel(
        ReadOnlyMemory<byte> rawBody,
        int valueStart,
        int valueLength,
        string resolvedModel)
    {
        byte[] encoded = JsonRewriteNode.EncodeString(resolvedModel);
        byte[] result = new byte[rawBody.Length - valueLength + encoded.Length];
        rawBody.Span[..valueStart].CopyTo(result);
        encoded.CopyTo(result, valueStart);
        rawBody.Span[(valueStart + valueLength)..].CopyTo(result.AsSpan(valueStart + encoded.Length));
        return result;
    }

    private static void ValidateState(JsonRewriteNode? node, List<SystemOneIssue> issues)
    {
        if (node is null)
        {
            AddIssue(issues, ["state"], "custom", "Expected a string, object or array within the JSON size and depth limits");
            return;
        }

        bool typeOk = node.Kind is JsonRewriteNodeKind.StringValue or JsonRewriteNodeKind.Array or JsonRewriteNodeKind.ObjectValue;
        if (!typeOk || !IsBoundedJson(node))
        {
            AddIssue(issues, ["state"], "custom", "Expected a string, object or array within the JSON size and depth limits");
        }
    }

    private static bool IsBoundedJson(JsonRewriteNode root)
    {
        int remaining = MaxJsonValues;
        bool Visit(JsonRewriteNode value, int depth)
        {
            if (--remaining < 0)
            {
                return false;
            }

            switch (value.Kind)
            {
                case JsonRewriteNodeKind.Null:
                case JsonRewriteNodeKind.True:
                case JsonRewriteNodeKind.False:
                    return true;
                case JsonRewriteNodeKind.Number:
                    return value.TryGetNumber(out double number) && double.IsFinite(number);
                case JsonRewriteNodeKind.StringValue:
                    return value.TryGetString(out string? text) && text is not null && text.Length <= MaxInputString;
            }

            if (depth > MaxJsonContainerLevels)
            {
                return false;
            }

            if (value.Kind == JsonRewriteNodeKind.Array)
            {
                foreach (JsonRewriteNode child in value.Elements ?? [])
                {
                    if (!Visit(child, depth + 1))
                    {
                        return false;
                    }
                }

                return true;
            }

            if (value.Kind == JsonRewriteNodeKind.ObjectValue)
            {
                foreach (JsonRewriteProperty property in value.Properties ?? [])
                {
                    if (!Visit(property.Value, depth + 1))
                    {
                        return false;
                    }
                }

                return true;
            }

            return false;
        }

        return Visit(root, 1);
    }

    private static IReadOnlyList<string> ValidateQuestions(JsonRewriteNode? node, List<SystemOneIssue> issues)
    {
        if (node is null || node.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            AddIssue(issues, ["questions"], "custom", "Expected a plain JSON object");
            return Array.Empty<string>();
        }

        var keys = new List<string>();
        foreach (JsonRewriteProperty property in node.Properties ?? [])
        {
            keys.Add(property.Name);
        }

        if (keys.Count < 1 || keys.Count > 255)
        {
            AddIssue(issues, ["questions"], "custom", "Expected between 1 and 255 questions");
            return keys;
        }

        foreach (JsonRewriteProperty property in node.Properties ?? [])
        {
            IReadOnlyList<object> questionPath = ["questions", property.Name];
            JsonRewriteNode question = property.Value;
            if (question.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                AddIssue(issues, questionPath, "custom", "Expected a plain JSON question object");
                continue;
            }

            ValidateQuestion(question, questionPath, issues);
        }

        return keys;
    }

    private static void ValidateQuestion(JsonRewriteNode node, IReadOnlyList<object> path, List<SystemOneIssue> issues)
    {
        string? type = ReadString(node.FindProperty("type"));
        if (type is not ("noul" or "choice" or "score"))
        {
            AddIssue(issues, Append(path, "type"), "invalid_union",
                "Invalid discriminator value. Expected 'noul' | 'choice' | 'score'");
            return;
        }

        int before = issues.Count;
        if (type == "noul")
        {
            AddUnknownKeyIssue(node, ["type", "instructions", "criteria"], path, issues);
            ValidateOptionalInstructions(node.FindProperty("instructions"), Append(path, "instructions"), issues);
            JsonRewriteNode? criteria = node.FindProperty("criteria");
            if (criteria is not null && criteria.Kind != JsonRewriteNodeKind.Null)
            {
                IReadOnlyList<object> criteriaPath = Append(path, "criteria");
                if (criteria.Kind != JsonRewriteNodeKind.ObjectValue)
                {
                    AddIssue(issues, criteriaPath, "invalid_type",
                        $"Invalid input: expected object, received {DescribeType(criteria)}", "object");
                }
                else
                {
                    AddUnknownKeyIssue(criteria, ["true", "false"], criteriaPath, issues);
                    ValidateOptionalString(criteria.FindProperty("true"), Append(criteriaPath, "true"), issues);
                    ValidateOptionalString(criteria.FindProperty("false"), Append(criteriaPath, "false"), issues);
                }
            }
        }
        else if (type == "choice")
        {
            AddUnknownKeyIssue(node, ["type", "instructions", "criteria"], path, issues);
            ValidateOptionalInstructions(node.FindProperty("instructions"), Append(path, "instructions"), issues);
            IReadOnlyList<object> criteriaPath = Append(path, "criteria");
            JsonRewriteNode? criteria = node.FindProperty("criteria");
            if (criteria is null || criteria.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                AddIssue(issues, criteriaPath, "custom", "Expected a plain JSON object");
            }
            else
            {
                var values = criteria.Properties ?? [];
                bool valid = values.Count > 0 && values.All(static property =>
                    property.Value.Kind is JsonRewriteNodeKind.Null or JsonRewriteNodeKind.StringValue);
                if (!valid)
                {
                    AddIssue(issues, criteriaPath, "custom", "Expected at least one choice with a string or null criterion");
                }
            }
        }
        else
        {
            AddUnknownKeyIssue(node, ["type", "instructions", "criteria"], path, issues);
            ValidateOptionalInstructions(node.FindProperty("instructions"), Append(path, "instructions"), issues);
            IReadOnlyList<object> criteriaPath = Append(path, "criteria");
            JsonRewriteNode? criteria = node.FindProperty("criteria");
            if (criteria is null)
            {
                AddIssue(issues, criteriaPath, "invalid_type", "Invalid input: expected array, received undefined", "array");
            }
            else if (criteria.Kind != JsonRewriteNodeKind.Array)
            {
                AddIssue(issues, criteriaPath, "invalid_type",
                    $"Invalid input: expected array, received {DescribeType(criteria)}", "array");
            }
            else
            {
                List<JsonRewriteNode> elements = criteria.Elements ?? [];
                if (elements.Count < 1)
                {
                    AddIssue(issues, criteriaPath, "too_small", "Too small: expected array to have >=1 items");
                }

                int index = 0;
                foreach (JsonRewriteNode element in elements)
                {
                    if (element.Kind != JsonRewriteNodeKind.StringValue)
                    {
                        AddIssue(issues, Append(criteriaPath, index), "invalid_type",
                            $"Invalid input: expected string, received {DescribeType(element)}", "string");
                    }

                    index++;
                }
            }
        }

        _ = before;
    }

    private static void ValidateOptionalInstructions(JsonRewriteNode? node, IReadOnlyList<object> path, List<SystemOneIssue> issues)
    {
        if (node is null)
        {
            return;
        }

        if (node.Kind != JsonRewriteNodeKind.StringValue)
        {
            AddIssue(issues, path, "invalid_type",
                $"Invalid input: expected string, received {DescribeType(node)}", "string");
            return;
        }

        if (node.TryGetString(out string? text) && text is not null && text.Length > MaxQuestionInstruction)
        {
            AddIssue(issues, path, "too_big", $"Too big: expected string to have <={MaxQuestionInstruction} characters");
        }
    }

    private static void ValidateOptionalString(JsonRewriteNode? node, IReadOnlyList<object> path, List<SystemOneIssue> issues)
    {
        if (node is null)
        {
            return;
        }

        if (node.Kind != JsonRewriteNodeKind.StringValue)
        {
            AddIssue(issues, path, "invalid_type",
                $"Invalid input: expected string, received {DescribeType(node)}", "string");
        }
    }

    private static string? ValidateRequiredString(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        int min,
        int max,
        List<SystemOneIssue> issues)
    {
        if (node is null)
        {
            AddIssue(issues, path, "invalid_type", "Invalid input: expected string, received undefined", "string");
            return null;
        }

        if (node.Kind != JsonRewriteNodeKind.StringValue || !node.TryGetString(out string? value) || value is null)
        {
            AddIssue(issues, path, "invalid_type",
                $"Invalid input: expected string, received {DescribeType(node)}", "string");
            return null;
        }

        int before = issues.Count;
        if (min > 0 && value.Length < min)
        {
            AddIssue(issues, path, "too_small", $"Too small: expected string to have >={min} characters");
        }

        if (value.Length > max)
        {
            AddIssue(issues, path, "too_big", $"Too big: expected string to have <={max} characters");
        }

        return issues.Count == before ? value : null;
    }

    private static string? ReadString(JsonRewriteNode? node) =>
        node is { Kind: JsonRewriteNodeKind.StringValue } && node.TryGetString(out string? value) ? value : null;

    private static void AddUnknownKeyIssue(
        JsonRewriteNode node,
        string[] allowed,
        IReadOnlyList<object> path,
        List<SystemOneIssue> issues)
    {
        var unknown = new List<string>();
        foreach (JsonRewriteProperty property in node.Properties ?? [])
        {
            if (Array.IndexOf(allowed, property.Name) < 0)
            {
                unknown.Add(property.Name);
            }
        }

        if (unknown.Count == 0)
        {
            return;
        }

        string quoted = string.Join(", ", unknown.Select(static name =>
            $"\"{name.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\""));
        string message = unknown.Count == 1 ? $"Unrecognized key: {quoted}" : $"Unrecognized keys: {quoted}";
        AddIssue(issues, path, "unrecognized_keys", message);
    }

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

    private static List<object> Append(IReadOnlyList<object> path, object segment)
    {
        var result = new List<object>(path.Count + 1);
        result.AddRange(path);
        result.Add(segment);
        return result;
    }

    private static void AddIssue(
        List<SystemOneIssue> issues,
        IReadOnlyList<object> path,
        string code,
        string message,
        string? expected = null) =>
        issues.Add(new SystemOneIssue(path, code, message, expected));

    private static ProxyErrorException ValidationFailure(IReadOnlyList<SystemOneIssue> issues) =>
        new(ProxyError.Validation("Invalid request payload", Context, FormatIssues(issues)));

    private static List<ProxyErrorDetail> FormatIssues(IReadOnlyList<SystemOneIssue> issues)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var details = new List<ProxyErrorDetail>();
        foreach (SystemOneIssue issue in issues)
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

    private sealed class SystemOneIssue
    {
        public SystemOneIssue(IReadOnlyList<object> path, string code, string message, string? expected = null)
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
