using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.CopilotChatWire;

/// <summary>Non-stream response patch ops for CopilotChatWire (sanitizeResponse).</summary>
public static class CopilotChatFrameProjection
{
    internal static readonly string[] RootKeys =
        ["id", "object", "created", "model", "system_fingerprint", "usage", "choices"];

    private static readonly string[] NonStreamChoiceKeys = ["index", "finish_reason", "logprobs", "message"];

    private static readonly string[] NonStreamMessageKeys = ["role", "content", "tool_calls"];

    public static JsonRewriteOp[] NonStreamOps() =>
    [
        JsonRewriteOp.ProjectObject(string.Empty, RootKeys),
        JsonRewriteOp.ProjectObject("choices[*]", NonStreamChoiceKeys),
        JsonRewriteOp.ProjectObject("choices[*].message", NonStreamMessageKeys),
        JsonRewriteOp.RemoveAtPath("choices[*].message.tool_calls", JsonPatchPredicate.Falsy),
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
}
