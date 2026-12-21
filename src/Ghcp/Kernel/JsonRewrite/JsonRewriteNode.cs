using System.Text;
using System.Text.Json;

namespace Ghcp.Kernel.JsonRewrite;

/// <summary>
/// A parsed JSON value. Original nodes keep a span into the source buffer and are copied raw until an op
/// changes them; replaced values carry their own encoded bytes.
/// </summary>
public sealed class JsonRewriteNode
{
    internal JsonRewriteNode(JsonRewriteNodeKind kind, ReadOnlyMemory<byte> source, int start, int end)
    {
        Kind = kind;
        Source = source;
        Start = start;
        End = end;
        OriginalIndex = -1;
    }

    public JsonRewriteNodeKind Kind { get; }

    internal ReadOnlyMemory<byte> Source { get; }

    internal int Start { get; }

    internal int End { get; }

    internal bool Modified { get; set; }

    internal int OriginalIndex { get; set; }

    internal List<JsonRewriteProperty>? Properties { get; set; }

    internal List<JsonRewriteNode>? Elements { get; set; }

    internal string? OwnedText { get; set; }

    public static JsonRewriteNode FromEncoded(ReadOnlyMemory<byte> encoded, bool modified = false)
    {
        JsonRewriteParseResult result = JsonRewriteParser.Parse(encoded, rejectDuplicateKeys: false);
        if (!result.Success)
        {
            throw new InvalidOperationException("encoded JSON value is not valid: " + result.Error);
        }

        JsonRewriteNode node = result.Root!;
        node.Modified = modified;
        return node;
    }

    public static JsonRewriteNode NewString(string text)
    {
        byte[] encoded = EncodeString(text);
        var node = new JsonRewriteNode(JsonRewriteNodeKind.StringValue, encoded, 0, encoded.Length)
        {
            OwnedText = text,
        };
        return node;
    }

    internal static JsonRewriteNode NewObject(IReadOnlyList<JsonRewriteProperty> properties) =>
        new(JsonRewriteNodeKind.ObjectValue, default, 0, 0)
        {
            Modified = true,
            Properties = [.. properties],
        };

    internal static JsonRewriteNode NewArray(IReadOnlyList<JsonRewriteNode> elements)
    {
        var copy = new List<JsonRewriteNode>(elements.Count);
        for (int index = 0; index < elements.Count; index++)
        {
            JsonRewriteNode element = elements[index];
            if (element.OriginalIndex < 0)
            {
                element.OriginalIndex = index;
            }

            copy.Add(element);
        }

        return new JsonRewriteNode(JsonRewriteNodeKind.Array, default, 0, 0)
        {
            Modified = true,
            Elements = copy,
        };
    }

    public static JsonRewriteNode NewRaw(string json)
    {
        byte[] encoded = Encoding.UTF8.GetBytes(json);
        return FromEncoded(encoded);
    }

    public static byte[] EncodeString(string text) => JsonWireString.Encode(text);

    public JsonRewriteNode? FindProperty(string name)
    {
        if (Properties is null)
        {
            return null;
        }

        for (int index = Properties.Count - 1; index >= 0; index--)
        {
            JsonRewriteProperty property = Properties[index];
            if (string.Equals(property.Name, name, StringComparison.Ordinal))
            {
                return property.Value;
            }
        }

        return null;
    }

    public JsonRewriteProperty? FindPropertyEntry(string name)
    {
        if (Properties is null)
        {
            return null;
        }

        for (int index = Properties.Count - 1; index >= 0; index--)
        {
            JsonRewriteProperty property = Properties[index];
            if (string.Equals(property.Name, name, StringComparison.Ordinal))
            {
                return property;
            }
        }

        return null;
    }

    public bool TryGetString(out string? value)
    {
        value = null;
        if (Kind != JsonRewriteNodeKind.StringValue)
        {
            return false;
        }

        if (OwnedText is not null)
        {
            value = OwnedText;
            return true;
        }

        if (TryDecodeScalar(out string? decoded))
        {
            value = decoded;
            return true;
        }

        return false;
    }

    public bool TryGetNumber(out double value)
    {
        value = 0;
        if (Kind != JsonRewriteNodeKind.Number)
        {
            return false;
        }

        if (TryDecodeScalar(out string? text) && double.TryParse(
                text,
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out double parsed))
        {
            value = parsed;
            return true;
        }

        return false;
    }

    public bool IsTruthy()
    {
        return Kind switch
        {
            JsonRewriteNodeKind.Null => false,
            JsonRewriteNodeKind.False => false,
            JsonRewriteNodeKind.True => true,
            JsonRewriteNodeKind.Number => !TryGetNumber(out double number) || (number != 0 && !double.IsNaN(number)),
            JsonRewriteNodeKind.StringValue => TryGetString(out string? text) && !string.IsNullOrEmpty(text),
            _ => true,
        };
    }

    public bool IsNullOrFalsyStringOrDeveloper()
    {
        return Kind switch
        {
            JsonRewriteNodeKind.Null => true,
            JsonRewriteNodeKind.False => true,
            JsonRewriteNodeKind.Number => TryGetNumber(out double number) && number == 0,
            JsonRewriteNodeKind.StringValue => TryGetString(out string? text) && (string.IsNullOrEmpty(text) || string.Equals(text, "developer", StringComparison.Ordinal)),
            _ => false,
        };
    }

    /// <summary>JavaScript truthiness of a JSON value: null, false, 0, and "" are falsy; arrays and objects are truthy.</summary>
    public bool IsJsFalsy()
    {
        return Kind switch
        {
            JsonRewriteNodeKind.Null => true,
            JsonRewriteNodeKind.False => true,
            JsonRewriteNodeKind.Number => TryGetNumber(out double number) && number == 0,
            JsonRewriteNodeKind.StringValue => TryGetString(out string? text) && string.IsNullOrEmpty(text),
            _ => false,
        };
    }

    internal ReadOnlyMemory<byte> RawSpan()
    {
        return Source.Slice(Start, End - Start);
    }

    private bool TryDecodeScalar(out string? value)
    {
        value = null;
        ReadOnlySpan<byte> span = RawSpan().Span;
        try
        {
            var reader = new Utf8JsonReader(span);
            if (!reader.Read())
            {
                return false;
            }

            value = reader.TokenType switch
            {
                JsonTokenType.String => JsonWireString.Decode(ref reader),
                JsonTokenType.Number => Encoding.UTF8.GetString(reader.ValueSpan),
                JsonTokenType.True => "true",
                JsonTokenType.False => "false",
                JsonTokenType.Null => "null",
                _ => null,
            };
            return value is not null;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
