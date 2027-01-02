using Ghcp.Kernel.JsonProbe;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.AnthropicMessagesProtocol;

/// <summary>
/// The ghc-proxy zod schema for POST /v1/messages (anthropic-messages.ts:16-321), reproduced rule by
/// rule with zod 4's union best-match, detail order, dedup and 200-entry truncation.
/// </summary>
public sealed partial class AnthropicMessagesRequestValidator
{
    public const int MaximumDetails = 200;
    public const string Context = "anthropic.messages";
    public const string CountTokensContext = "anthropic.messages.count_tokens";
    public const string LegacyOutputFormatKey = "output_format";

    private static readonly string[] ImageMediaTypes =
        ["image/jpeg", "image/png", "image/gif", "image/webp"];

    private static readonly string[] EffortValues =
        ["low", "medium", "high", "xhigh", "max"];

    private static readonly string[] ServiceTierValues =
        ["auto", "standard_only"];

    private static readonly string[] ServerToolResultTypes =
    [
        "server_tool_result",
        "advisor_tool_result",
        "web_search_tool_result",
        "web_fetch_tool_result",
        "code_execution_tool_result",
        "bash_code_execution_tool_result",
        "text_editor_code_execution_tool_result",
        "tool_search_tool_result",
    ];

    public static AnthropicMessagesValidationResult Validate(
        ReadOnlyMemory<byte> body,
        string? contentType,
        bool acceptToolReference = false,
        AnthropicMessagesValidationMode mode = AnthropicMessagesValidationMode.Normal)
    {
        using JsonProbeDocument? probe = ProbeSyntax(body, contentType);
        return ValidateSchema(body, contentType, probe, acceptToolReference, mode);
    }

    /// <summary>The syntax step: null when the content type is not JSON. The caller disposes the probe.</summary>
    internal static JsonProbeDocument? ProbeSyntax(ReadOnlyMemory<byte> body, string? contentType) =>
        IsJsonContentType(contentType) ? JsonProbeDocument.Probe(body) : null;

    internal static AnthropicMessagesValidationResult ValidateSchema(
        ReadOnlyMemory<byte> body,
        string? contentType,
        JsonProbeDocument? probe,
        bool acceptToolReference = false,
        AnthropicMessagesValidationMode mode = AnthropicMessagesValidationMode.Normal)
    {
        string param = mode == AnthropicMessagesValidationMode.CountTokens ? CountTokensContext : Context;
        if (probe is null)
        {
            string received = contentType is null ? "undefined" : "string";
            return FailureIssue(
                [],
                "invalid_type",
                $"Invalid input: expected object, received {received}",
                "object",
                param);
        }

        if (!probe.Success)
        {
            return AnthropicMessagesValidationResult.Failure(ProxyError.InvalidRequest(400, "Bad Request"));
        }

        JsonProbeValue root = probe.Root;
        if ((!root.IsObject || !IsValidRoot(root, acceptToolReference, mode))
            && CollectError(body, acceptToolReference, mode, param) is { } error)
        {
            return AnthropicMessagesValidationResult.Failure(error);
        }

        return AnthropicMessagesValidationResult.Success(
            AnthropicMessagesRequestFacts.Create(body, root, probe.HadBom));
    }

    /// <summary>
    /// The issue-collecting walk over a tree built only here, off the success path: the 400 for a body
    /// the probe did not accept, or null when the walk reports no issue.
    /// </summary>
    internal static ProxyError? CollectError(
        ReadOnlyMemory<byte> body,
        bool acceptToolReference,
        AnthropicMessagesValidationMode mode,
        string param)
    {
        JsonRewriteNode root = JsonRewriteParser.Parse(body, rejectDuplicateKeys: true).Root!;
        if (root.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            string received = DescribeType(root);
            return FailureIssue(
                [],
                "invalid_type",
                $"Invalid input: expected object, received {received}",
                "object",
                param).Error;
        }

        var issues = new List<Issue>();
        ValidateRoot(root, issues, acceptToolReference, mode);
        return issues.Count > 0
            ? ProxyError.Validation("Invalid request payload", param, FormatIssues(issues))
            : null;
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

    private static AnthropicMessagesValidationResult FailureIssue(
        IReadOnlyList<object> path,
        string code,
        string message,
        string? expected = null,
        string? param = null) =>
        AnthropicMessagesValidationResult.Failure(
            ProxyError.Validation(
                "Invalid request payload",
                param ?? Context,
                FormatIssues([new Issue(path, code, message, expected)])));

    private static List<ProxyErrorDetail> FormatIssues(IReadOnlyList<Issue> issues)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var details = new List<ProxyErrorDetail>();
        foreach (Issue issue in issues)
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

    private sealed class Issue
    {
        public Issue(IReadOnlyList<object> path, string code, string message, string? expected = null)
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
        List<Issue> issues,
        IReadOnlyList<object> path,
        string code,
        string message,
        string? expected = null) =>
        issues.Add(new Issue(path, code, message, expected));

    private static void ValidateRoot(
        JsonRewriteNode root,
        List<Issue> issues,
        bool acceptToolReference,
        AnthropicMessagesValidationMode mode)
    {
        ValidateModel(root, issues);
        ValidateMessages(root, issues, acceptToolReference);
        ValidateSystem(root, issues);
        ValidateMetadata(root, issues);
        ValidateStopSequences(root, issues);
        ValidateStream(root, issues);
        ValidateTemperature(root, issues);
        ValidateTopP(root, issues);
        ValidateTopK(root, issues);
        ValidateTools(root, issues);
        ValidateToolChoice(root, issues);
        ValidateThinking(root, issues);
        ValidateOutputConfig(root, issues);
        ValidateServiceTier(root, issues);
        ValidateMaxTokens(root, issues, mode == AnthropicMessagesValidationMode.Normal);
        ValidateLegacyOutputFormat(root, issues);

        if (issues.Any(static issue => issue.Aborted))
        {
            return;
        }

        JsonRewriteNode? toolChoice = root.FindProperty("tool_choice");
        if (toolChoice is { Kind: JsonRewriteNodeKind.ObjectValue }
            && GetString(toolChoice, "type") == "tool"
            && toolChoice.FindProperty("name") is { Kind: JsonRewriteNodeKind.StringValue } nameNode
            && nameNode.TryGetString(out string? name)
            && name is not null
            && !HasDeclaredTool(root, name))
        {
            AddIssue(
                issues,
                ["tool_choice", "name"],
                "custom",
                "tool_choice.name must reference a declared tool");
        }
    }

    private static bool HasDeclaredTool(JsonRewriteNode root, string name)
    {
        if (root.FindProperty("tools") is not { Kind: JsonRewriteNodeKind.Array } tools)
        {
            return false;
        }

        foreach (JsonRewriteNode tool in tools.Elements!)
        {
            if (tool.Kind == JsonRewriteNodeKind.ObjectValue
                && tool.FindProperty("name") is { Kind: JsonRewriteNodeKind.StringValue } toolName
                && toolName.TryGetString(out string? value)
                && string.Equals(value, name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string? GetString(JsonRewriteNode node, string property) =>
        node.FindProperty(property) is { Kind: JsonRewriteNodeKind.StringValue } value
        && value.TryGetString(out string? text)
            ? text
            : null;
}
