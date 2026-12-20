using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.OpenAiResponsesProtocol;

/// <summary>
/// The ghc-proxy zod schema for POST /responses and POST /responses/input_tokens
/// (validation/responses.ts:22-439), reproduced rule by rule with zod 4's union flattening,
/// issue order, dedup and 200-entry truncation.
/// </summary>
public sealed partial class OpenAiResponsesRequestValidator
{
    public const int MaximumDetails = 200;
    public const string CreateContext = "openai.responses";
    public const string InputTokensContext = "openai.responses.input_tokens";

    private static readonly string[] ReasoningEffortValues =
        ["none", "minimal", "low", "medium", "high", "xhigh", "max"];

    private static readonly string[] ImageDetailValues = ["low", "high", "auto", "original"];

    private static readonly string[] MessageRoles = ["user", "assistant", "system", "developer"];

    private static readonly string[] MessagePhases = ["commentary", "final_answer"];

    private static readonly string[] ItemStatusValues = ["in_progress", "completed", "incomplete"];

    private static readonly string[] ReasoningSummaryValues = ["auto", "concise", "detailed"];

    private static readonly string[] TextVerbosityValues = ["low", "medium", "high"];

    private static readonly string[] PromptCacheModeValues = ["implicit", "explicit"];

    private static readonly string[] PromptCacheRetentionValues = ["in-memory", "24h"];

    private static readonly string[] TruncationValues = ["auto", "disabled"];

    private static readonly string[] ServiceTierValues = ["auto", "default", "flex", "scale", "priority"];

    private static readonly string[] AllowedToolsModeValues = ["auto", "required"];

    private static readonly string[] BuiltInToolChoiceValues =
    [
        "file_search",
        "web_search",
        "web_search_2025_08_26",
        "web_search_preview",
        "web_search_preview_2025_03_11",
        "computer_use_preview",
        "code_interpreter",
        "image_generation",
        "apply_patch",
        "shell",
    ];

    public static OpenAiResponsesValidationResult Validate(
        ReadOnlyMemory<byte> body,
        string? contentType,
        bool useFunctionApplyPatch,
        bool inputTokensMode = false) =>
        ValidateSchema(body, contentType, ParseSyntax(body, contentType), useFunctionApplyPatch, inputTokensMode);

    internal static JsonRewriteParseResult? ParseSyntax(ReadOnlyMemory<byte> body, string? contentType) =>
        IsJsonContentType(contentType) ? JsonRewriteParser.Parse(body, rejectDuplicateKeys: true) : null;

