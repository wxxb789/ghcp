using System.Text.Json;

namespace Ghcp.Kernel.JsonText;

/// <summary>
/// Reads JSON text without letting a lone UTF-16 surrogate escape as `InvalidOperationException`:
/// System.Text.Json accepts the escape while parsing and refuses to transcode it on the first unescape
/// (`JsonElement.GetString`, `JsonProperty.Name`, `Utf8JsonReader.GetString`,
/// `Utf8JsonReader.ValueTextEquals`). Each owner maps a false result to its own controlled error, so a
/// hostile payload never reaches the process boundary.
/// </summary>
public static class JsonText
{
    /// <summary>False when the value is not a string or its text is not valid UTF-16.</summary>
    public static bool TryReadString(JsonElement value, out string text)
    {
        text = string.Empty;
        if (value.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        try
        {
            text = value.GetString()!;
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>False when the token is not a string or its text is not valid UTF-16.</summary>
    public static bool TryReadString(ref Utf8JsonReader reader, out string text)
    {
        text = string.Empty;
        if (reader.TokenType != JsonTokenType.String)
        {
            return false;
        }

        try
        {
            text = reader.GetString()!;
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>False when the unescaped name is not valid UTF-16.</summary>
    public static bool TryReadName(JsonProperty property, out string name)
    {
        name = string.Empty;
        try
        {
            name = property.Name;
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// False when the current property name cannot be compared with <paramref name="expected"/> because
    /// its unescaped text is not valid UTF-16. <paramref name="equals"/> is false unless returned true.
    /// </summary>
    public static bool TryNameEquals(ref Utf8JsonReader reader, string expected, out bool equals)
    {
        equals = false;
        try
        {
            equals = reader.ValueTextEquals(expected);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }
}
