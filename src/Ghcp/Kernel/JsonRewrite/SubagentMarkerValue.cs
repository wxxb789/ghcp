using System.Globalization;
using System.Text.Json;

namespace Ghcp.Kernel.JsonRewrite;

/// <summary>
/// A marker property value with JavaScript's `??` and truthiness rules: present-but-falsy values are
/// chosen by `??` and then suppress the header.
/// </summary>
public readonly record struct SubagentMarkerValue(bool IsPresent, bool IsTruthy, string? Text)
{
    public static SubagentMarkerValue Absent { get; } = new(false, false, null);

    public static SubagentMarkerValue FromProperty(JsonElement marker, string name)
    {
        if (marker.ValueKind != JsonValueKind.Object || !marker.TryGetProperty(name, out JsonElement value))
        {
            return Absent;
        }

        return FromElement(value);
    }

    public static SubagentMarkerValue FromElement(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return Absent;
            case JsonValueKind.String:
                {
                    string text = JsonWireString.DecodeElement(value);
                    return new SubagentMarkerValue(true, text.Length > 0, text);
                }

            case JsonValueKind.Number:
                {
                    double number = value.TryGetDouble(out double parsed) ? parsed : double.NaN;
                    return new SubagentMarkerValue(true, number != 0 && !double.IsNaN(number), JsNumber(number));
                }

            case JsonValueKind.True:
                return new SubagentMarkerValue(true, true, "true");
            case JsonValueKind.False:
                return new SubagentMarkerValue(true, false, "false");
            case JsonValueKind.Array:
                return new SubagentMarkerValue(true, true, JsArrayString(value));
            default:
                return new SubagentMarkerValue(true, true, "[object Object]");
        }
    }

    private static string JsArrayString(JsonElement array)
    {
        var parts = new List<string>();
        foreach (JsonElement element in array.EnumerateArray())
        {
            parts.Add(element.ValueKind switch
            {
                JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
                JsonValueKind.String => JsonWireString.DecodeElement(element),
                JsonValueKind.Number => JsNumber(element.TryGetDouble(out double parsed) ? parsed : double.NaN),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                JsonValueKind.Array => JsArrayString(element),
                _ => "[object Object]",
            });
        }

        return string.Join(',', parts);
    }

    public static string JsNumber(double number)
    {
        if (double.IsNaN(number))
        {
            return "NaN";
        }

        if (double.IsPositiveInfinity(number))
        {
            return "Infinity";
        }

        if (double.IsNegativeInfinity(number))
        {
            return "-Infinity";
        }

        if (number == 0)
        {
            return "0";
        }

        if (number == Math.Truncate(number) && Math.Abs(number) < 1e21)
        {
            return number.ToString("0", CultureInfo.InvariantCulture);
        }

        return number.ToString("R", CultureInfo.InvariantCulture).ToLowerInvariant();
    }
}
