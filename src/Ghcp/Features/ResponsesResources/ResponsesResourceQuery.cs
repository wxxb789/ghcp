using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Unicode;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.ResponsesResources;

/// <summary>
/// The ghc-proxy resource query contract (resource-handler.ts:93-191): include splitting/trimming,
/// JS Number parsing, validation messages/params/codes, and the URLSearchParams output order.
/// </summary>
public sealed class ResponsesResourceQuery
{
    public string? RawQuery { get; private init; }

    public IReadOnlyList<string> Include { get; private init; } = [];

    public double? StartingAfter { get; private init; }

    public bool? IncludeObfuscation { get; private init; }

    public bool? Stream { get; private init; }

    public string? After { get; private init; }

    public double? Limit { get; private init; }

    public string? Order { get; private init; }

    public ProxyError? Error { get; private init; }

    public static ResponsesResourceQuery ParseRetrieve(string? rawQuery)
    {
        List<KeyValuePair<string, string>> pairs = ParsePairs(rawQuery);
        IReadOnlyList<string> include = ParseInclude(pairs);

        double? startingAfter = null;
        bool? includeObfuscation = null;
        bool? stream = null;
        string? startingRaw = GetFirst(pairs, "starting_after");
        if (startingRaw is not null)
        {
            if (!TryParseJsNumber(startingRaw, out double parsed)
                || !double.IsFinite(parsed)
                || parsed != Math.Truncate(parsed)
                || parsed < 0)
            {
                return new ResponsesResourceQuery
                {
                    Error = Invalid(
                        "Query parameter starting_after must be a non-negative integer.",
                        "starting_after"),
                };
            }

            startingAfter = parsed;
        }

        string? obfuscationRaw = GetFirst(pairs, "include_obfuscation");
        if (obfuscationRaw is not null)
        {
            bool? parsed = ParseBoolean(obfuscationRaw);
            if (parsed is null)
            {
                return new ResponsesResourceQuery
                {
                    Error = Invalid(
                        "Query parameter include_obfuscation must be true or false.",
                        "include_obfuscation"),
                };
            }

            includeObfuscation = parsed;
        }

        string? streamRaw = GetFirst(pairs, "stream");
        if (streamRaw is not null)
        {
            bool? parsed = ParseBoolean(streamRaw);
            if (parsed is null)
            {
                return new ResponsesResourceQuery
                {
                    Error = Invalid(
                        "Query parameter stream must be true or false.",
                        "stream"),
                };
            }

            if (parsed.Value)
            {
                return new ResponsesResourceQuery
                {
                    Error = Invalid(
                        "Streaming retrieval is not supported for GET /responses/{response_id}. Use POST /responses with stream=true instead.",
                        "stream",
                        "unsupported_streaming_retrieve"),
                };
            }

            stream = parsed;
        }

        return new ResponsesResourceQuery
        {
            RawQuery = rawQuery,
            Include = include,
            StartingAfter = startingAfter,
            IncludeObfuscation = includeObfuscation,
            Stream = stream,
        };
    }

    public static ResponsesResourceQuery ParseInputItems(string? rawQuery)
    {
        List<KeyValuePair<string, string>> pairs = ParsePairs(rawQuery);
        IReadOnlyList<string> include = ParseInclude(pairs);
        string? after = GetFirst(pairs, "after");

        double? limit = null;
        string? limitRaw = GetFirst(pairs, "limit");
        if (limitRaw is not null)
        {
            if (!TryParseJsNumber(limitRaw, out double parsed)
                || !double.IsFinite(parsed)
                || parsed != Math.Truncate(parsed)
                || parsed < 1
                || parsed > 100)
            {
                return new ResponsesResourceQuery
                {
                    Error = Invalid(
                        "Query parameter limit must be an integer between 1 and 100.",
                        "limit"),
                };
            }

            limit = parsed;
        }

        string? order = null;
        string? orderRaw = GetFirst(pairs, "order");
        if (orderRaw is not null)
        {
            if (orderRaw != "asc" && orderRaw != "desc")
            {
                return new ResponsesResourceQuery
                {
                    Error = Invalid(
                        "Query parameter order must be \"asc\" or \"desc\".",
                        "order"),
                };
            }

            order = orderRaw;
        }

        return new ResponsesResourceQuery
        {
            RawQuery = rawQuery,
            Include = include,
            After = after,
            Limit = limit,
            Order = order,
        };
    }

