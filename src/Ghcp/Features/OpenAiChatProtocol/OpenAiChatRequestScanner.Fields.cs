using System.Text.Json;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.OpenAiChatProtocol;

internal static partial class OpenAiChatRequestScanner
{
    private static void ValidateNullableNumber(
        ref RequestFactsScanner scanner,
        ref Utf8JsonReader reader,
        double minimum,
        double maximum,
        ref bool valid)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Null:
                return;
            case JsonTokenType.Number:
                if (!reader.TryGetDouble(out double value) || !double.IsFinite(value) || value < minimum || value > maximum)
                {
                    valid = false;
                }

                return;
            default:
                valid = false;
                scanner.SkipValue(ref reader);
                return;
        }
    }

    private static void ValidateNullableInteger(
        ref RequestFactsScanner scanner,
        ref Utf8JsonReader reader,
        bool positive,
        int? minimum,
        ref bool valid,
        out double parsed)
    {
        parsed = 0;
        switch (reader.TokenType)
        {
            case JsonTokenType.Null:
                return;
            case JsonTokenType.Number:
                if (!reader.TryGetDouble(out parsed) || !double.IsFinite(parsed)
                    || parsed != Math.Truncate(parsed)
                    || parsed > MaximumSafeInteger
                    || parsed < -MaximumSafeInteger
                    || (positive ? parsed <= 0 : minimum is { } min && parsed < min))
                {
                    valid = false;
                }

                return;
            default:
                valid = false;
                scanner.SkipValue(ref reader);
                return;
        }
    }

    private static void ValidateNullableBoolean(
        ref RequestFactsScanner scanner,
        ref Utf8JsonReader reader,
        ref bool valid)
    {
        if (reader.TokenType is JsonTokenType.Null or JsonTokenType.True or JsonTokenType.False)
        {
            return;
        }

        valid = false;
        scanner.SkipValue(ref reader);
    }

    private static void ValidateNullableString(
        ref RequestFactsScanner scanner,
        ref Utf8JsonReader reader,
        ref bool valid)
    {
        if (reader.TokenType is JsonTokenType.Null or JsonTokenType.String)
        {
            return;
        }

        valid = false;
        scanner.SkipValue(ref reader);
    }

    private static void ValidateStop(
        ref RequestFactsScanner scanner,
        ref Utf8JsonReader reader,
        ref bool valid)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Null:
            case JsonTokenType.String:
                return;
            case JsonTokenType.StartArray:
                while (reader.Read())
                {
                    if (reader.TokenType == JsonTokenType.EndArray)
                    {
                        return;
                    }

                    if (reader.TokenType != JsonTokenType.String)
                    {
                        valid = false;
                        scanner.SkipValue(ref reader);
                    }
                }

                throw new JsonException("truncated stop array");
            default:
                valid = false;
                scanner.SkipValue(ref reader);
                return;
        }
    }

    private static void ValidateLogitBias(
        ref RequestFactsScanner scanner,
        ref Utf8JsonReader reader,
        ref bool valid)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return;
        }

        if (reader.TokenType != JsonTokenType.StartObject)
        {
            valid = false;
            scanner.SkipValue(ref reader);
            return;
        }

        int mark = scanner.Mark();
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                scanner.Restore(mark);
                return;
            }

            bool digits = PropertyNameIsDigits(ref reader);
            scanner.ClaimPropertyName(mark, ref reader);
            if (!digits)
            {
                valid = false;
            }

            ReadNext(ref reader);
            if (reader.TokenType == JsonTokenType.Number)
            {
                if (!reader.TryGetDouble(out double value) || !double.IsFinite(value) || value < -100 || value > 100)
                {
                    valid = false;
                }
            }
            else
            {
                valid = false;
                scanner.SkipValue(ref reader);
            }
        }

        throw new JsonException("truncated logit_bias");
    }

    private static bool PropertyNameIsDigits(ref Utf8JsonReader reader)
    {
        ReadOnlySpan<byte> raw = reader.ValueSpan;
        if (raw.IndexOf((byte)'\\') >= 0)
        {
            string text = JsonWireString.Decode(ref reader);
            if (text.Length == 0)
            {
                return false;
            }

            foreach (char character in text)
            {
                if (character is < '0' or > '9')
                {
                    return false;
                }
            }

            return true;
        }

        if (raw.IsEmpty)
        {
            return false;
        }

        foreach (byte value in raw)
        {
            if (value is < (byte)'0' or > (byte)'9')
            {
                return false;
            }
        }

        return true;
    }

    private static void ValidateResponseFormat(
        ref RequestFactsScanner scanner,
        ref Utf8JsonReader reader,
        ref ScanState state)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return;
        }

        if (reader.TokenType != JsonTokenType.StartObject)
        {
            state.SchemaValid = false;
            scanner.SkipValue(ref reader);
            return;
        }

        bool hasType = false;
        bool validType = false;
        bool isJsonSchema = false;
        bool hasJsonSchemaField = false;
        bool jsonSchemaValid = false;
        int mark = scanner.Mark();
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                scanner.Restore(mark);
                if (!hasType
                    || !validType
                    || (state.AllowTranslatedResponseFormat && isJsonSchema && (!hasJsonSchemaField || !jsonSchemaValid)))
                {
                    state.SchemaValid = false;
                }

                if (state.AllowTranslatedResponseFormat && hasJsonSchemaField && !isJsonSchema)
                {
                    AddLossyEffect(ref state, "lossy_field_ignored:response_format.json_schema");
                }

                return;
            }

            bool isType = reader.ValueTextEquals("type"u8);
            string? extraName = null;
            if (!isType)
            {
                extraName = JsonWireString.Decode(ref reader);
            }

            scanner.ClaimPropertyName(mark, ref reader);
            ReadNext(ref reader);
            if (isType)
            {
                hasType = true;
                state.StructuredOutputRequested = reader.TokenType != JsonTokenType.String || !reader.ValueTextEquals("text"u8);
                bool isText = reader.TokenType == JsonTokenType.String && reader.ValueTextEquals("text"u8);
                bool isJsonObject = reader.TokenType == JsonTokenType.String && reader.ValueTextEquals("json_object"u8);
                isJsonSchema = reader.TokenType == JsonTokenType.String && reader.ValueTextEquals("json_schema"u8);
                validType = state.AllowTranslatedResponseFormat
                    ? isText || isJsonObject || isJsonSchema
                    : isJsonObject;
                if (!validType)
                {
                    state.SchemaValid = false;
                }

                scanner.SkipValue(ref reader);
                continue;
            }

            if (state.AllowTranslatedResponseFormat && extraName == "json_schema" && reader.TokenType == JsonTokenType.StartObject)
            {
                hasJsonSchemaField = true;
                jsonSchemaValid = ValidateJsonSchemaObject(ref reader);
                continue;
            }

            if (reader.TokenType != JsonTokenType.Null)
            {
                AddLossyEffect(ref state, "lossy_field_ignored:response_format." + extraName);
            }

            scanner.SkipValue(ref reader);
        }

        throw new JsonException("truncated response_format");
    }

    private static bool ValidateJsonSchemaObject(ref Utf8JsonReader reader)
    {
        bool hasName = false;
        bool validName = false;
        bool hasSchema = false;
        bool validSchema = false;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                return hasName && validName && hasSchema && validSchema;
            }

            if (reader.TokenType == JsonTokenType.PropertyName)
            {
                bool isName = reader.ValueTextEquals("name"u8);
                bool isSchema = reader.ValueTextEquals("schema"u8);
                if (!reader.Read())
                {
                    throw new JsonException("truncated json_schema");
                }

                if (isName)
                {
                    hasName = true;
                    validName = reader.TokenType == JsonTokenType.String && !reader.ValueSpan.IsEmpty;
                }
                else if (isSchema)
                {
                    hasSchema = true;
                    validSchema = reader.TokenType == JsonTokenType.StartObject;
                }

                if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
                {
                    SkipContainer(ref reader);
                }

                continue;
            }
        }

        throw new JsonException("truncated json_schema");

        static void SkipContainer(ref Utf8JsonReader reader)
        {
            int nested = 1;
            while (nested > 0 && reader.Read())
            {
                if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
                {
                    nested++;
                }
                else if (reader.TokenType is JsonTokenType.EndObject or JsonTokenType.EndArray)
                {
                    nested--;
                }
            }
        }
    }

    private static void ValidateObjectSchemaType(
        ref RequestFactsScanner scanner,
        ref Utf8JsonReader reader,
        ref ScanState state)
    {
        int mark = scanner.Mark();
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                scanner.Restore(mark);
                return;
            }

            bool isType = reader.ValueTextEquals("type"u8);
            scanner.ClaimPropertyName(mark, ref reader);
            ReadNext(ref reader);
            if (isType)
            {
                if (reader.TokenType != JsonTokenType.String || !reader.ValueTextEquals("object"u8))
                {
                    state.SchemaValid = false;
                }
            }

            scanner.SkipValue(ref reader);
        }

        throw new JsonException("truncated parameters object");
    }

    private static void ValidateReasoningEffort(
        ref RequestFactsScanner scanner,
        ref Utf8JsonReader reader,
        ref ScanState state)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return;
        }

        if (reader.TokenType != JsonTokenType.String)
        {
            state.SchemaValid = false;
            scanner.SkipValue(ref reader);
            return;
        }

        if (reader.ValueTextEquals("none"u8)
            || reader.ValueTextEquals("minimal"u8)
            || reader.ValueTextEquals("low"u8)
            || reader.ValueTextEquals("medium"u8)
            || reader.ValueTextEquals("high"u8)
            || reader.ValueTextEquals("xhigh"u8)
            || reader.ValueTextEquals("max"u8))
        {
            state.ReasoningEffort = JsonWireString.Decode(ref reader);
            return;
        }

        state.SchemaValid = false;
    }
}
