using System.Text.Json;

namespace Ghcp.Kernel.JsonRewrite;

/// <summary>
/// Applies the closed patch vocabulary in list order to one JSON document. Unchanged documents return
/// the input memory; changed documents copy untouched subtrees as raw spans.
/// </summary>
public static class JsonStreamRewriter
{
    public static JsonRewriteResult Rewrite(
        ReadOnlyMemory<byte> input,
        IReadOnlyList<JsonRewriteOp> ops,
        RequestFacts? facts = null,
        IReadOnlyDictionary<string, string>? headers = null)
    {
        JsonRewriteParseResult parsed = JsonRewriteParser.Parse(input, rejectDuplicateKeys: false);
        if (!parsed.Success)
        {
            throw new JsonException(parsed.Error ?? "invalid JSON document");
        }

        return RewriteDocument(parsed.Root!, input, parsed.HadBom, ops, facts, headers);
    }

    public static JsonRewriteResult RewriteDocument(
        JsonRewriteNode root,
        ReadOnlyMemory<byte> originalInput,
        bool hadBom,
        IReadOnlyList<JsonRewriteOp> ops,
        RequestFacts? facts = null,
        IReadOnlyDictionary<string, string>? headers = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(ops);

        Dictionary<string, string>? headerMap = JsonRewriteEngine.CopyHeaders(headers);
        JsonRewriteNode result = JsonRewriteEngine.Apply(root, ops, facts, headerMap);

        if (!result.Modified)
        {
            return new JsonRewriteResult(originalInput, bodyChanged: false, headerMap);
        }

        byte[] serialized = JsonRewriteSerializer.Serialize(result);
        if (hadBom)
        {
            byte[] withBom = new byte[serialized.Length + 3];
            withBom[0] = 0xEF;
            withBom[1] = 0xBB;
            withBom[2] = 0xBF;
            serialized.CopyTo(withBom, 3);
            serialized = withBom;
        }

        return new JsonRewriteResult(serialized, bodyChanged: true, headerMap);
    }
}
