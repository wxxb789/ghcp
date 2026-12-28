using Ghcp.Kernel.Decisions;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.CopilotSystemOneWire;

/// <summary>
/// ghc-proxy's System One upstream response schema for the translated Decisions path
/// (src/translator/decisions/systemone-to-openai.ts:1-80).
/// </summary>
public static class DecisionResponseValidator
{
    public const string InvalidJsonMessage = "Upstream decisions response was not valid JSON.";
    public const string InvalidShapeMessage = "Upstream decisions response has an invalid shape.";
    public const string MissingOrExtraMessage = "Upstream decisions response has missing or extra answers.";
    public const string InvalidKind = "invalid_upstream_decisions_response";

    public static JsonRewriteNode ParseAndValidate(
        ReadOnlyMemory<byte> upstreamBody,
        IReadOnlyList<DecisionRequestMap.QuestionMapping> questions)
    {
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

        foreach (JsonRewriteProperty property in answersNode.Properties ?? [])
        {
            if (!IsValidAnswer(property.Value))
            {
                throw Failure(InvalidShapeMessage);
            }
        }

        var expected = new HashSet<string>(questions.Select(static question => question.Key), StringComparer.Ordinal);
        List<string> answeredKeys = DistinctKeys(answersNode);
        if (answeredKeys.Count != expected.Count || answeredKeys.Any(key => !expected.Contains(key)))
        {
            throw Failure(MissingOrExtraMessage);
        }

        return root;
    }

    private static bool IsValidAnswer(JsonRewriteNode node)
    {
        if (node.Kind != JsonRewriteNodeKind.ObjectValue)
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
        if (box is null || box.Kind != JsonRewriteNodeKind.ObjectValue || box.Properties?.Count != 4)
        {
            return false;
        }

        if (!IsFiniteNumber(box.FindProperty("top"))
            || !IsFiniteNumber(box.FindProperty("bottom"))
            || !IsFiniteNumber(box.FindProperty("left"))
            || !IsFiniteNumber(box.FindProperty("right")))
        {
            return false;
        }

        JsonRewriteNode? confidence = node.FindProperty("confidence");
        return confidence is not null
            && (confidence.Kind == JsonRewriteNodeKind.Null || IsFiniteNumber(confidence));
    }

    private static bool IsValidUsage(JsonRewriteNode? node)
    {
        if (node is null || node.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return false;
        }

        if (!IsNonNegativeInteger(node.FindProperty("input_tokens"))
            || !IsNonNegativeInteger(node.FindProperty("output_tokens")))
        {
            return false;
        }

        foreach (string detail in new[] { "cached_tokens", "cache_write_tokens", "reasoning_tokens" })
        {
            JsonRewriteNode? value = node.FindProperty(detail);
            if (value is not null && !IsNonNegativeInteger(value))
            {
                return false;
            }
        }

        return true;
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

    internal static List<string> DistinctKeys(JsonRewriteNode node)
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

    internal static ProxyErrorException Failure(string message) =>
        new(new ProxyError(
            ProxyErrorKind.TranslationFailure,
            502,
            message,
            Code: InvalidKind));
}
