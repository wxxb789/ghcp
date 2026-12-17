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
        using var buffer = new JsonRewriteBuffer(Math.Max(256, input.Length + 64));
        JsonRewriteResult result = RewriteInto(input, ops, facts, headers, buffer);
        if (!result.BodyChanged)
        {
            return result;
        }

        return new JsonRewriteResult(buffer.WrittenMemory.ToArray(), true, result.Headers);
    }

    public static JsonRewriteResult RewriteInto(
        ReadOnlyMemory<byte> input,
        IReadOnlyList<JsonRewriteOp> ops,
        RequestFacts? facts,
        IReadOnlyDictionary<string, string>? headers,
        JsonRewriteBuffer output)
    {
        ArgumentNullException.ThrowIfNull(ops);
        ArgumentNullException.ThrowIfNull(output);

        ReadOnlySpan<byte> span = input.Span;
        bool hadBom = span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF;
        ReadOnlyMemory<byte> slice = hadBom ? input[3..] : input;
        if (slice.IsEmpty)
        {
            throw new JsonException("empty body");
        }

        Dictionary<string, string>? headerMap = null;
        if (headers is not null)
        {
            headerMap = new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase);
            foreach (JsonRewriteOp op in ops)
            {
                switch (op.Kind)
                {
                    case JsonRewriteOpKind.HeaderSet:
                        headerMap[op.HeaderName!] = op.HeaderValue!;
                        break;
                    case JsonRewriteOpKind.HeaderRemove:
                        headerMap.Remove(op.HeaderName!);
                        break;
                }
            }
        }

        output.Clear();
        using var stream = new JsonRewriteStream(slice, ops, facts);
        bool changed = stream.Execute(output, hadBom);
        if (!changed)
        {
            return new JsonRewriteResult(input, bodyChanged: false, headerMap);
        }

        return new JsonRewriteResult(output.WrittenMemory, bodyChanged: true, headerMap);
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
