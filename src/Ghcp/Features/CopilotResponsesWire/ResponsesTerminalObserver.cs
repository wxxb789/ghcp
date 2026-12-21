using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.CopilotResponsesWire;

/// <summary>
/// Observes the upstream Responses terminal event (or non-stream response) on the frame parse the
/// identity patch already performed. EOF without a terminal event is response_stream_eof unless
/// the client aborted.
/// </summary>
public sealed class ResponsesTerminalObserver
{
    public bool HasTerminal { get; private set; }

    public bool Failed { get; private set; }

    internal void Observe(in ResponsesFrameFacts facts)
    {
        if (!facts.IsValidObject
            || facts.Type is not ("response.completed" or "response.incomplete" or "response.failed")
            || !facts.ResponseIsObject)
        {
            return;
        }

        HasTerminal = true;
        if (facts.ResponseStatus == "failed" || facts.ResponseErrorTruthy)
        {
            Failed = true;
        }
    }

    public void Observe(JsonRewriteNode? parsedRoot)
    {
        if (parsedRoot is not { Kind: JsonRewriteNodeKind.ObjectValue } root)
        {
            return;
        }

        string? type = GetString(root, "type");
        if (type is not ("response.completed" or "response.incomplete" or "response.failed"))
        {
            return;
        }

        if (root.FindProperty("response") is not { Kind: JsonRewriteNodeKind.ObjectValue } response)
        {
            return;
        }

        HasTerminal = true;
        if (GetString(response, "status") == "failed"
            || IsTruthy(response.FindProperty("error")))
        {
            Failed = true;
        }
    }

    public PatchTerminal Complete(bool clientAborted, bool upstreamFailed = false)
    {
        if (Failed)
        {
            return PatchTerminal.ResponseFailed;
        }

        if (!HasTerminal && !clientAborted && !upstreamFailed)
        {
            return PatchTerminal.ResponseStreamEof;
        }

        return PatchTerminal.None;
    }

    public static PatchTerminal ObserveNonStream(JsonRewriteNode? root)
    {
        if (root is not { Kind: JsonRewriteNodeKind.ObjectValue } response)
        {
            return PatchTerminal.None;
        }

        return GetString(response, "status") == "failed" || IsTruthy(response.FindProperty("error"))
            ? PatchTerminal.ResponseFailed
            : PatchTerminal.None;
    }

    public static bool IsTruthy(JsonRewriteNode? node) =>
        node switch
        {
            null => false,
            { Kind: JsonRewriteNodeKind.Null or JsonRewriteNodeKind.False } => false,
            { Kind: JsonRewriteNodeKind.True } => true,
            { Kind: JsonRewriteNodeKind.Number } => node.TryGetNumber(out double number) && number != 0,
            { Kind: JsonRewriteNodeKind.StringValue } => node.TryGetString(out string? text) && !string.IsNullOrEmpty(text),
            { Kind: JsonRewriteNodeKind.Array } => true,
            { Kind: JsonRewriteNodeKind.ObjectValue } => true,
            _ => false,
        };

    private static string? GetString(JsonRewriteNode node, string property) =>
        node.FindProperty(property) is { Kind: JsonRewriteNodeKind.StringValue } value
        && value.TryGetString(out string? text)
            ? text
            : null;
}
