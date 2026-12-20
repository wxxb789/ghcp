using System.Buffers.Text;
using System.Diagnostics;
using System.Text;

namespace Ghcp.Kernel.JsJson;

/// <summary>ECMAScript Number::toString for the default (decimal) radix.</summary>
public static class JsNumberText
{
    internal const int MaximumLength = 32;

    public static string Format(double value)
    {
        if (!double.IsFinite(value))
        {
            return double.IsNaN(value) ? "NaN" : value < 0 ? "-Infinity" : "Infinity";
        }

        Span<byte> text = stackalloc byte[MaximumLength];
        return Encoding.UTF8.GetString(text[..WriteFinite(value, text)]);
    }

    internal static int WriteFinite(double value, Span<byte> destination)
    {
        if (value == 0)
        {
            destination[0] = (byte)'0';
            return 1;
        }

        int sign = 0;
        if (value < 0)
        {
            destination[0] = (byte)'-';
            value = -value;
            sign = 1;
        }

        // General format with no precision produces closest shortest-round-trip digits, ties to even.
        // ECMAScript chooses different cutoffs and exponent spelling for those same digits.
        Span<byte> shortest = stackalloc byte[MaximumLength];
        bool formatted = Utf8Formatter.TryFormat(value, shortest, out int length);
        Debug.Assert(formatted);
        ReadOnlySpan<byte> text = shortest[..length];
        int exponent = 0;
        int separator = text.IndexOf((byte)'E');
        if (separator >= 0)
        {
            bool parsed = Utf8Parser.TryParse(text[(separator + 1)..], out exponent, out _);
            Debug.Assert(parsed);
            text = text[..separator];
        }

        int point = text.IndexOf((byte)'.');
        if (point < 0)
        {
            point = text.Length;
        }
        else
        {
            text[(point + 1)..].CopyTo(shortest[point..]);
            text = shortest[..(text.Length - 1)];
        }

        int leading = 0;
        while (text[leading] == (byte)'0')
        {
            leading++;
        }

        ReadOnlySpan<byte> digits = text[leading..].TrimEnd((byte)'0');
        point += exponent - leading;
        return sign + WriteDigits(digits, point, destination[sign..]);
    }

    private static int WriteDigits(ReadOnlySpan<byte> digits, int point, Span<byte> destination)
    {
        if (point is > 0 and <= 21)
        {
            if (point >= digits.Length)
            {
                digits.CopyTo(destination);
                destination[digits.Length..point].Fill((byte)'0');
                return point;
            }

            digits[..point].CopyTo(destination);
            destination[point] = (byte)'.';
            digits[point..].CopyTo(destination[(point + 1)..]);
            return digits.Length + 1;
        }

        if (point is <= 0 and > -6)
        {
            "0."u8.CopyTo(destination);
            int offset = 2 - point;
            destination[2..offset].Fill((byte)'0');
            digits.CopyTo(destination[offset..]);
            return offset + digits.Length;
        }

        destination[0] = digits[0];
        int position = 1;
        if (digits.Length > 1)
        {
            destination[position++] = (byte)'.';
            digits[1..].CopyTo(destination[position..]);
            position += digits.Length - 1;
        }

        int exponent = point - 1;
        destination[position++] = (byte)'e';
        destination[position++] = exponent < 0 ? (byte)'-' : (byte)'+';
        bool formatted = Utf8Formatter.TryFormat(Math.Abs(exponent), destination[position..], out int count);
        Debug.Assert(formatted);
        return position + count;
    }
}
