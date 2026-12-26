using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.OpenAiChatProtocol;

/// <summary>
/// The ghc-proxy zod schema for POST /chat/completions (openai-chat.ts:16-140) plus the legacy
/// function acceptance of decision 15, in schema order with zod's dedup and 200-entry truncation.
/// </summary>
public sealed partial class OpenAiChatRequestValidator
{
    public const int MaximumDetails = 200;
    public const string Context = "openai.chat";
    public const string LegacyMaxTokensKey = "max_tokens";

    private static readonly string[] MessageRoles =
        ["user", "assistant", "system", "tool", "developer", "function"];

    private static readonly string[] ReasoningEfforts =
        ["none", "minimal", "low", "medium", "high", "xhigh", "max"];

    private static readonly string[] ImageDetails = ["low", "high", "auto"];

    public static OpenAiChatValidationResult Validate(ReadOnlyMemory<byte> body, string? contentType)
    {
        if (!IsJsonContentType(contentType))
        {
            return InvalidContentType(contentType);
        }

        OpenAiChatRequestScanner.ScanStatus status = OpenAiChatRequestScanner.Scan(body, out OpenAiChatRequestFacts? facts);
        if (status == OpenAiChatRequestScanner.ScanStatus.Valid)
        {
            return OpenAiChatValidationResult.Success(facts!);
        }

        if (status == OpenAiChatRequestScanner.ScanStatus.BadRequest)
        {
            return OpenAiChatValidationResult.Failure(ProxyError.InvalidRequest(400, "Bad Request"));
        }

        return ValidateDetailed(body);
    }

    internal static OpenAiChatValidationResult ValidateDetailed(ReadOnlyMemory<byte> body) =>
        ValidateParsed(body, JsonRewriteParser.Parse(body, rejectDuplicateKeys: false), allowTranslatedResponseFormat: false);

    internal static OpenAiChatValidationResult ValidateTranslated(ReadOnlyMemory<byte> body, string? contentType)
    {
        if (!IsJsonContentType(contentType))
        {
            return InvalidContentType(contentType);
        }

        OpenAiChatRequestScanner.ScanStatus status = OpenAiChatRequestScanner.ScanTranslated(body, out OpenAiChatRequestFacts? facts);
        if (status == OpenAiChatRequestScanner.ScanStatus.Valid)
        {
            return OpenAiChatValidationResult.Success(facts!);
        }

        if (status == OpenAiChatRequestScanner.ScanStatus.BadRequest)
        {
            return OpenAiChatValidationResult.Failure(ProxyError.InvalidRequest(400, "Bad Request"));
        }

        return ValidateDetailedTranslated(body);
    }

    internal static OpenAiChatValidationResult ValidateDetailedTranslated(ReadOnlyMemory<byte> body) =>
        ValidateParsed(body, JsonRewriteParser.Parse(body, rejectDuplicateKeys: false), allowTranslatedResponseFormat: true);

    internal static JsonRewriteParseResult? ParseSyntax(ReadOnlyMemory<byte> body, string? contentType) =>
        IsJsonContentType(contentType) ? JsonRewriteParser.Parse(body, rejectDuplicateKeys: true) : null;

    internal static OpenAiChatValidationResult ValidateSchema(
        ReadOnlyMemory<byte> body,
        string? contentType,
        JsonRewriteParseResult? parsed) =>
        parsed is null ? InvalidContentType(contentType) : ValidateParsed(body, parsed, allowTranslatedResponseFormat: false);

    internal static OpenAiChatValidationResult ValidateSchemaTranslated(
        ReadOnlyMemory<byte> body,
        string? contentType,
        JsonRewriteParseResult? parsed) =>
        parsed is null ? InvalidContentType(contentType) : ValidateParsed(body, parsed, allowTranslatedResponseFormat: true);

    internal static string? TryReadModel(ReadOnlyMemory<byte> body, JsonRewriteParseResult? parsed)
    {
        JsonRewriteParseResult document = parsed ?? JsonRewriteParser.Parse(body, rejectDuplicateKeys: false);
        if (!document.Success || document.Root is not { Kind: JsonRewriteNodeKind.ObjectValue } root)
        {
            return null;
        }

        JsonRewriteNode? model = root.FindProperty("model");
        return model is { Kind: JsonRewriteNodeKind.StringValue }
            && model.TryGetString(out string? text)
            && !string.IsNullOrEmpty(text)
            ? text
            : null;
    }

