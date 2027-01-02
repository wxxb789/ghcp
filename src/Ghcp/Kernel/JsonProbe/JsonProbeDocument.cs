using System.Buffers;
using System.Text.Json;
using System.Text.Unicode;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Kernel.JsonProbe;

/// <summary>
/// The byte-level probe of one JSON document: it records token offsets over the original bytes in a
/// pooled array, so validation and facts read the request without building an object tree. It accepts
/// exactly what <see cref="JsonRewriteParser.Parse"/> with duplicate-key rejection accepts. Dispose
/// returns the array; no <see cref="JsonProbeValue"/> may be used afterwards.
/// </summary>
internal sealed partial class JsonProbeDocument : IDisposable
{
    private const int MaximumDepth = 1024;
    private const int MinimumTokens = 256;

    private JsonProbeToken[] _tokens;
    private int _count;

    private JsonProbeDocument(ReadOnlyMemory<byte> source, bool hadBom, JsonProbeToken[] tokens)
    {
        Source = source;
        HadBom = hadBom;
        _tokens = tokens;
    }

    /// <summary>The document without its byte order mark.</summary>
    public ReadOnlyMemory<byte> Source { get; }

    public bool HadBom { get; }

    /// <summary>False for invalid UTF-8, malformed JSON or a duplicate key: the document has no root.</summary>
    public bool Success { get; private set; }

    internal JsonProbeValue Root => Success
        ? new JsonProbeValue(this, 0)
        : throw new InvalidOperationException("The document did not parse.");

    internal ref readonly JsonProbeToken Token(int index) => ref _tokens[index];

    internal ReadOnlySpan<byte> Raw(int index) => Source.Span[_tokens[index].Start.._tokens[index].End];

    public static JsonProbeDocument Probe(ReadOnlyMemory<byte> body)
    {
        ReadOnlySpan<byte> span = body.Span;
        bool hadBom = span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF;
        ReadOnlyMemory<byte> source = hadBom ? body[3..] : body;
        var document = new JsonProbeDocument(
            source,
            hadBom,
            ArrayPool<JsonProbeToken>.Shared.Rent(Math.Max(MinimumTokens, source.Length / 64)));
        try
        {
            document.Success = !source.IsEmpty && Utf8.IsValid(source.Span) && document.Scan();
        }
        catch
        {
            document.Dispose();
            throw;
        }

        return document;
    }

    public void Dispose()
    {
        JsonProbeToken[] tokens = _tokens;
        _tokens = [];
        Success = false;
        if (tokens.Length > 0)
        {
            ArrayPool<JsonProbeToken>.Shared.Return(tokens);
        }
    }

    private bool Scan()
    {
        var reader = new Utf8JsonReader(Source.Span, new JsonReaderOptions { MaxDepth = MaximumDepth });
        int open = -1;
        try
        {
            while (reader.Read())
            {
                int start = (int)reader.TokenStartIndex;
                switch (reader.TokenType)
                {
                    case JsonTokenType.PropertyName:
                        Add(new JsonProbeToken
                        {
                            Start = start,
                            End = start + reader.ValueSpan.Length + 2,
                            Next = _count + 1,
                            Escaped = reader.ValueIsEscaped,
                        });
                        break;
                    case JsonTokenType.StartObject:
                    case JsonTokenType.StartArray:
                        CountChild(open);
                        int container = Add(new JsonProbeToken
                        {
                            Start = start,
                            Next = open,
                            Kind = reader.TokenType == JsonTokenType.StartObject
                                ? JsonRewriteNodeKind.ObjectValue
                                : JsonRewriteNodeKind.Array,
                        });
                        open = container;
                        break;
                    case JsonTokenType.EndObject:
                    case JsonTokenType.EndArray:
                        int closed = open;
                        open = _tokens[closed].Next;
                        _tokens[closed].Next = _count;
                        _tokens[closed].End = (int)reader.BytesConsumed;
                        if (reader.TokenType == JsonTokenType.EndObject && HasDuplicateName(closed))
                        {
                            return false;
                        }

                        break;
                    default:
                        CountChild(open);
                        Add(new JsonProbeToken
                        {
                            Start = start,
                            End = (int)reader.BytesConsumed,
                            Next = _count + 1,
                            Kind = reader.TokenType switch
                            {
                                JsonTokenType.String => JsonRewriteNodeKind.StringValue,
                                JsonTokenType.Number => JsonRewriteNodeKind.Number,
                                JsonTokenType.True => JsonRewriteNodeKind.True,
                                JsonTokenType.False => JsonRewriteNodeKind.False,
                                _ => JsonRewriteNodeKind.Null,
                            },
                            Escaped = reader.ValueIsEscaped,
                        });
                        break;
                }
            }
        }
        catch (JsonException)
        {
            return false;
        }

        return _count > 0;
    }

    private void CountChild(int open)
    {
        if (open >= 0)
        {
            _tokens[open].Count++;
        }
    }

    private int Add(JsonProbeToken token)
    {
        if (_count == _tokens.Length)
        {
            JsonProbeToken[] larger = ArrayPool<JsonProbeToken>.Shared.Rent(_count * 2);
            _tokens.AsSpan(0, _count).CopyTo(larger);
            ArrayPool<JsonProbeToken>.Shared.Return(_tokens);
            _tokens = larger;
        }

        _tokens[_count] = token;
        return _count++;
    }
}
