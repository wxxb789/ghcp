using System.Text;
using System.Text.Json;
using System.Text.Unicode;

namespace Ghcp.Kernel.JsonRewrite;

/// <summary>One <see cref="Utf8JsonReader"/> pass over a contiguous JSON document.</summary>
public static class JsonRewriteParser
{
    private const int MaximumDepth = 1024;

    public static JsonRewriteParseResult Parse(ReadOnlyMemory<byte> body, bool rejectDuplicateKeys)
    {
        JsonParseObserver.FullDocument();
        return ParseDocument(body, rejectDuplicateKeys);
    }

    /// <summary>
    /// A parse of one value for a rewrite-engine predicate or producer, the only callers (exempt from the
    /// A-to-A rule until Goal 0025 C8c). A whole request or response body goes through <see cref="Parse"/>.
    /// </summary>
    internal static JsonRewriteParseResult ParseSubtree(ReadOnlyMemory<byte> value)
    {
        JsonParseObserver.SubDocument();
        return ParseDocument(value, rejectDuplicateKeys: false);
    }

    private static JsonRewriteParseResult ParseDocument(ReadOnlyMemory<byte> body, bool rejectDuplicateKeys)
    {
        ReadOnlySpan<byte> span = body.Span;
        bool hadBom = span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF;
        ReadOnlyMemory<byte> slice = hadBom ? body[3..] : body;

        if (!Utf8.IsValid(slice.Span))
        {
            return JsonRewriteParseResult.Fail(JsonRewriteParseFailure.InvalidUtf8, "invalid UTF-8");
        }

        if (slice.IsEmpty)
        {
            return JsonRewriteParseResult.Fail(JsonRewriteParseFailure.Malformed, "empty body");
        }

        var options = new JsonReaderOptions
        {
            CommentHandling = JsonCommentHandling.Disallow,
            AllowTrailingCommas = false,
            MaxDepth = MaximumDepth,
        };

        var reader = new Utf8JsonReader(slice.Span, options);
        try
        {
            if (!reader.Read())
            {
                return JsonRewriteParseResult.Fail(JsonRewriteParseFailure.Malformed, "no JSON value");
            }

            JsonRewriteNode? root = ParseValue(ref reader, slice, rejectDuplicateKeys);
            if (root is null)
            {
                return JsonRewriteParseResult.Fail(JsonRewriteParseFailure.Malformed, "unexpected token");
            }

            if (reader.Read())
            {
                return JsonRewriteParseResult.Fail(JsonRewriteParseFailure.Malformed, "trailing data");
            }

            return JsonRewriteParseResult.Ok(root, slice, hadBom);
        }
        catch (JsonException ex)
        {
            return JsonRewriteParseResult.Fail(JsonRewriteParseFailure.Malformed, ex.Message);
        }
        catch (DuplicateKeyException ex)
        {
            return JsonRewriteParseResult.Fail(JsonRewriteParseFailure.DuplicateKey, ex.Key);
        }
    }

    private static JsonRewriteNode? ParseValue(ref Utf8JsonReader reader, ReadOnlyMemory<byte> source, bool rejectDuplicateKeys)
    {
        long start = reader.TokenStartIndex;
        switch (reader.TokenType)
        {
            case JsonTokenType.StartObject:
                {
                    List<JsonRewriteProperty> props = [];
                    HashSet<string>? seen = rejectDuplicateKeys ? new HashSet<string>(StringComparer.Ordinal) : null;
                    while (reader.Read())
                    {
                        if (reader.TokenType == JsonTokenType.EndObject)
                        {
                            var node = new JsonRewriteNode(
                                JsonRewriteNodeKind.ObjectValue,
                                source,
                                checked((int)start),
                                checked((int)reader.BytesConsumed))
                            {
                                Properties = props,
                            };
                            return node;
                        }

                        if (reader.TokenType != JsonTokenType.PropertyName)
                        {
                            return null;
                        }

                        int nameStart = (int)reader.TokenStartIndex;
                        int nameLength = reader.ValueSpan.Length + 2;
                        string name = JsonWireString.Decode(ref reader);
                        if (seen is not null && !seen.Add(name))
                        {
                            throw new DuplicateKeyException(name);
                        }

                        if (!reader.Read())
                        {
                            return null;
                        }

                        JsonRewriteNode? value = ParseValue(ref reader, source, rejectDuplicateKeys);
                        if (value is null)
                        {
                            return null;
                        }

                        props.Add(new JsonRewriteProperty(name, value, source.Slice(nameStart, nameLength)));
                    }

                    return null;
                }

            case JsonTokenType.StartArray:
                {
                    List<JsonRewriteNode> elements = [];
                    while (reader.Read())
                    {
                        if (reader.TokenType == JsonTokenType.EndArray)
                        {
                            var node = new JsonRewriteNode(
                                JsonRewriteNodeKind.Array,
                                source,
                                checked((int)start),
                                checked((int)reader.BytesConsumed))
                            {
                                Elements = elements,
                            };
                            return node;
                        }

                        JsonRewriteNode? element = ParseValue(ref reader, source, rejectDuplicateKeys);
                        if (element is null)
                        {
                            return null;
                        }

                        element.OriginalIndex = elements.Count;
                        elements.Add(element);
                    }

                    return null;
                }

            case JsonTokenType.String:
                return new JsonRewriteNode(JsonRewriteNodeKind.StringValue, source, checked((int)start), checked((int)reader.BytesConsumed));
            case JsonTokenType.Number:
                return new JsonRewriteNode(JsonRewriteNodeKind.Number, source, checked((int)start), checked((int)reader.BytesConsumed));
            case JsonTokenType.True:
                return new JsonRewriteNode(JsonRewriteNodeKind.True, source, checked((int)start), checked((int)reader.BytesConsumed));
            case JsonTokenType.False:
                return new JsonRewriteNode(JsonRewriteNodeKind.False, source, checked((int)start), checked((int)reader.BytesConsumed));
            case JsonTokenType.Null:
                return new JsonRewriteNode(JsonRewriteNodeKind.Null, source, checked((int)start), checked((int)reader.BytesConsumed));
            default:
                return null;
        }
    }

    private sealed class DuplicateKeyException(string key) : Exception
    {
        public string Key { get; } = key;
    }
}
