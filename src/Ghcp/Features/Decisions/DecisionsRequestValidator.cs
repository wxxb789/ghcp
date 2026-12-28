using System.Text;
using System.Text.Json;
using Ghcp.Kernel.Decisions;
using Ghcp.Kernel.JsJson;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.Decisions;

/// <summary>
/// ghc-proxy's strict Decisions request schema (src/ingest/validation/decisions.ts:7-278) with zod 4
/// details, the openai.decisions context and the 200-detail cap.
/// </summary>
public static class DecisionsRequestValidator
{
    public const int MaximumDetails = 200;
    public const string Context = "openai.decisions";

    internal const int MaxInputString = 10_485_760;
    private const int MaxInputItems = 131_072;
    private const int MaxContentParts = 16_384;
    private const int MaxQuestionInstruction = 1_048_576;
    private const int MaxName = 1_048_576;
    private const int MaxModel = 1_048_576;
    internal const int MaxJsonPartBytes = 256 * 1024;
    internal const int MaxJsonContainerLevels = 32;
    internal const int MaxJsonValues = 10_000;

    private static readonly string[] RootKeys =
        ["model", "input", "questions", "safety_identifier", "prompt_cache_key", "prompt_cache_options"];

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

    public static DecisionRequest Validate(ReadOnlyMemory<byte> body, string? contentType) =>
        Validate(body, contentType, ParseSyntax(body, contentType));

    public static DecisionRequest Validate(
        ReadOnlyMemory<byte> body,
        string? contentType,
        JsonRewriteParseResult? parsed)
    {
        if (!IsJsonContentType(contentType))
        {
            string received = contentType is null ? "undefined" : "string";
            throw ValidationFailure(
                [new DecisionIssue([], "invalid_type", $"Invalid input: expected object, received {received}", "object")]);
        }

        if (parsed is not { Success: true })
        {
            throw new ProxyErrorException(ProxyError.InvalidRequest(400, "Bad Request"));
        }

        JsonRewriteNode root = parsed.Root!;
        if (root.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            throw ValidationFailure(
                [new DecisionIssue([], "invalid_type", $"Invalid input: expected object, received {DescribeType(root)}", "object")]);
        }

        var issues = new List<DecisionIssue>();
        AddUnknownKeyIssue(root, RootKeys, [], issues);

        string? model = ValidateRequiredString(root.FindProperty("model"), ["model"], 1, MaxModel, issues: issues);

        bool inputIsString = false;
        string? inputText = null;
        List<DecisionInputItem>? inputItems = null;
        JsonRewriteNode? inputNode = root.FindProperty("input");
        if (inputNode is null)
        {
            AddUnionTypeIssues(issues, ["input"], "undefined");
        }
        else if (inputNode.Kind == JsonRewriteNodeKind.StringValue)
        {
            inputIsString = true;
            inputText = ValidateStringValue(inputNode, ["input"], 0, MaxInputString, issues: issues);
        }
        else if (inputNode.Kind == JsonRewriteNodeKind.Array)
        {
            List<JsonRewriteNode> elements = inputNode.Elements ?? [];
            if (elements.Count > MaxInputItems)
            {
                AddIssue(issues, ["input"], "too_big", "Too big: expected array to have <=131072 items");
            }

            inputItems = [];
            int index = 0;
            foreach (JsonRewriteNode element in elements)
            {
                DecisionInputItem? item = DecisionsInputValidator.ValidateInputItem(element, ["input", index], issues);
                if (item is not null)
                {
                    inputItems.Add(item);
                }

                index++;
            }
        }
        else
        {
            AddUnionTypeIssues(issues, ["input"], DescribeType(inputNode));
        }

        DecisionQuestionSet? questions = null;
        JsonRewriteNode? questionsNode = root.FindProperty("questions");
        if (questionsNode is null)
        {
            AddIssue(issues, ["questions"], "invalid_type", "Invalid input: expected array, received undefined", "array");
        }
        else if (questionsNode.Kind != JsonRewriteNodeKind.Array)
        {
            AddIssue(issues, ["questions"], "invalid_type",
                $"Invalid input: expected array, received {DescribeType(questionsNode)}", "array");
        }
        else
        {
            List<JsonRewriteNode> elements = questionsNode.Elements ?? [];
            if (elements.Count < 1)
            {
                AddIssue(issues, ["questions"], "too_small", "Too small: expected array to have >=1 items");
            }

            if (elements.Count > 400)
            {
                AddIssue(issues, ["questions"], "too_big", "Too big: expected array to have <=400 items");
            }

            var built = new List<DecisionQuestion>(elements.Count);
            int index = 0;
            foreach (JsonRewriteNode element in elements)
            {
                DecisionQuestion? question = ValidateQuestion(element, ["questions", index], issues);
                if (question is not null)
                {
                    built.Add(question);
                }

                index++;
            }

            questions = new DecisionQuestionSet(built);
        }

        string? safetyIdentifier = ValidateOptionalNullableString(
            root.FindProperty("safety_identifier"), ["safety_identifier"], 128, issues);
        string? promptCacheKey = ValidateOptionalNullableString(
            root.FindProperty("prompt_cache_key"), ["prompt_cache_key"], 64, issues);

        bool hasCacheOptions = false;
        string? cacheMode = null;
        string? cacheTtl = null;
        JsonRewriteNode? cacheOptionsNode = root.FindProperty("prompt_cache_options");
        if (cacheOptionsNode is not null && cacheOptionsNode.Kind != JsonRewriteNodeKind.Null)
        {
            hasCacheOptions = true;
            if (cacheOptionsNode.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                AddIssue(issues, ["prompt_cache_options"], "invalid_type",
                    $"Invalid input: expected object, received {DescribeType(cacheOptionsNode)}", "object");
            }
            else
            {
                AddUnknownKeyIssue(cacheOptionsNode, ["mode", "ttl"], ["prompt_cache_options"], issues);
                JsonRewriteNode? modeNode = cacheOptionsNode.FindProperty("mode");
                if (modeNode is not null && modeNode.Kind != JsonRewriteNodeKind.Null)
                {
                    cacheMode = ValidateEnum(modeNode, ["prompt_cache_options", "mode"], ["implicit", "explicit"], issues);
                }

                JsonRewriteNode? ttlNode = cacheOptionsNode.FindProperty("ttl");
                if (ttlNode is not null)
                {
                    if (ttlNode.Kind == JsonRewriteNodeKind.StringValue && ttlNode.TryGetString(out string? ttl) && ttl == "30m")
                    {
                        cacheTtl = ttl;
                    }
                    else
                    {
                        AddIssue(issues, ["prompt_cache_options", "ttl"], "invalid_value",
                            "Invalid option: expected one of \"30m\"");
                    }
                }
            }
        }

        if (issues.Count > 0)
        {
            throw ValidationFailure(issues);
        }

        return new DecisionRequest(
            model!,
            inputIsString,
            inputText,
            inputItems,
            questions!,
            safetyIdentifier,
            promptCacheKey,
            hasCacheOptions,
            cacheMode,
            cacheTtl);
    }

