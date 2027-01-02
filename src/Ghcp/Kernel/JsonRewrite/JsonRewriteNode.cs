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
        JsonParseObserver.Node();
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
        JsonRewriteParseResult result = JsonRewriteParser.ParseSubtree(encoded);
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

    /// <summary>The bytes between a string token's quotes, escapes included.</summary>
    internal ReadOnlySpan<byte> StringContent => RawSpan().Span[1..^1];

    public bool TryGetNumber(out double value)
    {
        value = 0;
        if (Kind != JsonRewriteNodeKind.Number)
        {
            return false;
        }

        if (double.TryParse(
                RawSpan().Span,
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out double parsed))
        {
            value = parsed;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Whether this node is a string whose decoded text equals <paramref name="expected"/>, which must be
    /// ASCII. Never materializes the text.
    /// </summary>
    internal bool TextEquals(string expected)
    {
        if (Kind != JsonRewriteNodeKind.StringValue)
        {
            return false;
        }

        if (OwnedText is not null)
        {
            return string.Equals(OwnedText, expected, StringComparison.Ordinal);
        }

        ReadOnlySpan<byte> raw = RawSpan().Span;
        if (!raw.Contains((byte)'\\'))
        {
            return Ascii.Equals(raw[1..^1], expected);
        }

        var reader = new Utf8JsonReader(raw);
        try
        {
            return reader.Read() && reader.ValueTextEquals(expected);
        }
        catch (InvalidOperationException)
        {
            // An escaped unpaired surrogate cannot equal ASCII text.
            return false;
        }
    }

    public bool IsTruthy()
    {
        return Kind switch
        {
            JsonRewriteNodeKind.Null => false,
            JsonRewriteNodeKind.False => false,
            JsonRewriteNodeKind.True => true,
            JsonRewriteNodeKind.Number => !TryGetNumber(out double number) || (number != 0 && !double.IsNaN(number)),
            JsonRewriteNodeKind.StringValue => !IsEmptyString(),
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
            JsonRewriteNodeKind.StringValue => IsEmptyString()
                || (TryGetString(out string? text) && string.Equals(text, "developer", StringComparison.Ordinal)),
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
            JsonRewriteNodeKind.StringValue => IsEmptyString(),
            _ => false,
        };
    }

    /// <summary>
    /// True when this string node's decoded text is empty. A string parsed from source is empty exactly
    /// when only its quotes remain, so the usual case avoids materializing the UTF-16 text.
    /// </summary>
    public bool IsEmptyString()
    {
        if (Kind != JsonRewriteNodeKind.StringValue)
        {
            return false;
        }

        if (OwnedText is not null)
        {
            return OwnedText.Length == 0;
        }

        ReadOnlySpan<byte> raw = RawSpan().Span;
        if (raw.Length >= 2 && raw[0] == (byte)'"' && raw[^1] == (byte)'"')
        {
            return raw.Length == 2;
        }

        return TryGetString(out string? text) && string.IsNullOrEmpty(text);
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