    public string ToRetrieveQueryString()
    {
        var parts = new List<string>();
        foreach (string include in Include)
        {
            parts.Add("include=" + FormEncode(include));
        }

        if (StartingAfter is { } startingAfter)
        {
            parts.Add("starting_after=" + FormEncode(FormatJsNumber(startingAfter)));
        }

        if (IncludeObfuscation is { } includeObfuscation)
        {
            parts.Add("include_obfuscation=" + (includeObfuscation ? "true" : "false"));
        }

        if (Stream is { } stream)
        {
            parts.Add("stream=" + (stream ? "true" : "false"));
        }

        return string.Join('&', parts);
    }

    public string ToInputItemsQueryString()
    {
        var parts = new List<string>();
        foreach (string include in Include)
        {
            parts.Add("include=" + FormEncode(include));
        }

        if (After is not null)
        {
            parts.Add("after=" + FormEncode(After));
        }

        if (Limit is { } limit)
        {
            parts.Add("limit=" + FormEncode(FormatJsNumber(limit)));
        }

        if (Order is not null)
        {
            parts.Add("order=" + FormEncode(Order));
        }

        return string.Join('&', parts);
    }

    /// <summary>JS encodeURIComponent.</summary>
    public static string EncodeComponent(string value)
    {
        var builder = new StringBuilder(value.Length + 16);
        foreach (byte b in Encoding.UTF8.GetBytes(value))
        {
            if (IsUnreservedComponentByte(b))
            {
                builder.Append((char)b);
            }
            else
            {
                builder.Append('%');
                builder.Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        return builder.ToString();
    }

    /// <summary>JS URLSearchParams.toString value encoding (space as +, only * - . _ alnum unescaped).</summary>
    public static string FormEncode(string value)
    {
        var builder = new StringBuilder(value.Length + 16);
        foreach (byte b in Encoding.UTF8.GetBytes(value))
        {
            if (IsUnreservedFormByte(b))
            {
                builder.Append((char)b);
            }
            else if (b == (byte)' ')
            {
                builder.Append('+');
            }
            else
            {
                builder.Append('%');
                builder.Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        return builder.ToString();
    }

    /// <summary>Percent-decodes a query value or path segment once (JS decodeURIComponent / URLSearchParams rules).</summary>
    public static string DecodeComponent(string value, bool plusAsSpace)
    {
        if (value.IndexOf('%') < 0 && (!plusAsSpace || value.IndexOf('+') < 0))
        {
            return value;
        }

        var bytes = new List<byte>(value.Length);
        for (int index = 0; index < value.Length; index++)
        {
            char current = value[index];
            if (current == '+' && plusAsSpace)
            {
                bytes.Add((byte)' ');
                continue;
            }

            if (current == '%' && index + 2 < value.Length
                && TryHex(value[index + 1], out int high)
                && TryHex(value[index + 2], out int low))
            {
                bytes.Add((byte)((high << 4) | low));
                index += 2;
                continue;
            }

            if (current < 0x80)
            {
                bytes.Add((byte)current);
            }
            else
            {
                int length = char.IsHighSurrogate(current) && index + 1 < value.Length
                    ? 2
                    : 1;
                byte[] encoded = Encoding.UTF8.GetBytes(value.Substring(index, length));
                bytes.AddRange(encoded);
                index += length - 1;
            }
        }

        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    /// <summary>
    /// Strict percent and UTF-8 decode for a raw path segment (Elysia / JS decodeURIComponent rules).
    /// Returns null for malformed percent escapes or invalid UTF-8, which ghc-proxy surfaces as a
    /// missing route param.
    /// </summary>
    public static string? DecodePathSegment(string value)
    {
        var bytes = new List<byte>(value.Length);
        for (int index = 0; index < value.Length; index++)
        {
            char current = value[index];
            if (current == '%')
            {
                if (index + 2 >= value.Length
                    || !TryHex(value[index + 1], out int high)
                    || !TryHex(value[index + 2], out int low))
                {
                    return null;
                }

                bytes.Add((byte)((high << 4) | low));
                index += 2;
                continue;
            }

            if (current < 0x80)
            {
                bytes.Add((byte)current);
                continue;
            }

            if (char.IsHighSurrogate(current))
            {
                if (index + 1 >= value.Length || !char.IsLowSurrogate(value[index + 1]))
                {
                    return null;
                }

                bytes.AddRange(Encoding.UTF8.GetBytes(value.Substring(index, 2)));
                index++;
                continue;
            }

            if (char.IsLowSurrogate(current))
            {
                return null;
            }

            bytes.AddRange(Encoding.UTF8.GetBytes(value.Substring(index, 1)));
        }

        byte[] decoded = bytes.ToArray();
        return Utf8.IsValid(decoded) ? Encoding.UTF8.GetString(decoded) : null;
    }

    private static bool IsUnreservedComponentByte(byte b) =>
        b is >= (byte)'A' and <= (byte)'Z'
        or >= (byte)'a' and <= (byte)'z'
        or >= (byte)'0' and <= (byte)'9'
        or (byte)'-' or (byte)'_' or (byte)'.' or (byte)'!' or (byte)'~' or (byte)'*' or (byte)'\'' or (byte)'(' or (byte)')';

    private static bool IsUnreservedFormByte(byte b) =>
        b is >= (byte)'A' and <= (byte)'Z'
        or >= (byte)'a' and <= (byte)'z'
        or >= (byte)'0' and <= (byte)'9'
        or (byte)'-' or (byte)'_' or (byte)'.' or (byte)'*';

    private static bool TryHex(char value, out int digit)
    {
        if (value is >= '0' and <= '9')
        {
            digit = value - '0';
            return true;
        }

        if (value is >= 'a' and <= 'f')
        {
            digit = value - 'a' + 10;
            return true;
        }

        if (value is >= 'A' and <= 'F')
        {
            digit = value - 'A' + 10;
            return true;
        }

        digit = 0;
        return false;
    }

    private static List<KeyValuePair<string, string>> ParsePairs(string? rawQuery)
    {
        var pairs = new List<KeyValuePair<string, string>>();
        if (string.IsNullOrEmpty(rawQuery))
        {
            return pairs;
        }

        string query = rawQuery[0] == '?' ? rawQuery[1..] : rawQuery;
        foreach (string piece in query.Split('&'))
        {
            if (piece.Length == 0)
            {
                continue;
            }

            int equals = piece.IndexOf('=');
            string name = equals >= 0 ? piece[..equals] : piece;
            string value = equals >= 0 ? piece[(equals + 1)..] : string.Empty;
            pairs.Add(new KeyValuePair<string, string>(
                DecodeComponent(name, plusAsSpace: true),
                DecodeComponent(value, plusAsSpace: true)));
        }

        return pairs;
    }

    private static string? GetFirst(List<KeyValuePair<string, string>> pairs, string name)
    {
        foreach (KeyValuePair<string, string> pair in pairs)
        {
            if (string.Equals(pair.Key, name, StringComparison.Ordinal))
            {
                return pair.Value;
            }
        }

        return null;
    }

    private static List<string> ParseInclude(List<KeyValuePair<string, string>> pairs)
    {
        var include = new List<string>();
        foreach (KeyValuePair<string, string> pair in pairs)
        {
            if (!string.Equals(pair.Key, "include", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (string part in pair.Value.Split(','))
            {
                string trimmed = SubagentMarkerText.TrimEndJs(SubagentMarkerText.TrimStartJs(part));
                if (trimmed.Length > 0)
                {
                    include.Add(trimmed);
                }
            }
        }

        return include;
    }

    private static bool? ParseBoolean(string value) =>
        value switch
        {
            "true" => true,
            "false" => false,
            _ => null,
        };

    private static ProxyError Invalid(string message, string param, string? code = null) =>
        new(ProxyErrorKind.InvalidRequest, 400, message, Param: param, Code: code);

    private static bool TryParseJsNumber(string raw, out double value)
    {
        string trimmed = SubagentMarkerText.TrimEndJs(SubagentMarkerText.TrimStartJs(raw));
        if (trimmed.Contains('\0'))
        {
            value = 0;
            return false;
        }

        if (trimmed.Length == 0)
        {
            value = 0;
            return true;
        }

        if (trimmed.Equals("Infinity", StringComparison.Ordinal)
            || trimmed.Equals("+Infinity", StringComparison.Ordinal))
        {
            value = double.PositiveInfinity;
            return true;
        }

        if (trimmed.Equals("-Infinity", StringComparison.Ordinal))
        {
            value = double.NegativeInfinity;
            return true;
        }

        if (trimmed.Length > 2 && trimmed[0] == '0' && trimmed[1] is 'x' or 'X')
        {
            return TryParseRadix(trimmed[2..], 16, out value);
        }

        if (trimmed.Length > 2 && trimmed[0] == '0' && trimmed[1] is 'b' or 'B')
        {
            return TryParseRadix(trimmed[2..], 2, out value);
        }

        if (trimmed.Length > 2 && trimmed[0] == '0' && trimmed[1] is 'o' or 'O')
        {
            return TryParseRadix(trimmed[2..], 8, out value);
        }

        return double.TryParse(
            trimmed,
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
            CultureInfo.InvariantCulture,
            out value)
            && !double.IsNaN(value);
    }

    private static bool TryParseRadix(string digits, int radix, out double value)
    {
        value = 0;
        if (digits.Length == 0)
        {
            return false;
        }

        int start = 0;
        while (start < digits.Length && digits[start] == '0')
        {
            start++;
        }

        if (start == digits.Length)
        {
            return true;
        }

        for (int index = start; index < digits.Length; index++)
        {
            if (DigitValue(digits[index], radix) < 0)
            {
                return false;
            }
        }

        int significant = digits.Length - start;
        int bitsPerDigit = radix == 2 ? 1 : radix == 8 ? 3 : 4;
        if ((long)(significant - 1) * bitsPerDigit >= 1024)
        {
            value = double.PositiveInfinity;
            return true;
        }

        BigInteger result = BigInteger.Zero;
        for (int index = start; index < digits.Length; index++)
        {
            result = (result * radix) + DigitValue(digits[index], radix);
        }

        value = (double)result;
        return true;
    }

    private static int DigitValue(char c, int radix)
    {
        int digit;
        if (c is >= '0' and <= '9')
        {
            digit = c - '0';
        }
        else if (c is >= 'a' and <= 'f')
        {
            digit = c - 'a' + 10;
        }
        else if (c is >= 'A' and <= 'F')
        {
            digit = c - 'A' + 10;
        }
        else
        {
            return -1;
        }

        return digit < radix ? digit : -1;
    }

    internal static string FormatJsNumber(double value)
    {
        if (value == 0)
        {
            return "0";
        }

        string sign = value < 0 ? "-" : string.Empty;
        string roundTrip = Math.Abs(value).ToString("R", CultureInfo.InvariantCulture);
        int exponentIndex = roundTrip.IndexOfAny(['E', 'e']);
        int exponent = 0;
        string mantissa = roundTrip;
        if (exponentIndex >= 0)
        {
            exponent = int.Parse(roundTrip[(exponentIndex + 1)..], CultureInfo.InvariantCulture);
            mantissa = roundTrip[..exponentIndex];
        }

        int dot = mantissa.IndexOf('.');
        string integerPart = dot >= 0 ? mantissa[..dot] : mantissa;
        string fractionPart = dot >= 0 ? mantissa[(dot + 1)..] : string.Empty;
        string digits = integerPart + fractionPart;
        int decimalPosition = integerPart.Length + exponent;
        int leadingZeros = 0;
        while (leadingZeros < digits.Length && digits[leadingZeros] == '0')
        {
            leadingZeros++;
        }

        digits = digits[leadingZeros..].TrimEnd('0');
        int n = decimalPosition - leadingZeros;
        int k = digits.Length;
        if (k <= n && n <= 21)
        {
            return sign + digits.PadRight(n, '0');
        }

        if (0 < n && n <= 21)
        {
            return sign + digits[..n] + "." + digits[n..];
        }

        if (-6 < n && n <= 0)
        {
            return sign + "0." + new string('0', -n) + digits;
        }

        int magnitude = n - 1;
        string mantissaText = k == 1 ? digits : digits[..1] + "." + digits[1..];
        return sign + mantissaText + "e" + (magnitude >= 0 ? "+" : "-")
            + Math.Abs(magnitude).ToString(CultureInfo.InvariantCulture);
    }
}
