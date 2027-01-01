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