    private static DecisionQuestion? ValidateQuestion(JsonRewriteNode node, IReadOnlyList<object> path, List<DecisionIssue> issues)
    {
        if (node.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            AddIssue(issues, path, "invalid_type",
                $"Invalid input: expected object, received {DescribeType(node)}", "object");
            return null;
        }

        JsonRewriteNode? typeNode = node.FindProperty("type");
        string? type = null;
        if (typeNode is { Kind: JsonRewriteNodeKind.StringValue })
        {
            _ = typeNode.TryGetString(out type);
        }

        if (type is not ("predicate" or "choice" or "score"))
        {
            AddIssue(issues, Append(path, "type"), "invalid_union",
                "Invalid discriminator value. Expected 'predicate' | 'choice' | 'score'");
            return null;
        }

        int before = issues.Count;
        string[] allowed = ["type", "name", "instructions"];
        if (type == "choice")
        {
            allowed = [.. allowed, "choices"];
        }
        else if (type == "score")
        {
            allowed = [.. allowed, "levels"];
        }

        AddUnknownKeyIssue(node, allowed, path, issues);

        string? name = ValidateOptionalString(node.FindProperty("name"), Append(path, "name"), MaxName, issues);
        string? instructionsText = null;
        List<DecisionInstructionPart>? instructionParts = null;
        JsonRewriteNode? instructionsNode = node.FindProperty("instructions");
        if (instructionsNode is null)
        {
            AddUnionTypeIssues(issues, Append(path, "instructions"), "undefined");
        }
        else if (instructionsNode.Kind == JsonRewriteNodeKind.StringValue)
        {
            instructionsText = ValidateStringValue(
                instructionsNode, Append(path, "instructions"), 0, MaxQuestionInstruction, issues: issues);
        }
        else if (instructionsNode.Kind == JsonRewriteNodeKind.Array)
        {
            instructionParts = [];
            List<JsonRewriteNode> elements = instructionsNode.Elements ?? [];
            IReadOnlyList<object> instructionsPath = Append(path, "instructions");
            ValidateArrayBounds(elements.Count, 1, MaxContentParts, instructionsPath, issues);
            int index = 0;
            foreach (JsonRewriteNode element in elements)
            {
                DecisionInstructionPart? part = ValidateInstructionPart(element, Append(instructionsPath, index), issues);
                if (part is not null)
                {
                    instructionParts.Add(part);
                }

                index++;
            }
        }
        else
        {
            AddUnionTypeIssues(issues, Append(path, "instructions"), DescribeType(instructionsNode));
        }

        var choices = new List<DecisionChoiceOption>();
        if (type == "choice")
        {
            JsonRewriteNode? choicesNode = node.FindProperty("choices");
            IReadOnlyList<object> choicesPath = Append(path, "choices");
            if (choicesNode is null)
            {
                AddIssue(issues, choicesPath, "invalid_type", "Invalid input: expected array, received undefined", "array");
            }
            else if (choicesNode.Kind != JsonRewriteNodeKind.Array)
            {
                AddIssue(issues, choicesPath, "invalid_type",
                    $"Invalid input: expected array, received {DescribeType(choicesNode)}", "array");
            }
            else
            {
                List<JsonRewriteNode> elements = choicesNode.Elements ?? [];
                ValidateArrayBounds(elements.Count, 2, 255, choicesPath, issues);
                int index = 0;
                foreach (JsonRewriteNode element in elements)
                {
                    DecisionChoiceOption? choice = ValidateChoiceOption(element, Append(choicesPath, index), issues);
                    if (choice is not null)
                    {
                        choices.Add(choice);
                    }

                    index++;
                }
            }
        }

        var levels = new List<DecisionLevel>();
        if (type == "score")
        {
            JsonRewriteNode? levelsNode = node.FindProperty("levels");
            IReadOnlyList<object> levelsPath = Append(path, "levels");
            if (levelsNode is null)
            {
                AddIssue(issues, levelsPath, "invalid_type", "Invalid input: expected array, received undefined", "array");
            }
            else if (levelsNode.Kind != JsonRewriteNodeKind.Array)
            {
                AddIssue(issues, levelsPath, "invalid_type",
                    $"Invalid input: expected array, received {DescribeType(levelsNode)}", "array");
            }
            else
            {
                List<JsonRewriteNode> elements = levelsNode.Elements ?? [];
                ValidateArrayBounds(elements.Count, 2, 10, levelsPath, issues);
                int index = 0;
                foreach (JsonRewriteNode element in elements)
                {
                    DecisionLevel? level = ValidateLevel(element, Append(levelsPath, index), issues);
                    if (level is not null)
                    {
                        levels.Add(level);
                    }

                    index++;
                }
            }
        }

        if (issues.Count != before)
        {
            return null;
        }

        DecisionQuestion.QuestionKind kind = type switch
        {
            "predicate" => DecisionQuestion.QuestionKind.Predicate,
            "choice" => DecisionQuestion.QuestionKind.Choice,
            _ => DecisionQuestion.QuestionKind.Score,
        };
        return new DecisionQuestion(kind, name, instructionsText, instructionParts, choices, levels);
    }