    internal static OpenAiResponsesValidationResult ValidateSchema(
        ReadOnlyMemory<byte> body,
        string? contentType,
        JsonRewriteParseResult? parsed,
        bool useFunctionApplyPatch,
        bool inputTokensMode = false)
    {
        string context = inputTokensMode ? InputTokensContext : CreateContext;
        if (parsed is null)
        {
            string received = contentType is null ? "undefined" : "string";
            return FailureIssue(
                context,
                [],
                "invalid_type",
                $"Invalid input: expected object, received {received}",
                "object");
        }

        if (!parsed.Success)
        {
            return OpenAiResponsesValidationResult.Failure(ProxyError.InvalidRequest(400, "Bad Request"));
        }

        JsonRewriteNode root = parsed.Root!;
        if (root.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            string received = DescribeType(root);
            return FailureIssue(
                context,
                [],
                "invalid_type",
                $"Invalid input: expected object, received {received}",
                "object");
        }

        var issues = new IssueBuffer();
        ValidateRoot(root, issues, inputTokensMode, useFunctionApplyPatch);
        if (issues.Count > 0)
        {
            return OpenAiResponsesValidationResult.Failure(
                ProxyError.Validation("Invalid request payload", context, FormatIssues(issues.Items)));
        }

        OpenAiResponsesRequestFacts facts = OpenAiResponsesRequestScanner.Scan(
            body,
            root,
            parsed.HadBom,
            inputTokensMode,
            useFunctionApplyPatch);
        return OpenAiResponsesValidationResult.Success(facts);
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

    private static OpenAiResponsesValidationResult FailureIssue(
        string context,
        IReadOnlyList<object> path,
        string code,
        string message,
        string? expected = null) =>
        OpenAiResponsesValidationResult.Failure(
            ProxyError.Validation(
                "Invalid request payload",
                context,
                FormatIssues([new ResponsesIssue(path, code, message, expected)])));

    private static List<ProxyErrorDetail> FormatIssues(IReadOnlyList<ResponsesIssue> issues)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var details = new List<ProxyErrorDetail>();
        foreach (ResponsesIssue issue in issues)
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

    internal sealed class ResponsesIssue
    {
        public ResponsesIssue(
            IReadOnlyList<object> path,
            string code,
            string message,
            string? expected = null,
            bool nonAborting = false)
        {
            Path = path;
            Code = code;
            Message = message;
            Expected = expected;
            NonAborting = nonAborting || code is not ("invalid_type" or "invalid_value");
        }

        public IReadOnlyList<object> Path { get; }

        public string Code { get; }

        public string Message { get; }

        public string? Expected { get; }

        public bool NonAborting { get; }

        public bool Aborted => !NonAborting;

        public ResponsesIssue Forwarded() => new(Path, Code, Message, Expected, nonAborting: true);
    }

    private static List<object> Append(IReadOnlyList<object> path, object segment)
    {
        var result = new List<object>(path.Count + 1);
        result.AddRange(path);
        result.Add(segment);
        return result;
    }

    private static void AddIssue(
        IssueBuffer issues,
        IReadOnlyList<object> path,
        string code,
        string message,
        string? expected = null) =>
        issues.Add(path, code, message, expected);

    private static string FormatIssueKey(ResponsesIssue issue) =>
        FormatPathKey(issue.Path)
        + "\u001F" + issue.Message
        + "\u001F" + issue.Code
        + "\u001F" + issue.Expected;

    internal sealed class IssueBuffer
    {
        private static readonly ResponsesIssue[] Empty = [];
        private List<ResponsesIssue>? _items;
        private HashSet<string>? _keys;

        internal int Count => _items?.Count ?? 0;

        internal bool HasAborted { get; private set; }

        internal IReadOnlyList<ResponsesIssue> Items => (IReadOnlyList<ResponsesIssue>?)_items ?? Empty;

        internal void Add(IReadOnlyList<object> path, string code, string message, string? expected = null)
        {
            bool aborted = code is "invalid_type" or "invalid_value";
            if (aborted)
            {
                HasAborted = true;
            }

            if (_items is { Count: >= MaximumDetails })
            {
                return;
            }

            AddCore(new ResponsesIssue(path, code, message, expected));
        }

        internal void MergeFrom(IssueBuffer other)
        {
            if (other._items is not { } items)
            {
                return;
            }

            foreach (ResponsesIssue issue in items)
            {
                AddCore(issue);
            }
        }

        internal void AddForwardedFrom(IssueBuffer other)
        {
            if (other._items is not { } items || _items is { Count: >= MaximumDetails })
            {
                return;
            }

            foreach (ResponsesIssue issue in items)
            {
                AddCore(issue.NonAborting ? issue : issue.Forwarded());
            }
        }

        private void AddCore(ResponsesIssue issue)
        {
            if (issue.Aborted)
            {
                HasAborted = true;
            }

            if (_items is { Count: >= MaximumDetails })
            {
                return;
            }

            _keys ??= new HashSet<string>(StringComparer.Ordinal);
            if (!_keys.Add(FormatIssueKey(issue)))
            {
                return;
            }

            (_items ??= []).Add(issue);
        }
    }

    private static string? GetString(JsonRewriteNode? node, string property) =>
        node is { Kind: JsonRewriteNodeKind.ObjectValue }
        && node.FindProperty(property) is { Kind: JsonRewriteNodeKind.StringValue } value
        && value.TryGetString(out string? text)
            ? text
            : null;

    private static bool IsTruthy(JsonRewriteNode? node) =>
        node switch
        {
            null => false,
            { Kind: JsonRewriteNodeKind.Null } => false,
            { Kind: JsonRewriteNodeKind.False } => false,
            { Kind: JsonRewriteNodeKind.True } => true,
            { Kind: JsonRewriteNodeKind.Number } => node.TryGetNumber(out double number) && number != 0,
            { Kind: JsonRewriteNodeKind.StringValue } => node.TryGetString(out string? text) && !string.IsNullOrEmpty(text),
            { Kind: JsonRewriteNodeKind.Array } => true,
            { Kind: JsonRewriteNodeKind.ObjectValue } => true,
            _ => false,
        };
}
