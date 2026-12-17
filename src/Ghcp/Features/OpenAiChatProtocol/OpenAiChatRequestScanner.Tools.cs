using System.Text.Json;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.OpenAiChatProtocol;

internal static partial class OpenAiChatRequestScanner
{
    private static void ValidateTools(
        ref RequestFactsScanner scanner,
        ref Utf8JsonReader reader,
        ref ScanState state)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            state.ToolsCount = -1;
            return;
        }

        if (reader.TokenType != JsonTokenType.StartArray)
        {
            state.SchemaValid = false;
            scanner.SkipValue(ref reader);
            return;
        }

        int count = 0;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndArray)
            {
                state.ToolsCount = count;
                return;
            }

            count++;
            ValidateTool(ref scanner, ref reader, ref state);
        }

        throw new JsonException("truncated tools array");
    }

    private static void ValidateTool(
        ref RequestFactsScanner scanner,
        ref Utf8JsonReader reader,
        ref ScanState state)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            state.SchemaValid = false;
            scanner.SkipValue(ref reader);
            return;
        }

        bool hasType = false;
        bool validType = false;
        bool hasFunction = false;
        int mark = scanner.Mark();
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                scanner.Restore(mark);
                if (!hasType || !validType || !hasFunction)
                {
                    state.SchemaValid = false;
                }

                return;
            }

            bool isType = reader.ValueTextEquals("type"u8);
            bool isFunction = reader.ValueTextEquals("function"u8);
            string? extraName = null;
            if (!isType && !isFunction)
            {
                extraName = JsonWireString.Decode(ref reader);
            }

            scanner.ClaimPropertyName(mark, ref reader);
            ReadNext(ref reader);
            if (isType)
            {
                hasType = true;
                validType = reader.TokenType == JsonTokenType.String && reader.ValueTextEquals("function"u8);
                if (!validType)
                {
                    state.SchemaValid = false;
                }

                scanner.SkipValue(ref reader);
                continue;
            }

            if (isFunction)
            {
                hasFunction = true;
                ValidateToolFunction(ref scanner, ref reader, ref state);
                continue;
            }

            if (reader.TokenType != JsonTokenType.Null)
            {
                AddLossyEffect(ref state, "lossy_field_ignored:tools[*]." + extraName);
            }

            scanner.SkipValue(ref reader);
        }

        throw new JsonException("truncated tool object");
    }

    private static void ValidateToolFunction(
        ref RequestFactsScanner scanner,
        ref Utf8JsonReader reader,
        ref ScanState state)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            state.SchemaValid = false;
            scanner.SkipValue(ref reader);
            return;
        }

        bool hasName = false;
        bool validName = false;
        bool hasParameters = false;
        int mark = scanner.Mark();
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                scanner.Restore(mark);
                if (!hasName || !validName || !hasParameters)
                {
                    state.SchemaValid = false;
                }

                return;
            }

            bool isName = reader.ValueTextEquals("name"u8);
            bool isDescription = reader.ValueTextEquals("description"u8);
            bool isParameters = reader.ValueTextEquals("parameters"u8);
            string? extraName = null;
            if (!isName && !isDescription && !isParameters)
            {
                extraName = JsonWireString.Decode(ref reader);
            }

            scanner.ClaimPropertyName(mark, ref reader);
            ReadNext(ref reader);
            if (isName)
            {
                hasName = true;
                validName = reader.TokenType == JsonTokenType.String && !reader.ValueSpan.IsEmpty;
                if (!validName)
                {
                    state.SchemaValid = false;
                }

                if (reader.TokenType == JsonTokenType.String)
                {
                    string decoded = JsonWireString.Decode(ref reader);
                    state.ToolNames ??= [];
                    state.ToolNames.Add(decoded);
                }

                scanner.SkipValue(ref reader);
                continue;
            }

            if (isDescription)
            {
                if (reader.TokenType != JsonTokenType.String)
                {
                    state.SchemaValid = false;
                    scanner.SkipValue(ref reader);
                }

                continue;
            }

            if (isParameters)
            {
                hasParameters = true;
                if (reader.TokenType != JsonTokenType.StartObject)
                {
                    state.SchemaValid = false;
                    scanner.SkipValue(ref reader);
                }
                else
                {
                    ValidateObjectSchemaType(ref scanner, ref reader, ref state);
                }

                continue;
            }

            if (reader.TokenType != JsonTokenType.Null)
            {
                AddLossyEffect(ref state, "lossy_field_ignored:tools[*].function." + extraName);
            }

            scanner.SkipValue(ref reader);
        }

        throw new JsonException("truncated tool function");
    }

    private static void ValidateFunctions(
        ref RequestFactsScanner scanner,
        ref Utf8JsonReader reader,
        ref ScanState state)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            state.FunctionsCount = -1;
            return;
        }

        if (reader.TokenType != JsonTokenType.StartArray)
        {
            state.SchemaValid = false;
            scanner.SkipValue(ref reader);
            return;
        }

        int count = 0;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndArray)
            {
                state.FunctionsCount = count;
                return;
            }

            count++;
            ValidateLegacyFunction(ref scanner, ref reader, ref state);
        }

        throw new JsonException("truncated functions array");
    }

    private static void ValidateLegacyFunction(
        ref RequestFactsScanner scanner,
        ref Utf8JsonReader reader,
        ref ScanState state)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            state.SchemaValid = false;
            scanner.SkipValue(ref reader);
            return;
        }

        bool hasName = false;
        bool validName = false;
        int mark = scanner.Mark();
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                scanner.Restore(mark);
                if (!hasName || !validName)
                {
                    state.SchemaValid = false;
                }

                return;
            }

            bool isName = reader.ValueTextEquals("name"u8);
            bool isDescription = reader.ValueTextEquals("description"u8);
            bool isParameters = reader.ValueTextEquals("parameters"u8);
            string? extraName = null;
            if (!isName && !isDescription && !isParameters)
            {
                extraName = JsonWireString.Decode(ref reader);
            }

            scanner.ClaimPropertyName(mark, ref reader);
            ReadNext(ref reader);
            if (isName)
            {
                hasName = true;
                validName = reader.TokenType == JsonTokenType.String && !reader.ValueSpan.IsEmpty;
                if (!validName)
                {
                    state.SchemaValid = false;
                }

                if (reader.TokenType == JsonTokenType.String)
                {
                    string decoded = JsonWireString.Decode(ref reader);
                    state.FunctionNames ??= [];
                    state.FunctionNames.Add(decoded);
                }

                scanner.SkipValue(ref reader);
                continue;
            }

            if (isDescription)
            {
                if (reader.TokenType != JsonTokenType.String)
                {
                    state.SchemaValid = false;
                    scanner.SkipValue(ref reader);
                }

                continue;
            }

            if (isParameters)
            {
                if (reader.TokenType != JsonTokenType.StartObject)
                {
                    state.SchemaValid = false;
                    scanner.SkipValue(ref reader);
                }
                else
                {
                    ValidateObjectSchemaType(ref scanner, ref reader, ref state);
                }

                continue;
            }

            if (reader.TokenType != JsonTokenType.Null)
            {
                AddLossyEffect(ref state, "lossy_field_ignored:functions[*]." + extraName);
            }

            scanner.SkipValue(ref reader);
        }

        throw new JsonException("truncated function object");
    }

    private static void ValidateToolChoice(
        ref RequestFactsScanner scanner,
        ref Utf8JsonReader reader,
        ref ScanState state)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return;
        }

        if (reader.TokenType == JsonTokenType.String)
        {
            if (!reader.ValueTextEquals("none"u8) && !reader.ValueTextEquals("auto"u8) && !reader.ValueTextEquals("required"u8))
            {
                state.SchemaValid = false;
            }

            return;
        }

        if (reader.TokenType != JsonTokenType.StartObject)
        {
            state.SchemaValid = false;
            scanner.SkipValue(ref reader);
            return;
        }

        state.ToolChoiceIsObject = true;
        bool hasType = false;
        bool validType = false;
        bool hasFunction = false;
        bool validFunction = false;
        string? functionName = null;
        int mark = scanner.Mark();
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                scanner.Restore(mark);
                state.ToolChoiceIsValidObject = hasType && validType && hasFunction && validFunction && functionName is not null;
                if (!state.ToolChoiceIsValidObject)
                {
                    state.SchemaValid = false;
                }

                state.ToolChoiceObjectName = functionName;
                return;
            }

            bool isType = reader.ValueTextEquals("type"u8);
            bool isFunction = reader.ValueTextEquals("function"u8);
            scanner.ClaimPropertyName(mark, ref reader);
            ReadNext(ref reader);
            if (isType)
            {
                hasType = true;
                validType = reader.TokenType == JsonTokenType.String && reader.ValueTextEquals("function"u8);
                if (!validType)
                {
                    state.SchemaValid = false;
                }

                scanner.SkipValue(ref reader);
                continue;
            }

            if (isFunction)
            {
                hasFunction = true;
                ParseToolChoiceFunction(ref scanner, ref reader, ref state, out validFunction, out functionName);
                continue;
            }

            scanner.SkipValue(ref reader);
        }

        throw new JsonException("truncated tool_choice object");
    }

    private static void ParseToolChoiceFunction(
        ref RequestFactsScanner scanner,
        ref Utf8JsonReader reader,
        ref ScanState state,
        out bool valid,
        out string? name)
    {
        valid = false;
        name = null;
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            state.SchemaValid = false;
            scanner.SkipValue(ref reader);
            return;
        }

        bool hasName = false;
        bool validName = false;
        int mark = scanner.Mark();
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                scanner.Restore(mark);
                valid = hasName && validName;
                if (!valid)
                {
                    state.SchemaValid = false;
                }

                return;
            }

            bool isName = reader.ValueTextEquals("name"u8);
            scanner.ClaimPropertyName(mark, ref reader);
            ReadNext(ref reader);
            if (isName)
            {
                hasName = true;
                validName = reader.TokenType == JsonTokenType.String && !reader.ValueSpan.IsEmpty;
                if (!validName)
                {
                    state.SchemaValid = false;
                }

                if (reader.TokenType == JsonTokenType.String)
                {
                    name = JsonWireString.Decode(ref reader);
                }

                scanner.SkipValue(ref reader);
                continue;
            }

            scanner.SkipValue(ref reader);
        }

        throw new JsonException("truncated tool_choice function");
    }

    private static void ValidateFunctionCall(
        ref RequestFactsScanner scanner,
        ref Utf8JsonReader reader,
        ref ScanState state)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return;
        }

        state.FunctionCallIsObject = reader.TokenType == JsonTokenType.StartObject;
        state.FunctionCallTokenKind = reader.TokenType;
        state.FunctionCallValueStart = (int)reader.TokenStartIndex;
        scanner.SkipValue(ref reader);
        state.FunctionCallValueLength = (int)reader.BytesConsumed - state.FunctionCallValueStart;
    }

    private static void ValidateReferences(ref ScanState state)
    {
        if (state.ToolChoiceIsObject)
        {
            if (!state.ToolChoiceIsValidObject || !Declared(state.ToolNames, state.ToolChoiceObjectName))
            {
                state.SchemaValid = false;
            }
        }

        if (state.FunctionCallIsObject && !state.ToolChoiceNonNull)
        {
            bool declared = state.ToolsNonNull
                ? Declared(state.ToolNames, state.FunctionCallObjectName)
                : Declared(state.FunctionNames, state.FunctionCallObjectName);
            if (!state.FunctionCallObjectValid || !declared)
            {
                state.SchemaValid = false;
            }
        }
    }

    private static bool Declared(List<string>? names, string? name)
    {
        if (names is null || name is null)
        {
            return false;
        }

        foreach (string candidate in names)
        {
            if (string.Equals(candidate, name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