    private static DecisionChoiceOption? ValidateChoiceOption(
        JsonRewriteNode node,
        IReadOnlyList<object> path,
        List<DecisionIssue> issues)
    {
        if (node.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            AddIssue(issues, path, "invalid_type",
                $"Invalid input: expected object, received {DescribeType(node)}", "object");
            return null;
        }

        int before = issues.Count;
        AddUnknownKeyIssue(node, ["value", "description"], path, issues);
        JsonRewriteNode? valueNode = node.FindProperty("value");
        bool isBoolean = false;
        bool booleanValue = false;
        string? stringValue = null;
        if (valueNode is null)
        {
            AddUnionTypeIssuesValue(issues, Append(path, "value"), "undefined");
        }
        else if (valueNode.Kind == JsonRewriteNodeKind.StringValue)
        {
            stringValue = ValidateStringValue(valueNode, Append(path, "value"), 0, MaxName, issues: issues);
        }
        else if (valueNode.Kind == JsonRewriteNodeKind.True)
        {
            isBoolean = true;
            booleanValue = true;
        }
        else if (valueNode.Kind == JsonRewriteNodeKind.False)
        {
            isBoolean = true;
            booleanValue = false;
        }
        else
        {
            AddUnionTypeIssuesValue(issues, Append(path, "value"), DescribeType(valueNode));
        }

        string? description = ValidateOptionalString(node.FindProperty("description"), Append(path, "description"), MaxName, issues);
        if (issues.Count != before)
        {
            return null;
        }

        return isBoolean ? DecisionChoiceOption.ForBoolean(booleanValue, description) : DecisionChoiceOption.ForString(stringValue!, description);
    }

