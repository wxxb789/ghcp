using System.Globalization;
using System.Text.Json;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Kernel.JsonProbe;

/// <summary>
/// A cursor on one value of a <see cref="JsonProbeDocument"/>. The default value is an absent one, on
/// which every question answers false.
/// </summary>
internal readonly struct JsonProbeValue
{
    private readonly JsonProbeDocument? _document;
    private readonly int _index;

    internal JsonProbeValue(JsonProbeDocument document, int index)
    {
        _document = document;
        _index = index;
    }

    public bool Exists => _document is not null;

    public bool IsObject => Is(JsonRewriteNodeKind.ObjectValue);

    public bool IsArray => Is(JsonRewriteNodeKind.Array);

    public bool IsString => Is(JsonRewriteNodeKind.StringValue);

    public bool IsNumber => Is(JsonRewriteNodeKind.Number);

    public bool IsNull => Is(JsonRewriteNodeKind.Null);

    public bool IsTrue => Is(JsonRewriteNodeKind.True);

    public bool IsBoolean => IsTrue || Is(JsonRewriteNodeKind.False);

    /// <summary>The element or property count of a container; 0 otherwise.</summary>
    public int Count => _document is null ? 0 : _document.Token(_index).Count;

    /// <summary>The value's bytes in the request, a string's quotes included.</summary>
    public ReadOnlySpan<byte> Raw => _document is null ? default : _document.Raw(_index);

    /// <summary>The bytes between a string's quotes, escapes included.</summary>
    public ReadOnlySpan<byte> Content => IsString ? Raw[1..^1] : default;

    public bool IsEmptyString => IsString && Content.IsEmpty;

    public bool IsNonEmptyString => IsString && !Content.IsEmpty;

    public bool Is(JsonRewriteNodeKind kind) => _document is not null && _document.Token(_index).Kind == kind;

    /// <summary>The value of the property named <paramref name="name"/>; absent when this is not an object.</summary>
    public JsonProbeValue Property(ReadOnlySpan<byte> name)
    {
        if (IsObject)
        {
            foreach (JsonProbeProperty property in Properties())
            {
                if (property.NameIs(name))
                {
                    return property.Value;
                }
            }
        }

        return default;
    }

    /// <summary>The elements of an array; nothing for any other value.</summary>
    public JsonProbeElements Elements() => IsArray ? new(_document!, _index + 1, Count) : default;

    /// <summary>The properties of an object; nothing for any other value.</summary>
    public JsonProbeProperties Properties() => IsObject ? new(_document!, _index + 1, Count) : default;

    /// <summary>Whether this is a string whose decoded text equals the ASCII <paramref name="expected"/>.</summary>
    public bool TextEquals(ReadOnlySpan<byte> expected)
    {
        if (!IsString)
        {
            return false;
        }

        return _document!.Token(_index).Escaped
            ? JsonStringProbe.Matches(Content, expected)
            : Content.SequenceEqual(expected);
    }

    /// <summary>Whether two strings decode to the same text.</summary>
    public bool SameText(JsonProbeValue other) => IsString && other.IsString && _document!.SameText(_index, other._index);

    public bool TryGetNumber(out double value)
    {
        value = 0;
        return IsNumber && double.TryParse(Raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>The decoded text of a string. Allocates, so only for text that must leave as a string.</summary>
    public string? Decode()
    {
        if (!IsString)
        {
            return null;
        }

        var reader = new Utf8JsonReader(Raw);
        reader.Read();
        return JsonWireString.Decode(ref reader);
    }
}
