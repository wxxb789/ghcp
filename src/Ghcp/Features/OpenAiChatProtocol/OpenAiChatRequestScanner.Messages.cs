using System.Text.Json;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.OpenAiChatProtocol;

internal static partial class OpenAiChatRequestScanner
{
    private struct ContentInfo
    {
        public bool IsNull;
        public bool Emptied;
        public bool HasImage;
        public SubagentMarkerPayload? Marker;
    }

    private struct PartInfo
    {
        public bool HasContent;
        public bool HasImage;
        public SubagentMarkerPayload? Marker;
    }

    private static void ScanMessages(ref RequestFactsScanner scanner, ref Utf8JsonReader reader, ref ScanState state)
    {
        int count = 0;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndArray)
            {
                if (count == 0)
                {
                    state.SchemaValid = false;
                }

                return;
            }

            int index = count++;
            if (reader.TokenType != JsonTokenType.StartObject)
            {
                state.SchemaValid = false;
                scanner.SkipValue(ref reader);
                AddMessageFact(ref state, default);
                continue;
            }

            ParseMessage(ref scanner, ref reader, ref state, index);
        }

        throw new JsonException("truncated messages array");
    }

    private static void ParseMessage(
        ref RequestFactsScanner scanner,
        ref Utf8JsonReader reader,
        ref ScanState state,
        int index)
    {
        bool hasRole = false;
        bool roleValid = false;
        OpenAiChatRequestFacts.MessageRole role = default;
        bool hasContent = false;
        ContentInfo contentInfo = new() { Emptied = true };
        bool hasName = false;
        bool nameString = false;
        bool nameEmpty = true;
        bool nameNonNull = false;
        bool hasToolCallId = false;
        bool toolCallIdString = false;
        bool toolCallIdEmpty = true;
        bool toolCallIdNonNull = false;
        bool hasToolCalls = false;
        bool toolCallsPresentNonNull = false;
        bool toolCallsIsArray = false;
        int toolCallsCount = 0;
        bool hasFunctionCall = false;
        bool functionCallNonNull = false;
        bool functionCallIsObject = false;
        int functionCallStart = 0;
        int functionCallLength = 0;
        JsonTokenType functionCallKind = JsonTokenType.None;

        int mark = scanner.Mark();
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                scanner.Restore(mark);
                break;
            }

            bool isRole = reader.ValueTextEquals("role"u8);
            bool isContent = reader.ValueTextEquals("content"u8);
            bool isName = reader.ValueTextEquals("name"u8);
            bool isToolCallId = reader.ValueTextEquals("tool_call_id"u8);
            bool isToolCalls = reader.ValueTextEquals("tool_calls"u8);
            bool isFunctionCall = reader.ValueTextEquals("function_call"u8);
            string? extraName = null;
            if (!isRole && !isContent && !isName && !isToolCallId && !isToolCalls && !isFunctionCall)
            {
                extraName = JsonWireString.Decode(ref reader);
            }

            scanner.ClaimPropertyName(mark, ref reader);
            ReadNext(ref reader);

            if (isRole)
            {
                hasRole = true;
                if (reader.TokenType == JsonTokenType.String && TryReadRole(ref reader, out OpenAiChatRequestFacts.MessageRole parsed))
                {
                    role = parsed;
                    roleValid = true;
                }
                else
                {
                    state.SchemaValid = false;
                    scanner.SkipValue(ref reader);
                }

                continue;
            }

            if (isContent)
            {
                hasContent = true;
                contentInfo = ParseContent(ref scanner, ref state, ref reader);
                continue;
            }

            if (isName)
            {
                hasName = true;
                nameNonNull = reader.TokenType != JsonTokenType.Null;
                if (reader.TokenType == JsonTokenType.String)
                {
                    nameString = true;
                    nameEmpty = reader.ValueSpan.IsEmpty;
                }
                else
                {
                    state.SchemaValid = false;
                    scanner.SkipValue(ref reader);
                }

                continue;
            }

            if (isToolCallId)
            {
                hasToolCallId = true;
                toolCallIdNonNull = reader.TokenType != JsonTokenType.Null;
                if (reader.TokenType == JsonTokenType.String)
                {
                    toolCallIdString = true;
                    toolCallIdEmpty = reader.ValueSpan.IsEmpty;
                }
                else
                {
                    state.SchemaValid = false;
                    scanner.SkipValue(ref reader);
                }

                continue;
            }

            if (isToolCalls)
            {
                hasToolCalls = true;
                toolCallsPresentNonNull = reader.TokenType != JsonTokenType.Null;
                if (reader.TokenType == JsonTokenType.StartArray)
                {
                    toolCallsIsArray = true;
                    ParseToolCalls(ref scanner, ref state, ref reader, out toolCallsCount);
                }
                else
                {
                    state.SchemaValid = false;
                    scanner.SkipValue(ref reader);
                }

                continue;
            }

            if (isFunctionCall)
            {
                hasFunctionCall = true;
                functionCallNonNull = reader.TokenType != JsonTokenType.Null;
                functionCallIsObject = reader.TokenType == JsonTokenType.StartObject;
                functionCallKind = reader.TokenType;
                functionCallStart = (int)reader.TokenStartIndex;
                scanner.SkipValue(ref reader);
                functionCallLength = (int)reader.BytesConsumed - functionCallStart;
                continue;
            }

            if (reader.TokenType != JsonTokenType.Null)
            {
                AddLossyEffect(ref state, "lossy_field_ignored:messages[*]." + extraName);
            }

            if (extraName == "type" && IsVisionType(ref reader))
            {
                state.FallbackVision = true;
            }

            scanner.SkipValue(ref reader);
        }

        if (!hasRole || !roleValid)
        {
            state.SchemaValid = false;
        }

        if (!hasContent)
        {
            state.SchemaValid = false;
        }

        if (hasName && !nameString)
        {
            state.SchemaValid = false;
        }

        if (role == OpenAiChatRequestFacts.MessageRole.Function && (!hasName || !nameString || nameEmpty))
        {
            state.SchemaValid = false;
        }

        if (hasToolCallId && !toolCallIdString)
        {
            state.SchemaValid = false;
        }

        if (role == OpenAiChatRequestFacts.MessageRole.Tool && (!hasToolCallId || !toolCallIdString || toolCallIdEmpty))
        {
            state.SchemaValid = false;
        }

        if (hasToolCalls && (!toolCallsIsArray || role != OpenAiChatRequestFacts.MessageRole.Assistant))
        {
            state.SchemaValid = false;
        }

        if (hasFunctionCall)
        {
            if (role == OpenAiChatRequestFacts.MessageRole.Assistant)
            {
                if (functionCallKind == JsonTokenType.Null)
                {
                    functionCallIsObject = false;
                }
                else if (functionCallKind == JsonTokenType.StartObject)
                {
                    ValidateAssistantFunctionCallSpan(
                        scanner.Slice.Span.Slice(functionCallStart, functionCallLength),
                        ref state);
                }
                else
                {
                    state.SchemaValid = false;
                }
            }
            else if (functionCallNonNull)
            {
                AddLossyEffect(ref state, "lossy_field_ignored:messages[*].function_call");
            }
        }

        if (toolCallIdNonNull && role != OpenAiChatRequestFacts.MessageRole.Tool)
        {
            AddLossyEffect(ref state, "lossy_field_ignored:messages[*].tool_call_id");
        }

        if (nameNonNull && role != OpenAiChatRequestFacts.MessageRole.Function)
        {
            AddLossyEffect(ref state, "lossy_field_ignored:messages[*].name");
        }

        bool functionCallObjectForAssistant = role == OpenAiChatRequestFacts.MessageRole.Assistant && functionCallIsObject;
        if (role == OpenAiChatRequestFacts.MessageRole.Assistant && functionCallObjectForAssistant)
        {
            state.PendingAssistantCalls ??= [];
            state.PendingAssistantCalls.Add(index);
            state.GenericFacts.SetValue($"messages[{index}]", "call_id", $"call_fn_{index}");
            state.GenericFacts.SetValue($"messages[{index}]", "legacy_kind", "assistant");
        }
        else if (role == OpenAiChatRequestFacts.MessageRole.Function)
        {
            if (state.PendingAssistantCalls is null || state.PendingAssistantCalls.Count == 0)
            {
                state.SchemaValid = false;
            }
            else
            {
                int assistantIndex = state.PendingAssistantCalls[^1];
                state.PendingAssistantCalls.RemoveAt(state.PendingAssistantCalls.Count - 1);
                state.GenericFacts.SetValue($"messages[{index}]", "call_id", $"call_fn_{assistantIndex}");
                state.GenericFacts.SetValue($"messages[{index}]", "legacy_kind", "function");
            }
        }

        state.Marker ??= contentInfo.Marker;

        bool assistantWithToolCalls = role == OpenAiChatRequestFacts.MessageRole.Assistant
            && (toolCallsPresentNonNull
                ? toolCallsIsArray && toolCallsCount > 0
                : functionCallIsObject);
        OpenAiChatRequestFacts.MessageRole effectiveRole = role == OpenAiChatRequestFacts.MessageRole.Function
            ? OpenAiChatRequestFacts.MessageRole.Tool
            : role;
        bool survives = assistantWithToolCalls
            ? true
            : contentInfo.IsNull
                ? role != OpenAiChatRequestFacts.MessageRole.User
                : !contentInfo.Emptied;
        if (survives)
        {
            if (roleValid)
            {
                if (effectiveRole is OpenAiChatRequestFacts.MessageRole.System or OpenAiChatRequestFacts.MessageRole.Developer)
                {
                    state.FirstSystemOrDeveloperIndex ??= index;
                }

                if (effectiveRole != OpenAiChatRequestFacts.MessageRole.User)
                {
                    state.LastNonUserIndex = index;
                }

                if (effectiveRole is OpenAiChatRequestFacts.MessageRole.Assistant or OpenAiChatRequestFacts.MessageRole.Tool)
                {
                    state.HasAssistantOrTool = true;
                }
            }

            if (contentInfo.HasImage)
            {
                state.HasImage = true;
            }
        }

        byte flags = 0;
        if (role == OpenAiChatRequestFacts.MessageRole.Assistant && functionCallIsObject)
        {
            flags |= OpenAiChatRequestFacts.MessageFact.FunctionCallObjectFlag;
        }

        if (toolCallsPresentNonNull)
        {
            flags |= OpenAiChatRequestFacts.MessageFact.ToolCallsNonNullFlag;
        }

        if (toolCallIdNonNull)
        {
            flags |= OpenAiChatRequestFacts.MessageFact.ToolCallIdNonNullFlag;
        }

        AddMessageFact(ref state, new OpenAiChatRequestFacts.MessageFact(roleValid ? role : default, flags));
    }

    private static bool TryReadRole(ref Utf8JsonReader reader, out OpenAiChatRequestFacts.MessageRole role)
    {
        if (reader.ValueTextEquals("user"u8))
        {
            role = OpenAiChatRequestFacts.MessageRole.User;
            return true;
        }

        if (reader.ValueTextEquals("assistant"u8))
        {
            role = OpenAiChatRequestFacts.MessageRole.Assistant;
            return true;
        }

        if (reader.ValueTextEquals("system"u8))
        {
            role = OpenAiChatRequestFacts.MessageRole.System;
            return true;
        }

        if (reader.ValueTextEquals("tool"u8))
        {
            role = OpenAiChatRequestFacts.MessageRole.Tool;
            return true;
        }

        if (reader.ValueTextEquals("developer"u8))
        {
            role = OpenAiChatRequestFacts.MessageRole.Developer;
            return true;
        }

        if (reader.ValueTextEquals("function"u8))
        {
            role = OpenAiChatRequestFacts.MessageRole.Function;
            return true;
        }

        role = default;
        return false;
    }

    private static void ParseToolCalls(
        ref RequestFactsScanner scanner,
        ref ScanState state,
        ref Utf8JsonReader reader,
        out int count)
    {
        int total = 0;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndArray)
            {
                count = total;
                return;
            }

            total++;
            if (reader.TokenType != JsonTokenType.StartObject)
            {
                state.SchemaValid = false;
                scanner.SkipValue(ref reader);
                continue;
            }

            ParseToolCall(ref scanner, ref state, ref reader);
        }

        throw new JsonException("truncated tool_calls array");
    }

    private static void ParseToolCall(
        ref RequestFactsScanner scanner,
        ref ScanState state,
        ref Utf8JsonReader reader)
    {
        bool hasId = false;
        bool validId = false;
        bool hasType = false;
        bool validType = false;
        bool hasFunction = false;
        int mark = scanner.Mark();
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                scanner.Restore(mark);
                if (!hasId || !validId || !hasType || !validType || !hasFunction)
                {
                    state.SchemaValid = false;
                }

                return;
            }

            bool isId = reader.ValueTextEquals("id"u8);
            bool isType = reader.ValueTextEquals("type"u8);
            bool isFunction = reader.ValueTextEquals("function"u8);
            string? extraName = null;
            if (!isId && !isType && !isFunction)
            {
                extraName = JsonWireString.Decode(ref reader);
            }

            scanner.ClaimPropertyName(mark, ref reader);
            ReadNext(ref reader);
            if (isId)
            {
                hasId = true;
                validId = reader.TokenType == JsonTokenType.String;
                if (!validId)
                {
                    state.SchemaValid = false;
                    scanner.SkipValue(ref reader);
                }

                continue;
            }

            if (isType)
            {
                hasType = true;
                validType = reader.TokenType == JsonTokenType.String && reader.ValueTextEquals("function"u8);
                if (!validType)
                {
                    state.SchemaValid = false;
                    scanner.SkipValue(ref reader);
                }

                continue;
            }

            if (isFunction)
            {
                hasFunction = true;
                ValidateToolCallFunction(ref scanner, ref state, ref reader);
                continue;
            }

            if (reader.TokenType != JsonTokenType.Null)
            {
                AddLossyEffect(ref state, "lossy_field_ignored:messages[*].tool_calls[*]." + extraName);
            }

            scanner.SkipValue(ref reader);
        }

        throw new JsonException("truncated tool_call object");
    }

    private static void ValidateToolCallFunction(
        ref RequestFactsScanner scanner,
        ref ScanState state,
        ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            state.SchemaValid = false;
            scanner.SkipValue(ref reader);
            return;
        }

        bool hasName = false;
        bool validName = false;
        bool hasArguments = false;
        bool validArguments = false;
        int mark = scanner.Mark();
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                scanner.Restore(mark);
                if (!hasName || !validName || !hasArguments || !validArguments)
                {
                    state.SchemaValid = false;
                }

                return;
            }

            bool isName = reader.ValueTextEquals("name"u8);
            bool isArguments = reader.ValueTextEquals("arguments"u8);
            string? extraName = null;
            if (!isName && !isArguments)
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
                    scanner.SkipValue(ref reader);
                }

                continue;
            }

            if (isArguments)
            {
                hasArguments = true;
                validArguments = reader.TokenType == JsonTokenType.String;
                if (!validArguments)
                {
                    state.SchemaValid = false;
                    scanner.SkipValue(ref reader);
                }

                continue;
            }

            if (reader.TokenType != JsonTokenType.Null)
            {
                AddLossyEffect(ref state, "lossy_field_ignored:messages[*].tool_calls[*].function." + extraName);
            }

            scanner.SkipValue(ref reader);
        }

        throw new JsonException("truncated tool_call function");
    }

    private static void ValidateAssistantFunctionCallSpan(
        ReadOnlySpan<byte> span,
        ref ScanState state)
    {
        var reader = new Utf8JsonReader(span);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            state.SchemaValid = false;
            return;
        }

        bool hasName = false;
        bool validName = false;
        bool hasArguments = false;
        bool validArguments = false;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                if (!hasName || !validName || !hasArguments || !validArguments)
                {
                    state.SchemaValid = false;
                }

                return;
            }

            bool isName = reader.ValueTextEquals("name"u8);
            bool isArguments = reader.ValueTextEquals("arguments"u8);
            reader.Read();
            if (isName)
            {
                hasName = true;
                validName = reader.TokenType == JsonTokenType.String && !reader.ValueSpan.IsEmpty;
            }
            else if (isArguments)
            {
                hasArguments = true;
                validArguments = reader.TokenType == JsonTokenType.String;
            }

            if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
            {
                reader.Skip();
            }
        }

        state.SchemaValid = false;
    }

    private static void ValidateDeferredFunctionCall(
        ref RequestFactsScanner scanner,
        ref ScanState state)
    {
        if (!state.FunctionCallNonNull)
        {
            return;
        }

        if (state.ToolChoiceNonNull)
        {
            return;
        }

        if (state.FunctionCallTokenKind == JsonTokenType.String)
        {
            if (!state.FunctionCallIsObject && state.FunctionCallValueLength > 0)
            {
                ReadOnlySpan<byte> span = scanner.Slice.Span.Slice(state.FunctionCallValueStart, state.FunctionCallValueLength);
                var reader = new Utf8JsonReader(span);
                if (!reader.Read()
                    || (!reader.ValueTextEquals("none"u8) && !reader.ValueTextEquals("auto"u8)))
                {
                    state.SchemaValid = false;
                }

                return;
            }
        }

        if (!state.FunctionCallIsObject)
        {
            state.SchemaValid = false;
            return;
        }

        ReadOnlySpan<byte> objectSpan = scanner.Slice.Span.Slice(state.FunctionCallValueStart, state.FunctionCallValueLength);
        var objectReader = new Utf8JsonReader(objectSpan);
        if (!objectReader.Read() || objectReader.TokenType != JsonTokenType.StartObject)
        {
            state.SchemaValid = false;
            return;
        }

        bool hasName = false;
        bool validName = false;
        string? name = null;
        while (objectReader.Read())
        {
            if (objectReader.TokenType == JsonTokenType.EndObject)
            {
                state.FunctionCallObjectValid = hasName && validName;
                state.FunctionCallObjectName = name;
                if (!state.FunctionCallObjectValid)
                {
                    state.SchemaValid = false;
                }

                return;
            }

            bool isName = objectReader.ValueTextEquals("name"u8);
            objectReader.Read();
            if (isName)
            {
                hasName = true;
                validName = objectReader.TokenType == JsonTokenType.String && !objectReader.ValueSpan.IsEmpty;
                if (objectReader.TokenType == JsonTokenType.String)
                {
                    name = JsonWireString.Decode(ref objectReader);
                }
            }

            if (objectReader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
            {
                objectReader.Skip();
            }
        }

        state.SchemaValid = false;
    }
}
