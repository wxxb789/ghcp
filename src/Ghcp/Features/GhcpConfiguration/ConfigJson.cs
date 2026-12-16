using System.Text.Json;

namespace Ghcp.Features.GhcpConfiguration;

/// <summary>Strict JSON-type helpers mirroring the zod schemas of ghc-proxy's config.ts.</summary>
public static class ConfigJson
{
    private const double MaximumSafeInteger = 9_007_199_254_740_991d;

    public static string Text(JsonElement value, string what = "value")
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            throw new ConfigFieldException($"expected a string for {what}");
        }

        return value.GetString()!;
    }

    public static bool Bool(JsonElement value, string what = "value")
    {
        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw new ConfigFieldException($"expected a boolean for {what}");
        }

        return value.ValueKind == JsonValueKind.True;
    }

    public static int Number(JsonElement value, int minimum, int maximum, string what = "value")
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out double number))
        {
            throw new ConfigFieldException($"expected an integer for {what}");
        }

        if (!double.IsFinite(number) || Math.Floor(number) != number || Math.Abs(number) > MaximumSafeInteger)
        {
            throw new ConfigFieldException($"expected an integer for {what}");
        }

        double integer = Math.Truncate(number);
        if (integer < minimum || integer > maximum)
        {
            throw new ConfigFieldException(DescribeRange(minimum, maximum, what));
        }

        return (int)integer;
    }

    public static IReadOnlyList<string> TextArray(JsonElement value, int minimumLength = 0, string what = "value")
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            throw new ConfigFieldException($"expected an array for {what}");
        }

        var items = new List<string>();
        foreach (JsonElement item in value.EnumerateArray())
        {
            items.Add(Text(item, what));
        }

        if (items.Count < minimumLength)
        {
            throw new ConfigFieldException($"expected at least {minimumLength} entries for {what}");
        }

        return items;
    }

    public static IReadOnlyDictionary<string, string> TextRecord(JsonElement value, string what = "value")
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new ConfigFieldException($"expected an object for {what}");
        }

        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (JsonProperty property in value.EnumerateObject())
        {
            entries[property.Name] = Text(property.Value, what + "." + property.Name);
        }

        return entries;
    }

    public static JsonElement RequiredProperty(JsonElement value, string name, string what)
    {
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(name, out JsonElement property))
        {
            throw new ConfigFieldException($"expected {name} in {what}");
        }

        return property;
    }

    public static JsonElement OptionalProperty(JsonElement value, string name)
    {
        return value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out JsonElement property)
            ? property
            : default;
    }

    public static void EnsureObject(JsonElement value, string what)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new ConfigFieldException($"expected an object for {what}");
        }
    }

    private static string DescribeRange(int minimum, int maximum, string what)
    {
        if (minimum == 0 && maximum == 0)
        {
            return $"out of range for {what}";
        }

        return $"expected an integer between {minimum} and {maximum} for {what}";
    }
}
