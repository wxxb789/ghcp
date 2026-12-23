using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.GenerativePipeline;

internal sealed class OverloadFallbackModelDisclosure
{
    private readonly string _model;
    private readonly JsonRewriteValue _modelValue;

    public OverloadFallbackModelDisclosure(string model)
    {
        _model = model;
        _modelValue = JsonRewriteValue.Text(model);
    }

    internal string Model => _model;

    public ReadOnlyMemory<byte> RewriteData(ReadOnlyMemory<byte> data) =>
        data.Span.IndexOf("\"model\""u8) < 0 ? data : RewriteJson(data);

    public ReadOnlyMemory<byte> RewriteJson(ReadOnlyMemory<byte> body) =>
        RewriteJson(body, JsonRewriteParser.Parse(body, rejectDuplicateKeys: false));

    public ReadOnlyMemory<byte> RewriteJson(ReadOnlyMemory<byte> body, JsonRewriteParseResult parsed)
    {
        if (parsed.Root is not { Kind: JsonRewriteNodeKind.ObjectValue } root)
        {
            return body;
        }

        List<JsonRewriteOp>? ops = null;
        ReplaceModel(root, "model", ref ops);
        ReplaceModel(root.FindProperty("message"), "message.model", ref ops);
        ReplaceModel(root.FindProperty("response"), "response.model", ref ops);
        return ops is null
            ? body
            : JsonStreamRewriter.RewriteDocument(root, body, parsed.HadBom, ops).Body;
    }

    private void ReplaceModel(JsonRewriteNode? owner, string path, ref List<JsonRewriteOp>? ops)
    {
        if (owner is { Kind: JsonRewriteNodeKind.ObjectValue }
            && owner.FindProperty("model") is { Kind: JsonRewriteNodeKind.StringValue } node
            && node.TryGetString(out string? actual)
            && actual != _model)
        {
            (ops ??= []).Add(JsonRewriteOp.SetAtPath(path, _modelValue));
        }
    }
}