    private static DecisionLevel? ValidateLevel(JsonRewriteNode node, IReadOnlyList<object> path, List<DecisionIssue> issues)
    {
        if (node.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            AddIssue(issues, path, "invalid_type",
                $"Invalid input: expected object, received {DescribeType(node)}", "object");
            return null;
        }

        int before = issues.Count;
        AddUnknownKeyIssue(node, ["label", "description"], path, issues);
        string? label = ValidateRequiredString(node.FindProperty("label"), Append(path, "label"), 0, MaxName, issues: issues);
        string? description = ValidateOptionalString(node.FindProperty("description"), Append(path, "description"), MaxName, issues);
        if (issues.Count != before)
        {
            return null;
        }

        return new DecisionLevel(label!, description);
    }

    private static DecisionInstructionPart? ValidateInstructionPart(
        JsonRewriteNode node,
        IReadOnlyList<object> path,
        List<DecisionIssue> issues)
    {
        DecisionContentPart? part = DecisionsContentValidator.ValidatePart(node, path, issues, questionInstruction: true);
        if (part is null)
        {
            return null;
        }

        return part.Kind switch
        {
            DecisionContentPart.ContentPartKind.InputText => DecisionInstructionPart.ForText(
                part.Text!, part.HasPromptCacheBreakpoint, part.PromptCacheBreakpointMode),
            DecisionContentPart.ContentPartKind.InputImage => DecisionInstructionPart.ForImage(
                part.ImageUrl!, part.Detail, part.HasPromptCacheBreakpoint, part.PromptCacheBreakpointMode),
            DecisionContentPart.ContentPartKind.InputJson => DecisionInstructionPart.ForJson(part.JsonDataRaw),
            _ => null,
        };
    }

    internal static string? ValidateRequiredString(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        int min,
        int max,
        List<DecisionIssue> issues,
        string? pattern = null)
    {
        if (node is null)
        {
            AddIssue(issues, path, "invalid_type", "Invalid input: expected string, received undefined", "string");
            return null;
        }

        if (node.Kind != JsonRewriteNodeKind.StringValue)
        {
            AddIssue(issues, path, "invalid_type",
                $"Invalid input: expected string, received {DescribeType(node)}", "string");
            return null;
        }

        return ValidateStringValue(node, path, min, max, pattern, issues);
    }

    private static string? ValidateOptionalString(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        int max,
        List<DecisionIssue> issues)
    {
        if (node is null)
        {
            return null;
        }

        if (node.Kind != JsonRewriteNodeKind.StringValue)
        {
            AddIssue(issues, path, "invalid_type",
                $"Invalid input: expected string, received {DescribeType(node)}", "string");
            return null;
        }

        return ValidateStringValue(node, path, 0, max, issues: issues);
    }

    internal static string? ValidateOptionalNullableString(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        int max,
        List<DecisionIssue> issues,
        string? pattern = null)
    {
        if (node is null || node.Kind == JsonRewriteNodeKind.Null)
        {
            return null;
        }

        if (node.Kind != JsonRewriteNodeKind.StringValue)
        {
            AddIssue(issues, path, "invalid_type",
                $"Invalid input: expected string, received {DescribeType(node)}", "string");
            return null;
        }

        return ValidateStringValue(node, path, 0, max, pattern, issues);
    }

