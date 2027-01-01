using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Ghcp.Kernel.JsonRewrite;

internal static class JsonWireString
{
    public static string Decode(ref Utf8JsonReader reader)
    {
        try
        {
            return reader.GetString()!;
        }
        catch (InvalidOperationException) when (reader.ValueIsEscaped)
        {
            // The reader has already validated the escape syntax. Preserve UTF-16 code units as
            // JavaScript does, including escaped surrogates that do not form a pair.
            string escaped = Encoding.UTF8.GetString(reader.ValueSpan);
            var decoded = new StringBuilder(escaped.Length);
            for (int index = 0; index < escaped.Length; index++)
            {
                char current = escaped[index];
                if (current == '\\')
                {
                    current = escaped[++index] switch
                    {
                        'u' => (char)ushort.Parse(escaped.AsSpan(index + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                        'b' => '\b',
                        'f' => '\f',
                        'n' => '\n',
                        'r' => '\r',
                        't' => '\t',
                        _ => escaped[index],
                    };
                    if (escaped[index] == 'u')
                    {
                        index += 4;
                    }
                }

                decoded.Append(current);
            }

            return decoded.ToString();
        }
    }

    /// <summary>
    /// <see cref="Decode(ref Utf8JsonReader)"/> into a caller-owned buffer of at least
    /// <c>ValueSpan.Length</c> characters; returns the number written.
    /// </summary>
    public static int Decode(ref Utf8JsonReader reader, Span<char> destination)
    {
        try
        {
            return reader.CopyString(destination);
        }
        catch (InvalidOperationException) when (reader.ValueIsEscaped)
        {
            string decoded = Decode(ref reader);
            decoded.CopyTo(destination);
            return decoded.Length;
        }
    }

    public static string DecodeElement(JsonElement element)
    {
        try
        {
            return element.GetString()!;
        }
        catch (InvalidOperationException)
        {
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(element.GetRawText()));
            reader.Read();
            return Decode(ref reader);
        }
    }

    public static byte[] Encode(string value)
    {
        var buffer = new ArrayBufferWriter<byte>(Math.Max(16, value.Length + 2));
        Encode(value, buffer);
        return buffer.WrittenSpan.ToArray();
    }

    public static void Encode(ReadOnlySpan<char> value, IBufferWriter<byte> buffer)
    {
        int unpaired = FindUnpairedSurrogate(value);
        if (unpaired < 0)
        {
            using var writer = new Utf8JsonWriter(buffer);
            writer.WriteStringValue(value);
            writer.Flush();
            return;
        }

        buffer.Write("\""u8);
        ReadOnlySpan<char> remaining = value;
        Span<byte> escape = stackalloc byte[6];
        "\\u"u8.CopyTo(escape);
        while (unpaired >= 0)
        {
            buffer.Write(JsonEncodedText.Encode(remaining[..unpaired]).EncodedUtf8Bytes);
            int codeUnit = remaining[unpaired];
            for (int digit = 5; digit >= 2; digit--)
            {
                escape[digit] = "0123456789abcdef"u8[codeUnit & 0xF];
                codeUnit >>= 4;
            }

            buffer.Write(escape);
            remaining = remaining[(unpaired + 1)..];
            unpaired = FindUnpairedSurrogate(remaining);
        }

        buffer.Write(JsonEncodedText.Encode(remaining).EncodedUtf8Bytes);
        buffer.Write("\""u8);
    }

    public static int FindUnpairedSurrogate(ReadOnlySpan<char> value)
    {
        for (int index = 0; index < value.Length; index++)
        {
            if (!char.IsSurrogate(value[index]))
            {
                continue;
            }

            if (index + 1 == value.Length || !char.IsSurrogatePair(value[index], value[index + 1]))
            {
                return index;
            }

            index++;
        }

        return -1;
    }

    public static string? EscapeUnpairedSurrogates(ReadOnlySpan<char> json)
    {
        var escaped = new StringBuilder(json.Length);
        int start = 0;
        int index;
        while ((index = FindUnpairedSurrogate(json[start..])) >= 0)
        {
            index += start;
            int backslash = index;
            while (backslash > 0 && json[backslash - 1] == '\\')
            {
                backslash--;
            }

            if ((index - backslash) % 2 != 0)
            {
                // A backslash followed by a literal code unit is invalid JSON escape syntax.
                return null;
            }

            escaped.Append(json[start..index]);
            escaped.Append("\\u").Append(((int)json[index]).ToString("x4", CultureInfo.InvariantCulture));
            start = index + 1;
        }

        return escaped.Append(json[start..]).ToString();
    }
}
