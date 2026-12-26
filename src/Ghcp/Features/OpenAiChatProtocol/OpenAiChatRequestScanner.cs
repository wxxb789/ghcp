using System.Buffers;
using System.Text.Json;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.OpenAiChatProtocol;

/// <summary>
/// One streaming Chat request scan: the zod rules of <see cref="OpenAiChatRequestValidator"/> and the
/// compact facts <see cref="CopilotChatPatchPlan"/> and the rewriter need, without building a JSON tree.
/// </summary>
internal static partial class OpenAiChatRequestScanner
{
    private const double MaximumSafeInteger = 9_007_199_254_740_991d;

    internal enum ScanStatus
    {
        Valid,
        BadRequest,
        SchemaInvalid,
    }

    private struct ScanState
    {
        public bool SchemaValid;
        public string? Model;
        public bool HasMessages;
        public OpenAiChatRequestFacts.MessageFact[]? MessageRent;
        public int MessageCapacity;
        public int MessageCount;
        public RequestFacts GenericFacts;
        public List<int>? PendingAssistantCalls;
        public SubagentMarkerPayload? Marker;
        public bool HasImage;
        public bool HasAssistantOrTool;
        public int? FirstSystemOrDeveloperIndex;
        public int? LastNonUserIndex;
        public List<string>? LossyEffects;
        public List<string>? ToolNames;
        public List<string>? FunctionNames;
        public bool MaxTokensNonNull;
        public bool MaxCompletionTokensNonNull;
        public bool PromptCacheRetentionPresent;
        public bool PromptCacheRetentionNonNull;
        public bool FunctionsNonNull;
        public bool ToolsNonNull;
        public bool FunctionCallNonNull;
        public bool ToolChoiceNonNull;
        public bool ToolChoiceIsObject;
        public bool ToolChoiceIsValidObject;
        public string? ToolChoiceObjectName;
        public bool FunctionCallIsObject;
        public bool FunctionCallObjectValid;
        public string? FunctionCallObjectName;
        public int FunctionCallValueStart;
        public int FunctionCallValueLength;
        public JsonTokenType FunctionCallTokenKind;
        public bool ThinkingBudgetNonNull;
        public double ThinkingBudgetValue;
        public bool ReasoningEffortNonNull;
        public string? ReasoningEffort;
        public bool ReasoningEffortRequested;
        public bool ParallelToolCalls;
        public bool StructuredOutputRequested;
        public bool FallbackVision;
        public bool StreamTrue;
        public bool StreamOptionsNonNull;
        public int ToolsCount;
        public int FunctionsCount;
        public bool AllowTranslatedResponseFormat;
    }

    internal static ScanStatus Scan(ReadOnlyMemory<byte> body, out OpenAiChatRequestFacts? facts)
        => ScanCore(body, enforceSchema: true, allowTranslatedResponseFormat: false, out facts);

    internal static ScanStatus ScanTranslated(ReadOnlyMemory<byte> body, out OpenAiChatRequestFacts? facts)
        => ScanCore(body, enforceSchema: true, allowTranslatedResponseFormat: true, out facts);

    internal static OpenAiChatRequestFacts ExtractFacts(ReadOnlyMemory<byte> body)
    {
        ScanStatus status = ScanCore(body, enforceSchema: false, allowTranslatedResponseFormat: false, out OpenAiChatRequestFacts? facts);
        if (status != ScanStatus.Valid || facts is null)
        {
            throw new InvalidOperationException("request body could not be scanned for facts");
        }

        return facts;
    }

    private static ScanStatus ScanCore(
        ReadOnlyMemory<byte> body,
        bool enforceSchema,
        bool allowTranslatedResponseFormat,
        out OpenAiChatRequestFacts? facts)
    {
        facts = null;
        var state = new ScanState
        {
            SchemaValid = true,
            GenericFacts = new RequestFacts(),
            ToolsCount = -1,
            FunctionsCount = -1,
            AllowTranslatedResponseFormat = allowTranslatedResponseFormat,
        };

        var scanner = default(RequestFactsScanner);
        try
        {
            if (!scanner.Prepare(body, out _))
            {
                return ScanStatus.BadRequest;
            }

            Utf8JsonReader reader = scanner.CreateReader();
            if (!reader.Read())
            {
                return ScanStatus.BadRequest;
            }

            if (reader.TokenType != JsonTokenType.StartObject)
            {
                state.SchemaValid = false;
                scanner.SkipValue(ref reader);
                if (!scanner.Finish(ref reader, out _))
                {
                    return ScanStatus.BadRequest;
                }

                return ScanStatus.SchemaInvalid;
            }

            int rootMark = scanner.Mark();
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject)
                {
                    break;
                }

                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    return ScanStatus.BadRequest;
                }

