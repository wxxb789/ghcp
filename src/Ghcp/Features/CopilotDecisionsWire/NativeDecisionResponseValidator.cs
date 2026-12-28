using Ghcp.Kernel.Decisions;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.CopilotDecisionsWire;

/// <summary>
/// Validates the native /v1/decisions upstream response (src/translator/decisions/native.ts:65-99):
/// nonempty model, non-negative integer usage, exact answer count, answer type/name shape.
/// </summary>
public static class NativeDecisionResponseValidator
{
    public const string InvalidJsonMessage = "Upstream decisions response was not valid JSON.";
    public const string InvalidShapeMessage = "Upstream decisions response has an invalid shape.";
    public const string InvalidKind = "invalid_upstream_decisions_response";

    public static JsonRewriteNode Validate(JsonRewriteNode root, int questionCount)
    {
        if (root.Kind != JsonRewriteNodeKind.ObjectValue
            || !IsNonEmptyString(root.FindProperty("model"))
            || !IsValidUsage(root.FindProperty("usage")))
        {
            throw Failure(InvalidShapeMessage);
        }

        JsonRewriteNode? answers = root.FindProperty("answers");
        if (answers is not { Kind: JsonRewriteNodeKind.Array })
        {
            throw Failure(InvalidShapeMessage);
        }

        List<JsonRewriteNode> elements = answers.Elements ?? [];
        if (elements.Count != questionCount)
        {
            throw Failure(InvalidShapeMessage);
        }

        foreach (JsonRewriteNode answer in elements)
        {
            if (!IsValidAnswer(answer))
            {
                throw Failure(InvalidShapeMessage);
            }
        }

        return answers;
    }

    public static ProxyErrorException Failure(string message) =>
        new(new ProxyError(
            ProxyErrorKind.TranslationFailure,
            502,
            message,
            Code: InvalidKind));

    private static bool IsValidAnswer(JsonRewriteNode answer)
    {
        if (answer.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return false;
        }

        JsonRewriteNode? typeNode = answer.FindProperty("type");
        if (typeNode is not { Kind: JsonRewriteNodeKind.StringValue }
            || !typeNode.TryGetString(out string? type)
            || type is not ("predicate" or "choice" or "score" or "refusal"))
        {
            return false;
        }

        JsonRewriteNode? nameNode = answer.FindProperty("name");
        if (nameNode is null)
        {
            return true;
        }

        return nameNode.Kind switch
        {
            JsonRewriteNodeKind.Null => true,
            JsonRewriteNodeKind.StringValue => nameNode.TryGetString(out _),
            _ => false,
        };
    }

    private static bool IsValidUsage(JsonRewriteNode? usage)
    {
        if (usage is null || usage.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return false;
        }

        return IsNonNegativeInteger(usage.FindProperty("input_tokens"))
            && IsNonNegativeInteger(usage.FindProperty("output_tokens"));
    }

    private static bool IsNonEmptyString(JsonRewriteNode? node) =>
        node is { Kind: JsonRewriteNodeKind.StringValue }
        && node.TryGetString(out string? value)
        && !string.IsNullOrEmpty(value);

    private static bool IsNonNegativeInteger(JsonRewriteNode? node)
    {
        if (node is not { Kind: JsonRewriteNodeKind.Number } || !node.TryGetNumber(out double value))
        {
            return false;
        }

        return double.IsFinite(value)
            && value >= 0
            && value == Math.Truncate(value)
            && value <= 9_007_199_254_740_991d;
    }
}
