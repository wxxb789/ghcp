using Ghcp.Kernel.Decisions;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.SystemOne;

/// <summary>
/// Validates the public System One response shape (src/routes/systemone/response.ts:1-46) and returns
/// the upstream JSON bytes unchanged on success.
/// </summary>
public static class SystemOneResponseValidator
{
    public const string InvalidJsonMessage = "Upstream System One response was not valid JSON.";
    public const string InvalidShapeMessage = "Upstream System One response has an invalid shape.";
    public const string MissingOrExtraMessage = "Upstream System One response has missing or extra answers.";
    public const string InvalidAnswerMessage = "Upstream System One response has an invalid answer.";
    public const string InvalidKind = "invalid_upstream_systemone_response";

    public static ReadOnlyMemory<byte> Validate(ReadOnlyMemory<byte> upstreamBody, IReadOnlyList<string> questionKeys)
    {
        ArgumentNullException.ThrowIfNull(questionKeys);
        JsonRewriteParseResult parsed = JsonRewriteParser.Parse(upstreamBody, rejectDuplicateKeys: false);
        if (!parsed.Success)
        {
            throw Failure(InvalidJsonMessage);
        }

        JsonRewriteNode root = parsed.Root!;
        if (root.Kind != JsonRewriteNodeKind.ObjectValue
            || !IsNonEmptyString(root.FindProperty("model"))
            || !IsValidUsage(root.FindProperty("usage")))
        {
            throw Failure(InvalidShapeMessage);
        }

        JsonRewriteNode? answersNode = root.FindProperty("answers");
        if (answersNode is null || answersNode.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            throw Failure(InvalidShapeMessage);
        }

        List<string> answerKeys = DistinctKeys(answersNode);
        var expected = new HashSet<string>(questionKeys, StringComparer.Ordinal);
        if (answerKeys.Count != questionKeys.Count || answerKeys.Any(key => !expected.Contains(key)))
        {
            throw Failure(MissingOrExtraMessage);
        }

        foreach (JsonRewriteProperty property in answersNode.Properties ?? [])
        {
            if (!IsValidAnswer(property.Value))
            {
                throw Failure(InvalidAnswerMessage);
            }
        }

        return upstreamBody;
    }

    private static List<string> DistinctKeys(JsonRewriteNode node)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var keys = new List<string>();
        foreach (JsonRewriteProperty property in node.Properties ?? [])
        {
            if (seen.Add(property.Name))
            {
                keys.Add(property.Name);
            }
        }

        return keys;
    }

    private static bool IsValidUsage(JsonRewriteNode? node) =>
        node is { Kind: JsonRewriteNodeKind.ObjectValue }
        && IsNonNegativeInteger(node.FindProperty("input_tokens"))
        && IsNonNegativeInteger(node.FindProperty("output_tokens"));

    private static bool IsValidAnswer(JsonRewriteNode? node)
    {
        if (node is null || node.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return false;
        }

        string? type = ReadString(node.FindProperty("type"));
        return type switch
        {
            "noul" => IsProbability(node.FindProperty("noul")),
            "choice" => IsString(node.FindProperty("choice"))
                && IsProbability(node.FindProperty("confidence"))
                && IsProbabilityMap(node.FindProperty("probabilities")),
            "score" => IsFiniteNumber(node.FindProperty("score"))
                && IsProbability(node.FindProperty("confidence"))
                && IsPlainObject(node.FindProperty("legend"))
                && IsProbabilityMap(node.FindProperty("probabilities")),
            "box" => IsValidBox(node),
            "refusal" => true,
            _ => false,
        };
    }

    private static bool IsValidBox(JsonRewriteNode node)
    {
        JsonRewriteNode? box = node.FindProperty("box");
        if (box is null || box.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return false;
        }

        if (!TryFinite(box.FindProperty("top"), out double top)
            || !TryFinite(box.FindProperty("bottom"), out double bottom)
            || !TryFinite(box.FindProperty("left"), out double left)
            || !TryFinite(box.FindProperty("right"), out double right)
            || top > bottom
            || left > right)
        {
            return false;
        }

        JsonRewriteNode? confidence = node.FindProperty("confidence");
        return confidence is not null
            && (confidence.Kind == JsonRewriteNodeKind.Null || IsProbability(confidence));
    }

    private static bool IsProbabilityMap(JsonRewriteNode? node)
    {
        if (node is null || node.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return false;
        }

        foreach (JsonRewriteProperty property in node.Properties ?? [])
        {
            if (!IsProbability(property.Value))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsPlainObject(JsonRewriteNode? node) =>
        node is { Kind: JsonRewriteNodeKind.ObjectValue };

    private static bool IsNonEmptyString(JsonRewriteNode? node) =>
        node is { Kind: JsonRewriteNodeKind.StringValue }
        && node.TryGetString(out string? value)
        && !string.IsNullOrEmpty(value);

    private static bool IsString(JsonRewriteNode? node) =>
        node is { Kind: JsonRewriteNodeKind.StringValue };

    private static bool IsProbability(JsonRewriteNode? node) =>
        TryFinite(node, out double value) && value >= 0 && value <= 1;

    private static bool IsFiniteNumber(JsonRewriteNode? node) =>
        TryFinite(node, out _);

    private static bool IsNonNegativeInteger(JsonRewriteNode? node) =>
        TryFinite(node, out double value)
        && value >= 0
        && value == Math.Truncate(value)
        && value <= 9_007_199_254_740_991d;

    private static bool TryFinite(JsonRewriteNode? node, out double value)
    {
        value = 0;
        return node is { Kind: JsonRewriteNodeKind.Number }
            && node.TryGetNumber(out value)
            && double.IsFinite(value);
    }

    private static string? ReadString(JsonRewriteNode? node) =>
        node is { Kind: JsonRewriteNodeKind.StringValue } && node.TryGetString(out string? value) ? value : null;

    private static ProxyErrorException Failure(string message) =>
        new(new ProxyError(
            ProxyErrorKind.TranslationFailure,
            502,
            message,
            Code: InvalidKind));
}