    private static OpenAiChatValidationResult InvalidContentType(string? contentType)
    {
        string received = contentType is null ? "undefined" : "string";
        return FailureIssue(
            new OpenAiIssue([], "invalid_type", $"Invalid input: expected object, received {received}", "object"));
    }

    private static OpenAiChatValidationResult ValidateParsed(
        ReadOnlyMemory<byte> body,
        JsonRewriteParseResult parsed,
        bool allowTranslatedResponseFormat)
    {
        if (!parsed.Success)
        {
            return OpenAiChatValidationResult.Failure(ProxyError.InvalidRequest(400, "Bad Request"));
        }

        JsonRewriteNode root = parsed.Root!;
        if (root.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            string received = DescribeType(root);
            return FailureIssue(
                new OpenAiIssue([], "invalid_type", $"Invalid input: expected object, received {received}", "object"));
        }

        var issues = new List<OpenAiIssue>();
        ValidateTopLevel(root, issues, allowTranslatedResponseFormat);
        if (issues.Count > 0)
        {
            return OpenAiChatValidationResult.Failure(
                ProxyError.Validation("Invalid request payload", Context, FormatIssues(issues)));
        }

        OpenAiChatRequestFacts facts = OpenAiChatRequestScanner.ExtractFacts(body);
        return OpenAiChatValidationResult.Success(facts);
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

    private static OpenAiChatValidationResult FailureIssue(OpenAiIssue issue) =>
        OpenAiChatValidationResult.Failure(
            ProxyError.Validation("Invalid request payload", Context, FormatIssues([issue])));

    private static List<ProxyErrorDetail> FormatIssues(IReadOnlyList<OpenAiIssue> issues)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var details = new List<ProxyErrorDetail>();
        foreach (OpenAiIssue issue in issues)
        {
            string pathKey = FormatPathKey(issue.Path);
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

    private static string FormatPathKey(IReadOnlyList<object> path)
    {
        if (path.Count == 0)
        {
            return string.Empty;
        }

        return string.Join('\u001E', path.Select(static segment => segment is int index ? "#" + index : "$" + segment));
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

    private sealed class OpenAiIssue
    {
        public OpenAiIssue(IReadOnlyList<object> path, string code, string message, string? expected = null)
        {
            Path = path;
            Code = code;
            Message = message;
            Expected = expected;
            Aborted = code is "invalid_type" or "invalid_value";
        }

        public IReadOnlyList<object> Path { get; }

        public string Code { get; }

        public string Message { get; }

        public string? Expected { get; }

        public bool Aborted { get; }
    }

    private static List<object> Append(IReadOnlyList<object> path, object segment)
    {
        var result = new List<object>(path.Count + 1);
        result.AddRange(path);
        result.Add(segment);
        return result;
    }

    private static void AddIssue(
        List<OpenAiIssue> issues,
        IReadOnlyList<object> path,
        string code,
        string message,
        string? expected = null) =>
        issues.Add(new OpenAiIssue(path, code, message, expected));

    private static void ValidateTopLevel(JsonRewriteNode root, List<OpenAiIssue> issues, bool allowTranslatedResponseFormat)
    {
        ValidateModel(root, issues);
        ValidateMessages(root, issues);
        ValidateTemperature(root, issues);
        ValidateTopP(root, issues);
        ValidateMaxTokens(root, issues, [LegacyMaxTokensKey], LegacyMaxTokensKey);
        ValidateMaxTokens(root, issues, ["max_completion_tokens"], "max_completion_tokens");
        ValidateStop(root, issues);
        ValidateN(root, issues);
        ValidateStream(root, issues);
        ValidatePenalty(root, issues, ["frequency_penalty"], "frequency_penalty");
        ValidatePenalty(root, issues, ["presence_penalty"], "presence_penalty");
        ValidateLogitBias(root, issues);
        ValidateLogprobs(root, issues);
        ValidateResponseFormat(root, issues, allowTranslatedResponseFormat);
        ValidateSeed(root, issues);
        ValidateTools(root, issues);
        ValidateFunctions(root, issues);
        ValidateToolChoice(root, issues);
        ValidateFunctionCall(root, issues);
        ValidateUser(root, issues);
        ValidateReasoningEffort(root, issues);
        ValidateThinkingBudget(root, issues);

        if (issues.Any(static issue => issue.Aborted))
        {
            return;
        }

        if (root.FindPropertyEntry("top_k") is not null)
        {
            AddIssue(
                issues,
                ["top_k"],
                "custom",
                "top_k is not supported by the OpenAI Chat Completions API");
        }

        ValidateToolChoiceReference(root, issues);
        ValidateFunctionCallReference(root, issues);
    }
}
