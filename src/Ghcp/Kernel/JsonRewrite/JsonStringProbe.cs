using System.Buffers.Text;

namespace Ghcp.Kernel.JsonRewrite;

/// <summary>
/// Questions about the decoded text of a JSON string answered on its raw content (the bytes between the
/// quotes of an already validated token), so a large escaped string is never materialized to ask them.
/// </summary>
public static class JsonStringProbe
{
    /// <summary>True exactly when the decoded text starts with <paramref name="asciiPrefix"/>.</summary>
    public static bool StartsWith(ReadOnlySpan<byte> content, ReadOnlySpan<byte> asciiPrefix)
    {
        foreach (byte expected in asciiPrefix)
        {
            if (content.IsEmpty)
            {
                return false;
            }

            int unit = content[0];
            int length = 1;
            if (unit == '\\')
            {
                unit = ReadEscape(content, out length);
            }

            if (unit != expected)
            {
                return false;
            }

            content = content[length..];
        }

        return true;
    }

    /// <summary>True exactly when the decoded text equals <paramref name="ascii"/>.</summary>
    public static bool Matches(ReadOnlySpan<byte> content, ReadOnlySpan<byte> ascii)
    {
        foreach (byte expected in ascii)
        {
            if (content.IsEmpty)
            {
                return false;
            }

            int unit = content[0];
            int length = 1;
            if (unit == '\\')
            {
                unit = ReadEscape(content, out length);
            }

            if (unit != expected)
            {
                return false;
            }

            content = content[length..];
        }

        return content.IsEmpty;
    }

    /// <summary>True exactly when the decoded text contains the ASCII character <paramref name="ascii"/>.</summary>
    public static bool Contains(ReadOnlySpan<byte> content, byte ascii)
    {
        int at;
        while ((at = content.IndexOfAny(ascii, (byte)'\\')) >= 0)
        {
            if (content[at] == ascii)
            {
                return true;
            }

            int unit = ReadEscape(content[at..], out int length);
            if (unit == ascii)
            {
                return true;
            }

            content = content[(at + length)..];
        }

        return false;
    }

    /// <summary>
    /// Decodes <paramref name="content"/> into <paramref name="destination"/>, which needs no more bytes
    /// than the content, and returns the length. An unpaired surrogate keeps its three-byte generalized
    /// UTF-8 form, so equal output means equal UTF-16 text.
    /// </summary>
    public static int Unescape(ReadOnlySpan<byte> content, Span<byte> destination)
    {
        int written = 0;
        int at;
        while ((at = content.IndexOf((byte)'\\')) >= 0)
        {
            content[..at].CopyTo(destination[written..]);
            written += at;
            content = content[at..];
            int unit = ReadEscape(content, out int length);
            content = content[length..];
            if (unit is >= 0xD800 and <= 0xDBFF && content.Length >= 6 && content[0] == '\\')
            {
                int low = ReadEscape(content, out int lowLength);
                if (low is >= 0xDC00 and <= 0xDFFF)
                {
                    unit = char.ConvertToUtf32((char)unit, (char)low);
                    content = content[lowLength..];
                }
            }

            written += WriteScalar(unit, destination[written..]);
        }

        content.CopyTo(destination[written..]);
        return written + content.Length;
    }

    /// <summary>
    /// False only when the decoded text cannot contain <see cref="SubagentMarkerText.Prefix"/>: the prefix
    /// is not spelled literally and no <c>\uXXXX</c> escape spells one of its characters (no other JSON
    /// escape produces a letter or an underscore).
    /// </summary>
    public static bool MayContainMarker(ReadOnlySpan<byte> content)
    {
        ReadOnlySpan<byte> prefix = SubagentMarkerText.PrefixUtf8;
        if (content.IndexOf(prefix) >= 0)
        {
            return true;
        }

        int from = 0;
        int found;
        while ((found = content[from..].IndexOf("\\u"u8)) >= 0)
        {
            int at = from + found;

            // An odd run of backslashes before this one makes it the second half of an escaped backslash.
            int preceding = at - content[..at].LastIndexOfAnyExcept((byte)'\\') - 1;
            if (preceding % 2 == 0)
            {
                int unit = ReadEscape(content[at..], out int length);
                if (length == 6 && unit <= 0x7F && prefix.IndexOf((byte)unit) >= 0)
                {
                    return true;
                }
            }

            from = at + 2;
        }

        return false;
    }

    private static int WriteScalar(int value, Span<byte> destination)
    {
        if (value < 0x80)
        {
            destination[0] = (byte)value;
            return 1;
        }

        if (value < 0x800)
        {
            destination[0] = (byte)(0xC0 | (value >> 6));
            destination[1] = (byte)(0x80 | (value & 0x3F));
            return 2;
        }

        if (value < 0x10000)
        {
            destination[0] = (byte)(0xE0 | (value >> 12));
            destination[1] = (byte)(0x80 | ((value >> 6) & 0x3F));
            destination[2] = (byte)(0x80 | (value & 0x3F));
            return 3;
        }

        destination[0] = (byte)(0xF0 | (value >> 18));
        destination[1] = (byte)(0x80 | ((value >> 12) & 0x3F));
        destination[2] = (byte)(0x80 | ((value >> 6) & 0x3F));
        destination[3] = (byte)(0x80 | (value & 0x3F));
        return 4;
    }

    /// <summary>The UTF-16 code unit of the escape at the start of <paramref name="content"/>.</summary>
    private static int ReadEscape(ReadOnlySpan<byte> content, out int length)
    {
        if (content.Length >= 6
            && content[1] == 'u'
            && Utf8Parser.TryParse(content.Slice(2, 4), out ushort codeUnit, out int consumed, 'x')
            && consumed == 4)
        {
            length = 6;
            return codeUnit;
        }

        length = Math.Min(2, content.Length);
        return length < 2
            ? -1
            : content[1] switch
            {
                (byte)'b' => '\b',
                (byte)'f' => '\f',
                (byte)'n' => '\n',
                (byte)'r' => '\r',
                (byte)'t' => '\t',
                byte other => other,
            };
    }
}