    internal static string? ValidateStringValue(
        JsonRewriteNode node,
        IReadOnlyList<object> path,
        int min,
        int max,
        string? pattern = null,
        List<DecisionIssue>? issues = null)
    {
        issues ??= [];
        if (!node.TryGetString(out string? value) || value is null)
        {
            AddIssue(issues, path, "invalid_type", "Invalid input: expected string, received undefined", "string");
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

        if (pattern is not null && !MatchesPattern(value, pattern))
        {
            AddIssue(issues, path, "invalid_format", $"Invalid string: must match pattern /{pattern}/");
        }

        return issues.Count == before ? value : null;
    }

    private static bool MatchesPattern(string value, string pattern)
    {
        if (pattern == "^[\\w.-]+$")
        {
            return value.Length > 0 && value.All(static ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '.' or '-');
        }

        if (pattern == "^[\\w-]+$")
        {
            return value.Length > 0 && value.All(static ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-');
        }

        return false;
    }

    internal static string? ValidateEnum(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        string[] values,
        List<DecisionIssue> issues)
    {
        if (node is null)
        {
            string expected = string.Join(" | ", values.Select(static value => $"\"{value}\""));
            AddIssue(issues, path, "invalid_value", $"Invalid option: expected one of {expected}");
            return null;
        }

        if (node.Kind == JsonRewriteNodeKind.StringValue
            && node.TryGetString(out string? value)
            && value is not null
            && Array.IndexOf(values, value) >= 0)
        {
            return value;
        }

        string expectedOptions = string.Join(" | ", values.Select(static value => $"\"{value}\""));
        AddIssue(issues, path, "invalid_value", $"Invalid option: expected one of {expectedOptions}");
        return null;
    }

    internal static string? ValidateOptionalNullableEnum(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        string[] values,
        List<DecisionIssue> issues)
    {
        if (node is null || node.Kind == JsonRewriteNodeKind.Null)
        {
            return null;
        }

        return ValidateEnum(node, path, values, issues);
    }

    internal static string? ReadString(JsonRewriteNode? node) =>
        node is { Kind: JsonRewriteNodeKind.StringValue } && node.TryGetString(out string? value) ? value : null;

    internal static void ValidateArrayBounds(
        int count,
        int min,
        int max,
        IReadOnlyList<object> path,
        List<DecisionIssue> issues)
    {
        if (count < min)
        {
            AddIssue(issues, path, "too_small", $"Too small: expected array to have >={min} items");
        }

        if (count > max)
        {
            AddIssue(issues, path, "too_big", $"Too big: expected array to have <={max} items");
        }
    }

    internal static void AddUnknownKeyIssue(
        JsonRewriteNode node,
        string[] allowed,
        IReadOnlyList<object> path,
        List<DecisionIssue> issues)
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

        string quoted = string.Join(", ", unknown.Select(static name => $"\"{EscapeName(name)}\""));
        string message = unknown.Count == 1
            ? $"Unrecognized key: {quoted}"
            : $"Unrecognized keys: {quoted}";
        AddIssue(issues, path, "unrecognized_keys", message);
    }

    private static string EscapeName(string name) =>
        name.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

    internal static void AddUnionTypeIssues(List<DecisionIssue> issues, IReadOnlyList<object> path, string received)
    {
        AddIssue(issues, path, "invalid_type", $"Invalid input: expected string, received {received}", "string");
        AddIssue(issues, path, "invalid_type", $"Invalid input: expected array, received {received}", "array");
    }

    private static void AddUnionTypeIssuesValue(List<DecisionIssue> issues, IReadOnlyList<object> path, string received)
    {
        AddIssue(issues, path, "invalid_type", $"Invalid input: expected string, received {received}", "string");
        AddIssue(issues, path, "invalid_type", $"Invalid input: expected boolean, received {received}", "boolean");
    }

    internal static string DescribeType(JsonRewriteNode? node) =>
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

    internal static List<object> Append(IReadOnlyList<object> path, object segment)
    {
        var result = new List<object>(path.Count + 1);
        result.AddRange(path);
        result.Add(segment);
        return result;
    }

    internal static void AddIssue(
        List<DecisionIssue> issues,
        IReadOnlyList<object> path,
        string code,
        string message,
        string? expected = null) =>
        issues.Add(new DecisionIssue(path, code, message, expected));

    private static ProxyErrorException ValidationFailure(IReadOnlyList<DecisionIssue> issues) =>
        new(ProxyError.Validation("Invalid request payload", Context, FormatIssues(issues)));

    private static List<ProxyErrorDetail> FormatIssues(IReadOnlyList<DecisionIssue> issues)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var details = new List<ProxyErrorDetail>();
        foreach (DecisionIssue issue in issues)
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

    internal sealed class DecisionIssue
    {
        public DecisionIssue(IReadOnlyList<object> path, string code, string message, string? expected = null)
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
