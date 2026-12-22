using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Ghcp.Kernel.JsJson;

internal static class JsJsonString
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static string Decode(ref Utf8JsonReader reader)
    {
        try
        {
            return reader.GetString()!;
        }
        catch (InvalidOperationException exception)
        {
            if (!reader.ValueIsEscaped)
            {
                throw new JsonException("Invalid UTF-8 in JSON string.", exception);
            }

            try
            {
                // Escape syntax was parsed by the reader. Decode escapes as UTF-16 code units,
                // including a high or low surrogate without its counterpart, as JSON.parse does.
                return DecodeEscapes(StrictUtf8.GetString(reader.ValueSpan));
            }
            catch (DecoderFallbackException invalidUtf8)
            {
                throw new JsonException("Invalid UTF-8 in JSON string.", invalidUtf8);
            }
        }
    }

    internal static int FindUnpairedSurrogate(ReadOnlySpan<char> value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            if (char.IsSurrogate(value[i]))
            {
                if (i + 1 == value.Length || !char.IsSurrogatePair(value[i], value[i + 1]))
                {
                    return i;
                }

                i++;
            }
        }

        return -1;
    }

    internal static byte[] EncodeJsonInput(string json)
    {
        int index = FindUnpairedSurrogate(json);
        if (index < 0)
        {
            return Encoding.UTF8.GetBytes(json);
        }

        // JS JSON text can itself contain an unpaired UTF-16 unit inside a string token.
        // Make it representable in UTF-8 without changing its meaning or making invalid JSON valid.
        var buffer = new StringBuilder(json.Length);
        Span<char> escape = stackalloc char[4];
        int start = 0;
        do
        {
            int before = index;
            while (before > start && json[before - 1] == '\\')
            {
                before--;
            }

            if ((index - before) % 2 != 0)
            {
                throw new JsonException("A backslash must be followed by a JSON escape character.");
            }

            buffer.Append(json.AsSpan(start, index - start));
            buffer.Append("\\u");
            ((ushort)json[index]).TryFormat(escape, out _, "x4", CultureInfo.InvariantCulture);
            buffer.Append(escape);
            start = index + 1;
            int next = FindUnpairedSurrogate(json.AsSpan(start));
            index = next < 0 ? -1 : start + next;
        }
        while (index >= 0);

        buffer.Append(json.AsSpan(start));
        return Encoding.UTF8.GetBytes(buffer.ToString());
    }

    internal static int QuotedLength(ReadOnlySpan<char> value)
    {
        int length = 2;
        int index;
        while ((index = FindEscape(value, out byte escape)) >= 0)
        {
            length = checked(length + Encoding.UTF8.GetByteCount(value[..index]) + (escape == (byte)'u' ? 6 : 2));
            value = value[(index + 1)..];
        }

        return checked(length + Encoding.UTF8.GetByteCount(value));
    }

    internal static void WriteQuoted(ReadOnlySpan<char> value, Span<byte> destination)
    {
        destination[0] = (byte)'"';
        int written = 1;
        int index;
        while ((index = FindEscape(value, out byte escape)) >= 0)
        {
            written += Encoding.UTF8.GetBytes(value[..index], destination[written..]);
            destination[written++] = (byte)'\\';
            destination[written++] = escape;
            if (escape == (byte)'u')
            {
                int code = value[index];
                ReadOnlySpan<byte> hex = "0123456789abcdef"u8;
                destination[written++] = hex[code >> 12];
                destination[written++] = hex[(code >> 8) & 15];
                destination[written++] = hex[(code >> 4) & 15];
                destination[written++] = hex[code & 15];
            }

            value = value[(index + 1)..];
        }

        written += Encoding.UTF8.GetBytes(value, destination[written..]);
        destination[written] = (byte)'"';
    }

    private static int FindEscape(ReadOnlySpan<char> value, out byte escape)
    {
        for (int i = 0; i < value.Length; i++)
        {
            char current = value[i];
            if (char.IsSurrogate(current))
            {
                if (i + 1 < value.Length && char.IsSurrogatePair(current, value[i + 1]))
                {
                    i++;
                    continue;
                }

                escape = (byte)'u';
                return i;
            }

            if (current < ' ' || current is '"' or '\\')
            {
                escape = current switch
                {
                    '"' or '\\' => (byte)current,
                    '\b' => (byte)'b',
                    '\t' => (byte)'t',
                    '\n' => (byte)'n',
                    '\f' => (byte)'f',
                    '\r' => (byte)'r',
                    _ => (byte)'u',
                };
                return i;
            }
        }

        escape = 0;
        return -1;
    }

    private static string DecodeEscapes(string escaped)
    {
        var decoded = new StringBuilder(escaped.Length);
        for (int i = 0; i < escaped.Length; i++)
        {
            char current = escaped[i];
            if (current == '\\')
            {
                current = escaped[++i] switch
                {
                    'u' => (char)ushort.Parse(escaped.AsSpan(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                    'b' => '\b',
                    't' => '\t',
                    'n' => '\n',
                    'f' => '\f',
                    'r' => '\r',
                    _ => escaped[i],
                };
                if (escaped[i] == 'u')
                {
                    i += 4;
                }
            }

            decoded.Append(current);
        }

        return decoded.ToString();
    }
}