                scanner.ClaimPropertyName(rootMark, ref reader);
                ScanTopLevelProperty(ref scanner, ref reader, ref state);
            }

            if (reader.TokenType != JsonTokenType.EndObject)
            {
                return ScanStatus.BadRequest;
            }

            scanner.Restore(rootMark);
            if (!scanner.Finish(ref reader, out _))
            {
                return ScanStatus.BadRequest;
            }

            if (enforceSchema && !state.SchemaValid)
            {
                return ScanStatus.SchemaInvalid;
            }

            if (enforceSchema && (state.Model is null || !state.HasMessages))
            {
                return ScanStatus.SchemaInvalid;
            }

            if (enforceSchema)
            {
                ValidateDeferredFunctionCall(ref scanner, ref state);
                ValidateReferences(ref state);
                if (!state.SchemaValid)
                {
                    return ScanStatus.SchemaInvalid;
                }
            }

            facts = BuildFacts(body, scanner.HadBom, ref state);
            return ScanStatus.Valid;
        }
        catch (JsonException)
        {
            return ScanStatus.BadRequest;
        }
        catch (RequestFactsScanner.DuplicateNameException)
        {
            return ScanStatus.BadRequest;
        }
        finally
        {
            if (state.MessageRent is { } rent)
            {
                ArrayPool<OpenAiChatRequestFacts.MessageFact>.Shared.Return(rent, clearArray: false);
            }

            scanner.Dispose();
        }
    }

    private static void ScanTopLevelProperty(
        ref RequestFactsScanner scanner,
        ref Utf8JsonReader reader,
        ref ScanState state)
    {
        if (reader.ValueTextEquals("model"u8))
        {
            ReadNext(ref reader);
            state.Model = null;
            if (reader.TokenType != JsonTokenType.String)
            {
                state.SchemaValid = false;
                scanner.SkipValue(ref reader);
                return;
            }

            if (reader.ValueSpan.IsEmpty)
            {
                state.SchemaValid = false;
                return;
            }

            state.Model = JsonWireString.Decode(ref reader);
            return;
        }

        if (reader.ValueTextEquals("messages"u8))
        {
            state.HasMessages = true;
            ReadNext(ref reader);
            if (reader.TokenType != JsonTokenType.StartArray)
            {
                state.SchemaValid = false;
                scanner.SkipValue(ref reader);
                return;
            }

            ScanMessages(ref scanner, ref reader, ref state);
            return;
        }

        if (reader.ValueTextEquals("temperature"u8))
        {
            ReadNext(ref reader);
            ValidateNullableNumber(ref scanner, ref reader, 0, 2, ref state.SchemaValid);
            return;
        }

        if (reader.ValueTextEquals("top_p"u8))
        {
            ReadNext(ref reader);
            ValidateNullableNumber(ref scanner, ref reader, 0, 1, ref state.SchemaValid);
            return;
        }

        if (reader.ValueTextEquals("max_tokens"u8))
        {
            ReadNext(ref reader);
            state.MaxTokensNonNull = reader.TokenType != JsonTokenType.Null;
            ValidateNullableInteger(ref scanner, ref reader, positive: false, minimum: 0, ref state.SchemaValid, out _);
            return;
        }

        if (reader.ValueTextEquals("max_completion_tokens"u8))
        {
            ReadNext(ref reader);
            state.MaxCompletionTokensNonNull = reader.TokenType != JsonTokenType.Null;
            ValidateNullableInteger(ref scanner, ref reader, positive: false, minimum: 0, ref state.SchemaValid, out _);
            return;
        }

        if (reader.ValueTextEquals("stop"u8))
        {
            ReadNext(ref reader);
            ValidateStop(ref scanner, ref reader, ref state.SchemaValid);
            return;
        }

        if (reader.ValueTextEquals("n"u8))
        {
            ReadNext(ref reader);
            ValidateNullableInteger(ref scanner, ref reader, positive: true, minimum: null, ref state.SchemaValid, out _);
            return;
        }

        if (reader.ValueTextEquals("stream"u8))
        {
            ReadNext(ref reader);
            if (reader.TokenType == JsonTokenType.Null)
            {
                return;
            }

            if (reader.TokenType == JsonTokenType.True)
            {
                state.StreamTrue = true;
                return;
            }

            if (reader.TokenType == JsonTokenType.False)
            {
                return;
            }

            state.SchemaValid = false;
            scanner.SkipValue(ref reader);
            return;
        }

        if (reader.ValueTextEquals("frequency_penalty"u8))
        {
            ReadNext(ref reader);
            ValidateNullableNumber(ref scanner, ref reader, -2, 2, ref state.SchemaValid);
            return;
        }

        if (reader.ValueTextEquals("presence_penalty"u8))
        {
            ReadNext(ref reader);
            ValidateNullableNumber(ref scanner, ref reader, -2, 2, ref state.SchemaValid);
            return;
        }

        if (reader.ValueTextEquals("logit_bias"u8))
        {
            ReadNext(ref reader);
            ValidateLogitBias(ref scanner, ref reader, ref state.SchemaValid);
            return;
        }

        if (reader.ValueTextEquals("logprobs"u8))
        {
            ReadNext(ref reader);
            ValidateNullableBoolean(ref scanner, ref reader, ref state.SchemaValid);
            return;
        }

        if (reader.ValueTextEquals("response_format"u8))
        {
            ReadNext(ref reader);
            ValidateResponseFormat(ref scanner, ref reader, ref state);
            return;
        }

        if (reader.ValueTextEquals("seed"u8))
        {
            ReadNext(ref reader);
            ValidateNullableInteger(ref scanner, ref reader, positive: false, minimum: null, ref state.SchemaValid, out _);
            return;
        }

        if (reader.ValueTextEquals("tools"u8))
        {
            ReadNext(ref reader);
            state.ToolsNonNull = reader.TokenType != JsonTokenType.Null;
            ValidateTools(ref scanner, ref reader, ref state);
            return;
        }

        if (reader.ValueTextEquals("functions"u8))
        {
            ReadNext(ref reader);
            state.FunctionsNonNull = reader.TokenType != JsonTokenType.Null;
            ValidateFunctions(ref scanner, ref reader, ref state);
            return;
        }

        if (reader.ValueTextEquals("tool_choice"u8))
        {
            ReadNext(ref reader);
            state.ToolChoiceNonNull = reader.TokenType != JsonTokenType.Null;
            ValidateToolChoice(ref scanner, ref reader, ref state);
            return;
        }

        if (reader.ValueTextEquals("function_call"u8))
        {
            ReadNext(ref reader);
            state.FunctionCallNonNull = reader.TokenType != JsonTokenType.Null;
            ValidateFunctionCall(ref scanner, ref reader, ref state);
            return;
        }

        if (reader.ValueTextEquals("user"u8))
        {
            ReadNext(ref reader);
            ValidateNullableString(ref scanner, ref reader, ref state.SchemaValid);
            return;
        }

        if (reader.ValueTextEquals("reasoning_effort"u8))
        {
            ReadNext(ref reader);
            state.ReasoningEffortNonNull = reader.TokenType != JsonTokenType.Null;
            state.ReasoningEffortRequested = reader.TokenType != JsonTokenType.String || !reader.ValueTextEquals("none"u8);
            ValidateReasoningEffort(ref scanner, ref reader, ref state);
            return;
        }

        if (reader.ValueTextEquals("thinking_budget"u8))
        {
            ReadNext(ref reader);
            state.ThinkingBudgetNonNull = reader.TokenType != JsonTokenType.Null;
            ValidateNullableInteger(ref scanner, ref reader, positive: true, minimum: null, ref state.SchemaValid, out double budget);
            if (state.ThinkingBudgetNonNull && reader.TokenType == JsonTokenType.Number)
            {
                state.ThinkingBudgetValue = budget;
            }

            return;
        }

        if (reader.ValueTextEquals("top_k"u8))
        {
            ReadNext(ref reader);
            state.SchemaValid = false;
            scanner.SkipValue(ref reader);
            return;
        }

        if (reader.ValueTextEquals("prompt_cache_retention"u8))
        {
            ReadNext(ref reader);
            state.PromptCacheRetentionPresent = true;
            state.PromptCacheRetentionNonNull = reader.TokenType != JsonTokenType.Null;
            scanner.SkipValue(ref reader);
            return;
        }

        if (reader.ValueTextEquals("stream_options"u8))
        {
            ReadNext(ref reader);
            state.StreamOptionsNonNull = reader.TokenType != JsonTokenType.Null;
            scanner.SkipValue(ref reader);
            return;
        }

        string name = JsonWireString.Decode(ref reader);
        ReadNext(ref reader);
        if (name == "parallel_tool_calls")
        {
            state.ParallelToolCalls = reader.TokenType == JsonTokenType.True;
        }

        if (reader.TokenType != JsonTokenType.Null)
        {
            AddLossyEffect(ref state, "lossy_field_ignored:" + name);
        }

        scanner.SkipValue(ref reader);
    }

    private static void ReadNext(ref Utf8JsonReader reader)
    {
        if (!reader.Read())
        {
            throw new JsonException("truncated JSON value");
        }
    }

    private static OpenAiChatRequestFacts BuildFacts(ReadOnlyMemory<byte> body, bool hadBom, ref ScanState state)
    {
        OpenAiChatRequestFacts.MessageFact[] messages = state.MessageRent is { } rent
            ? rent.AsSpan(0, state.MessageCount).ToArray()
            : [];
        int effectiveToolCount = EffectiveToolDeclarations.Resolve(state.ToolsNonNull, state.FunctionsNonNull) switch
        {
            EffectiveToolDeclarations.Source.Tools => state.ToolsCount,
            EffectiveToolDeclarations.Source.Functions => state.FunctionsCount,
            _ => -1,
        };
        int? lastToolIndex = effectiveToolCount > 0 ? effectiveToolCount - 1 : null;

        return new OpenAiChatRequestFacts(
            body: body,
            model: state.Model!,
            genericFacts: state.GenericFacts,
            hasMarker: state.Marker is not null,
            marker: state.Marker,
            hasImage: state.HasImage,
            hasAssistantOrTool: state.HasAssistantOrTool,
            hadBom: hadBom,
            firstSystemOrDeveloperIndex: state.FirstSystemOrDeveloperIndex,
            lastNonUserIndex: state.LastNonUserIndex,
            lastToolIndex: lastToolIndex,
            maxTokensNonNull: state.MaxTokensNonNull,
            maxCompletionTokensNonNull: state.MaxCompletionTokensNonNull,
            promptCacheRetentionPresent: state.PromptCacheRetentionPresent,
            promptCacheRetentionNonNull: state.PromptCacheRetentionNonNull,
            functionsNonNull: state.FunctionsNonNull,
            toolsNonNull: state.ToolsNonNull,
            functionCallNonNull: state.FunctionCallNonNull,
            toolChoiceNonNull: state.ToolChoiceNonNull,
            thinkingBudgetNonNull: state.ThinkingBudgetNonNull,
            thinkingBudgetValue: state.ThinkingBudgetValue,
            reasoningEffortNonNull: state.ReasoningEffortNonNull,
            reasoningEffort: state.ReasoningEffort,
            streamTrue: state.StreamTrue,
            streamOptionsNonNull: state.StreamOptionsNonNull,
            toolsCount: state.ToolsCount,
            functionsCount: state.FunctionsCount,
            messages: messages,
            lossyEffects: state.LossyEffects)
        {
            ReasoningEffortRequested = state.ReasoningEffortRequested,
            ParallelToolCalls = state.ParallelToolCalls,
            StructuredOutputRequested = state.StructuredOutputRequested,
            FallbackVision = state.HasImage || state.FallbackVision,
            EffectiveToolCount = effectiveToolCount,
        };
    }

    private static void AddLossyEffect(ref ScanState state, string effect)
    {
        state.LossyEffects ??= [];
        state.LossyEffects.Add(effect);
    }

    private static void AddMessageFact(ref ScanState state, OpenAiChatRequestFacts.MessageFact fact)
    {
        if (state.MessageCapacity == 0)
        {
            state.MessageCapacity = 8;
            state.MessageRent = ArrayPool<OpenAiChatRequestFacts.MessageFact>.Shared.Rent(state.MessageCapacity);
        }
        else if (state.MessageCount == state.MessageRent!.Length)
        {
            int largerCapacity = state.MessageRent.Length * 2;
            OpenAiChatRequestFacts.MessageFact[] larger = ArrayPool<OpenAiChatRequestFacts.MessageFact>.Shared.Rent(largerCapacity);
            state.MessageRent.AsSpan(0, state.MessageCount).CopyTo(larger);
            ArrayPool<OpenAiChatRequestFacts.MessageFact>.Shared.Return(state.MessageRent, clearArray: false);
            state.MessageRent = larger;
            state.MessageCapacity = largerCapacity;
        }

        state.MessageRent[state.MessageCount++] = fact;
    }
}
