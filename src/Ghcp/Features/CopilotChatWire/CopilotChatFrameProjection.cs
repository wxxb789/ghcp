using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.CopilotChatWire;

/// <summary>Response and stream-frame patch ops for CopilotChatWire (sanitizeResponse / sanitizeChunk).</summary>
public static class CopilotChatFrameProjection
{
    private static readonly string[] RootKeys =
        ["id", "object", "created", "model", "system_fingerprint", "usage", "choices"];

    private static readonly string[] NonStreamChoiceKeys = ["index", "finish_reason", "logprobs", "message"];

    private static readonly string[] NonStreamMessageKeys = ["role", "content", "tool_calls"];

    private static readonly string[] StreamChoiceKeys = ["index", "finish_reason", "logprobs", "delta"];

    private static readonly string[] StreamDeltaKeys = ["role", "content", "reasoning_text", "tool_calls"];

    public static JsonRewriteOp[] NonStreamOps() =>
    [
        JsonRewriteOp.ProjectObject(string.Empty, RootKeys),
        JsonRewriteOp.ProjectObject("choices[*]", NonStreamChoiceKeys),
        JsonRewriteOp.ProjectObject("choices[*].message", NonStreamMessageKeys),
        JsonRewriteOp.RemoveAtPath("choices[*].message.tool_calls", JsonPatchPredicate.Falsy),
    ];

    public static JsonRewriteOp[] StreamChunkOps() =>
    [
        JsonRewriteOp.ProjectObject(string.Empty, RootKeys),
        JsonRewriteOp.ProjectObject("choices[*]", StreamChoiceKeys),
        JsonRewriteOp.ProjectObject("choices[*].delta", StreamDeltaKeys),
        JsonRewriteOp.RemoveAtPath("choices[*].delta.role", JsonPatchPredicate.ChatDeltaRoleDropped),
    ];

    public static bool TryValidateNonStream(JsonRewriteNode root, out string reason)
    {
        if (root.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            reason = "upstream response body is not a JSON object";
            return false;
        }

        JsonRewriteNode? choices = root.FindProperty("choices");
        if (choices is null)
        {
            reason = "upstream response body has no choices";
            return false;
        }

        if (choices.Kind != JsonRewriteNodeKind.Array)
        {
            reason = "upstream response choices is not an array";
            return false;
        }

        for (int index = 0; index < choices.Elements!.Count; index++)
        {
            JsonRewriteNode choice = choices.Elements[index];
            if (choice.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                reason = $"upstream response choice {index} is not an object";
                return false;
            }

            JsonRewriteNode? message = choice.FindProperty("message");
            if (message is null || message.Kind == JsonRewriteNodeKind.Null)
            {
                reason = $"upstream response choice {index} has no message";
                return false;
            }
        }

        reason = string.Empty;
        return true;
    }

    public static bool TryValidateStreamChunk(JsonRewriteNode root, out string reason)
    {
        if (root.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            reason = "stream frame is not a JSON object";
            return false;
        }

        JsonRewriteNode? choices = root.FindProperty("choices");
        if (choices is null || choices.Kind != JsonRewriteNodeKind.Array)
        {
            reason = "stream frame has no choices array";
            return false;
        }

        foreach (JsonRewriteNode choice in choices.Elements!)
        {
            if (choice.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                reason = "stream frame choice is not an object";
                return false;
            }

            JsonRewriteNode? delta = choice.FindProperty("delta");
            if (delta is null || delta.Kind == JsonRewriteNodeKind.Null)
            {
                reason = "stream frame choice has no delta";
                return false;
            }
        }

        reason = string.Empty;
        return true;
    }
}
