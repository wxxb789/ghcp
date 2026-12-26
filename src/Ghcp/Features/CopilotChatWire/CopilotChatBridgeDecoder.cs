using System.Text;
using System.Text.Json;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;
using static Ghcp.Features.CopilotChatWire.CopilotChatResponseFields;

namespace Ghcp.Features.CopilotChatWire;

/// <summary>
/// The strict bridge Chat decode entry: refusal and phase parsing plus the wire-shape validation the
/// reference Chat -> Responses translator performs. The 0007a decoders are untouched.
/// </summary>
public static partial class CopilotChatBridgeDecoder
{
    public const int MaxToolCalls = 1024;
    public const int DefaultMaxOutputChars = 2_000_000;

    public static ConversationResponse Decode(
        ReadOnlyMemory<byte> body,
        Action<string>? addEffect = null,
        int maxOutputChars = DefaultMaxOutputChars,
        string? requestModel = null,
        TimeProvider? timeProvider = null)
    {
        ReadOnlyMemory<byte> payload = body.Span.StartsWith("\uFEFF"u8) ? body[3..] : body;
        payload = EnsureValidUtf8(payload);
        JsonRewriteParseResult parsed;
        try
        {
            parsed = JsonRewriteParser.Parse(payload, rejectDuplicateKeys: false);
        }
        catch (JsonException)
        {
            throw new ProxyErrorException(ProxyError.Internal("Invalid upstream Chat Completions response."));
        }

        if (!parsed.Success)
        {
            throw new ProxyErrorException(ProxyError.Internal("Invalid upstream Chat Completions response."));
        }

        var state = new BridgeState(addEffect, maxOutputChars, _ => { }, emitStreamEvents: false, timeProvider)
        {
            Model = requestModel ?? string.Empty,
        };
        JsonRewriteNode root = parsed.Root!;
        if (root.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            throw Invalid(root, "Upstream Chat Completions chunk is not an object.", "invalid_upstream_response");
        }

        state.HandleChunk(root);
        return state.BuildResponse();
    }

    internal static ProxyErrorException Invalid(JsonRewriteNode? node, string message, string kind) =>
        new(new ProxyError(ProxyErrorKind.TranslationFailure, 502, message, Code: kind));

    internal static ProxyErrorException Invalid(string message, string kind) =>
        new(new ProxyError(ProxyErrorKind.TranslationFailure, 502, message, Code: kind));

    internal sealed class BridgeLane
    {
        public int Key { get; init; }

        public int UpstreamIndex { get; init; }

        public string? UpstreamId { get; set; }

        public string? Name { get; set; }

        public StringBuilder Arguments { get; } = new();

        public int EmittedLength { get; set; }

        public bool Opened { get; set; }

        public int OpenSequence { get; set; } = -1;

        public string ArgumentsText => Arguments.ToString();
    }

    internal sealed class MessagePartAccumulator
    {
        public bool Refusal { get; init; }

        public int ContentIndex { get; init; }

        public StringBuilder Text { get; } = new();

        public string TextValue => Text.ToString();
    }

    internal sealed class BridgeState
    {
        private readonly Action<string>? _addEffect;
        private readonly Action<ConversationStreamEvent> _emit;
        private readonly int _maxOutputChars;
        private readonly bool _emitStreamEvents;
        private readonly long _initialCreatedAt;
        private readonly Dictionary<int, BridgeLane> _lanesByIndex = [];
        private readonly Dictionary<string, int> _toolCallIds = new(StringComparer.Ordinal);
        private readonly List<BridgeLane> _lanes = [];
        private bool _responseCreated;
        private bool _reasoningReported;
        private string? _finishReason;
        private ConversationTokenUsage? _usage;
        private int _nextLaneKey;
        private int _openSequence;
        private int _outputChars;
        private int? _choiceIndex;
        private bool? _streamMode;

        public BridgeState(
            Action<string>? addEffect,
            int maxOutputChars,
            Action<ConversationStreamEvent> emit,
            bool emitStreamEvents,
            TimeProvider? timeProvider = null)
        {
            _addEffect = addEffect;
            _maxOutputChars = maxOutputChars;
            _emit = emit;
            _emitStreamEvents = emitStreamEvents;
            _initialCreatedAt = (timeProvider ?? TimeProvider.System).GetUtcNow().ToUnixTimeSeconds();
            CreatedAt = _initialCreatedAt;
        }

        public long CreatedAt { get; set; }

        public string Model { get; set; } = string.Empty;

        public string? Phase { get; private set; }

        public List<MessagePartAccumulator> MessageParts { get; } = [];

        public IReadOnlyList<BridgeLane> Lanes => _lanes;

        public IReadOnlyList<BridgeLane> UnopenedLanes => [.. _lanes.Where(static lane => !lane.Opened)];

        public bool ResponseCreated => _responseCreated;

        public string? FinishReason => _finishReason;

        public ConversationTokenUsage? Usage => _usage;

        public void HandleChunk(JsonRewriteNode chunk)
        {
            if (chunk.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                throw Invalid("Upstream Chat Completions chunk is not an object.", "invalid_upstream_response");
            }

            string? upstreamError = ReadUpstreamError(chunk);
            if (upstreamError is not null)
            {
                throw Invalid(upstreamError, "upstream_chat_error");
            }

            JsonRewriteNode? choices = chunk.FindProperty("choices");
            if (choices is not { Kind: JsonRewriteNodeKind.Array })
            {
                throw Invalid("Upstream Chat Completions response has no choices array.", "missing_upstream_choices");
            }

            if (choices.Elements!.Count > 1)
            {
                throw Invalid("Upstream Chat Completions response contained multiple choices.", "multiple_upstream_choices");
            }

            UpdateEnvelope(chunk);
            ConversationTokenUsage? parsedUsage = ParseUsage(chunk.FindProperty("usage"));
            if (parsedUsage is { } usage)
            {
                _usage = usage;
            }

            if (choices.Elements.Count == 0)
            {
                return;
            }

            JsonRewriteNode choice = choices.Elements[0];
            if (choice.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                throw Invalid("Upstream Chat Completions choice is invalid.", "invalid_upstream_choice");
            }

            bool hasMessage = Own(choice, "message");
            bool hasDelta = Own(choice, "delta");
            if (!hasMessage && !hasDelta)
            {
                throw Invalid("Upstream Chat Completions choice has neither message nor delta.", "invalid_upstream_choice");
            }

            if (hasMessage && hasDelta)
            {
                throw Invalid(
                    "Upstream Chat Completions choice contains conflicting message and delta fields.",
                    "conflicting_upstream_choice");
            }

            bool isNonStreaming = hasMessage;
            if (_streamMode is null)
            {
                _streamMode = !isNonStreaming;
            }
            else if (_streamMode == false || _streamMode == isNonStreaming)
            {
                throw Invalid("Upstream Chat Completions changed response mode mid-stream.", "conflicting_upstream_mode");
            }

            UpdateChoiceIndex(choice);
            EnsureResponseCreated();
            string? finishReason = ReadFinishReason(choice, isNonStreaming);
            JsonRewriteNode? payload = choice.FindProperty(isNonStreaming ? "message" : "delta");
            if (payload is not { Kind: JsonRewriteNodeKind.ObjectValue })
            {
                throw isNonStreaming
                    ? Invalid("Upstream Chat Completions message is invalid.", "invalid_upstream_message")
                    : Invalid("Upstream Chat Completions delta is invalid.", "invalid_upstream_delta");
            }

            ProcessMessage(payload, !isNonStreaming);
            if (finishReason is not null)
            {
                SetFinishReason(finishReason);
            }
        }

        public ConversationResponse BuildResponse()
        {
            if (_finishReason is null)
            {
                throw Invalid(
                    "Upstream Chat Completions stream ended before a finish reason was observed.",
                    "upstream_stream_eof");
            }

            (ConversationStopReason stop, string? errorMessage, string? errorKind) = MapFinish(_finishReason);
            if (errorKind is not null)
            {
                throw Invalid(errorMessage!, errorKind);
            }

            var parts = new List<ConversationPart>();
            foreach (MessagePartAccumulator part in MessageParts)
            {
                parts.Add(part.Refusal
                    ? new ConversationPart.RefusalPart(ConversationText.FromOwned(part.TextValue))
                    : new ConversationPart.TextPart(ConversationText.FromOwned(part.TextValue)));
            }

            IReadOnlyList<BridgeLane> orderedLanes = [.. _lanes
                .Where(static lane => lane.OpenSequence >= 0)
                .OrderBy(static lane => lane.OpenSequence)
                .Concat(_lanes.Where(static lane => lane.OpenSequence < 0))];
            foreach (BridgeLane lane in orderedLanes)
            {
                parts.Add(new ConversationPart.ToolCallPart(
                    lane.UpstreamId is null ? default : ConversationText.FromOwned(lane.UpstreamId),
                    lane.Name is null ? default : ConversationText.FromOwned(lane.Name),
                    default)
                {
                    ArgumentsText = ConversationText.FromOwned(lane.ArgumentsText),
                });
            }

            return new ConversationResponse(
                default,
                ConversationText.FromOwned(Model),
                [.. parts],
                stop,
                _usage ?? default)
            {
                Created = CreatedAt,
                Phase = Phase is null ? null : ConversationText.FromOwned(Phase),
            };
        }

        public void EmitResponseStarted()
        {
            if (!_responseCreated)
            {
                EnsureResponseCreated();
            }
        }

        private void EnsureResponseCreated()
        {
            if (_responseCreated)
            {
                return;
            }

            _responseCreated = true;
            Emit(new ConversationStreamEvent.ResponseStartedEvent(
                default,
                Model.Length == 0 ? default : ConversationText.FromOwned(Model))
            {
                Created = CreatedAt,
            });
        }

        private void UpdateEnvelope(JsonRewriteNode chunk)
        {
            if (Own(chunk, "created"))
            {
                JsonRewriteNode created = chunk.FindProperty("created")!;
                if (created.Kind != JsonRewriteNodeKind.Number || !created.TryGetNumber(out double createdValue)
                    || !double.IsFinite(createdValue))
                {
                    throw Invalid("Upstream Chat Completions field \"created\" is invalid.", "invalid_created");
                }

                if (!_responseCreated)
                {
                    CreatedAt = (long)Math.Floor(createdValue);
                }
            }

            string? model = ReadOptionalString(chunk, "model");
            if (model is not null && _responseCreated && model != Model)
            {
                throw Invalid("Upstream Chat Completions changed model mid-stream.", "conflicting_upstream_model");
            }

            if (model is not null && !_responseCreated)
            {
                Model = model;
            }
        }

        private void UpdateChoiceIndex(JsonRewriteNode choice)
        {
            JsonRewriteNode? indexNode = choice.FindProperty("index");
            if (indexNode is not { Kind: JsonRewriteNodeKind.Number } || !indexNode.TryGetNumber(out double index)
                || !double.IsFinite(index) || index != Math.Floor(index) || index < 0)
            {
                throw Invalid("Upstream Chat Completions choice index is invalid.", "unknown_upstream_choice");
            }

            if (index != 0)
            {
                throw Invalid("Upstream Chat Completions returned an unknown choice index.", "unknown_upstream_choice");
            }

            if (_choiceIndex is not null && _choiceIndex != index)
            {
                throw Invalid("Upstream Chat Completions changed choice index mid-stream.", "conflicting_upstream_choice");
            }

            _choiceIndex = 0;
        }

        private static string? ReadFinishReason(JsonRewriteNode choice, bool isNonStreaming)
        {
            if (!Own(choice, "finish_reason"))
            {
                return isNonStreaming
                    ? throw Invalid("Upstream Chat Completions response omitted finish_reason.", "missing_finish_reason")
                    : null;
            }

            JsonRewriteNode? value = choice.FindProperty("finish_reason");
            if (value is null || value.Kind == JsonRewriteNodeKind.Null)
            {
                return isNonStreaming
                    ? throw Invalid("Upstream Chat Completions response omitted finish_reason.", "missing_finish_reason")
                    : null;
            }

            string? text = value.Kind == JsonRewriteNodeKind.StringValue ? StringValue(value) : null;
            if (string.IsNullOrEmpty(text))
            {
                throw Invalid("Upstream Chat Completions finish_reason is invalid.", "invalid_finish_reason");
            }

            return text;
        }

        private void SetFinishReason(string reason)
        {
            if (_finishReason is not null && _finishReason != reason)
            {
                throw Invalid(
                    "Upstream Chat Completions returned conflicting finish reasons.",
                    "conflicting_finish_reason");
            }

            _finishReason = reason;
        }

        private void ProcessMessage(JsonRewriteNode message, bool isStreaming)
        {
            if (Own(message, "phase"))
            {
                ProcessMessagePhase(message.FindProperty("phase"));
            }

            if (Own(message, "content"))
            {
                ProcessContent(message.FindProperty("content"));
            }

            if (Own(message, "refusal"))
            {
                ProcessRefusal(message.FindProperty("refusal"));
            }

            ProcessReasoning(message);
            if (Own(message, "tool_calls"))
            {
                ProcessToolCalls(message.FindProperty("tool_calls"), isStreaming);
            }
        }

        private void ProcessMessagePhase(JsonRewriteNode? value)
        {
            if (value is null || value.Kind == JsonRewriteNodeKind.Null)
            {
                return;
            }

            string? phase = value.Kind == JsonRewriteNodeKind.StringValue ? StringValue(value) : null;
            if (phase is not ("commentary" or "final_answer"))
            {
                throw Invalid("Upstream Chat Completions message phase is invalid.", "invalid_upstream_phase");
            }

            if (Phase is not null && Phase != phase)
            {
                throw Invalid(
                    "Upstream Chat Completions returned conflicting message phases.",
                    "conflicting_upstream_phase");
            }

            Phase = phase;
            Emit(new ConversationStreamEvent.PhaseChangedEvent(ConversationText.FromOwned(phase)));
        }

        private void ProcessContent(JsonRewriteNode? content)
        {
            if (content is null || content.Kind == JsonRewriteNodeKind.Null)
            {
                return;
            }

            if (content.Kind == JsonRewriteNodeKind.StringValue)
            {
                AppendMessageDelta(false, StringValue(content) ?? string.Empty);
                return;
            }

            if (content.Kind != JsonRewriteNodeKind.Array)
            {
                throw Invalid("Upstream Chat Completions content is invalid.", "invalid_upstream_content");
            }

            foreach (JsonRewriteNode part in content.Elements!)
            {
                if (part.Kind != JsonRewriteNodeKind.ObjectValue)
                {
                    throw Invalid("Upstream Chat Completions content part is invalid.", "invalid_upstream_content");
                }

                string? type = StringValue(part.FindProperty("type"));
                if (type == "text" && part.FindProperty("text") is { Kind: JsonRewriteNodeKind.StringValue } text)
                {
                    AppendMessageDelta(false, StringValue(text) ?? string.Empty);
                    continue;
                }

                if (type == "refusal" && part.FindProperty("refusal") is { Kind: JsonRewriteNodeKind.StringValue } refusal)
                {
                    AppendMessageDelta(true, StringValue(refusal) ?? string.Empty);
                    continue;
                }

                throw Invalid("Upstream Chat Completions content part is unsupported.", "unsupported_upstream_content");
            }
        }

        private void ProcessRefusal(JsonRewriteNode? value)
        {
            if (value is null || value.Kind == JsonRewriteNodeKind.Null)
            {
                return;
            }

            if (value.Kind != JsonRewriteNodeKind.StringValue)
            {
                throw Invalid("Upstream Chat Completions refusal is invalid.", "invalid_upstream_refusal");
            }

            AppendMessageDelta(true, StringValue(value) ?? string.Empty);
        }

        private void AppendMessageDelta(bool refusal, string value)
        {
            if (value.Length == 0)
            {
                return;
            }

            Reserve(value.Length);
            MessagePartAccumulator? part = MessageParts.Find(candidate => candidate.Refusal == refusal);
            if (part is null)
            {
                part = new MessagePartAccumulator { Refusal = refusal, ContentIndex = MessageParts.Count };
                MessageParts.Add(part);
                Emit(new ConversationStreamEvent.PartStartedEvent(
                    part.ContentIndex,
                    refusal ? ConversationStreamPartKind.Refusal : ConversationStreamPartKind.Text));
            }

            part.Text.Append(value);
            Emit(refusal
                ? new ConversationStreamEvent.RefusalDeltaEvent(part.ContentIndex, ConversationText.FromOwned(value))
                : new ConversationStreamEvent.TextDeltaEvent(part.ContentIndex, ConversationText.FromOwned(value)));
        }

        private void ProcessReasoning(JsonRewriteNode message)
        {
            if (_reasoningReported)
            {
                return;
            }

            bool hasReasoning = false;
            foreach (string key in new[] { "reasoning_text", "reasoning_content", "reasoning_opaque", "encrypted_content" })
            {
                JsonRewriteNode? value = message.FindProperty(key);
                if (value is null || value.Kind == JsonRewriteNodeKind.Null)
                {
                    continue;
                }

                if (value.Kind == JsonRewriteNodeKind.StringValue && StringValue(value)!.Length == 0)
                {
                    continue;
                }

                hasReasoning = true;
                break;
            }

            if (!hasReasoning)
            {
                return;
            }

            _reasoningReported = true;
            _addEffect?.Invoke("lossy_reasoning_omitted");
        }

        private void ProcessToolCalls(JsonRewriteNode? value, bool isStreaming)
        {
            if (value is null || value.Kind == JsonRewriteNodeKind.Null)
            {
                return;
            }

            if (value.Kind != JsonRewriteNodeKind.Array)
            {
                throw Invalid("Upstream Chat Completions tool_calls is invalid.", "invalid_upstream_tool_calls");
            }

            var seenIndices = new HashSet<int>();
            for (int ordinal = 0; ordinal < value.Elements!.Count; ordinal++)
            {
                JsonRewriteNode rawToolCall = value.Elements[ordinal];
                if (rawToolCall.Kind != JsonRewriteNodeKind.ObjectValue)
                {
                    throw Invalid("Upstream Chat Completions tool call is invalid.", "invalid_upstream_tool_call");
                }

                int index;
                if (Own(rawToolCall, "index"))
                {
                    JsonRewriteNode indexNode = rawToolCall.FindProperty("index")!;
                    if (indexNode.Kind != JsonRewriteNodeKind.Number || !indexNode.TryGetNumber(out double rawIndex)
                        || !double.IsFinite(rawIndex) || rawIndex != Math.Floor(rawIndex) || rawIndex < 0)
                    {
                        throw Invalid("Upstream Chat Completions tool call index is invalid.", "invalid_upstream_tool_call");
                    }

                    index = (int)rawIndex;
                }
                else if (!isStreaming)
                {
                    index = ordinal;
                }
                else
                {
                    throw Invalid("Upstream Chat Completions tool call index is invalid.", "invalid_upstream_tool_call");
                }

                if (!seenIndices.Add(index))
                {
                    throw Invalid(
                        "Upstream Chat Completions contained duplicate tool call indices.",
                        "conflicting_upstream_tool_call");
                }

                if (!_lanesByIndex.TryGetValue(index, out BridgeLane? lane))
                {
                    if (_lanesByIndex.Count >= MaxToolCalls)
                    {
                        throw Invalid(
                            "Upstream Chat Completions returned too many tool calls.",
                            "upstream_output_too_large");
                    }

                    lane = new BridgeLane { Key = _nextLaneKey++, UpstreamIndex = index };
                    _lanesByIndex[index] = lane;
                    _lanes.Add(lane);
                }

                string? id = ReadOptionalString(rawToolCall, "id");
                if (id is not null)
                {
                    if (lane.UpstreamId is not null && lane.UpstreamId != id)
                    {
                        throw Invalid(
                            "Upstream Chat Completions returned conflicting tool call IDs.",
                            "conflicting_upstream_tool_call");
                    }

                    if (_toolCallIds.TryGetValue(id, out int existingIndex) && existingIndex != index)
                    {
                        throw Invalid(
                            "Upstream Chat Completions returned duplicate tool call IDs.",
                            "conflicting_upstream_tool_call");
                    }

                    if (lane.UpstreamId is null)
                    {
                        Reserve(id.Length);
                    }

                    _toolCallIds[id] = index;
                    lane.UpstreamId = id;
                }

                if (Own(rawToolCall, "function"))
                {
                    JsonRewriteNode? functionValue = rawToolCall.FindProperty("function");
                    if (functionValue is not { Kind: JsonRewriteNodeKind.ObjectValue })
                    {
                        throw Invalid("Upstream Chat Completions tool function is invalid.", "invalid_upstream_tool_call");
                    }

                    string? name = ReadOptionalString(functionValue, "name");
                    if (name is not null)
                    {
                        if (lane.Name is not null && lane.Name != name)
                        {
                            throw Invalid(
                                "Upstream Chat Completions returned conflicting tool names.",
                                "conflicting_upstream_tool_call");
                        }

                        if (lane.Name is null)
                        {
                            Reserve(name.Length);
                        }

                        lane.Name = name;
                    }

                    if (Own(functionValue, "arguments"))
                    {
                        JsonRewriteNode? argumentsValue = functionValue.FindProperty("arguments");
                        if (argumentsValue is not { Kind: JsonRewriteNodeKind.StringValue })
                        {
                            throw Invalid(
                                "Upstream Chat Completions tool arguments are invalid.",
                                "invalid_upstream_tool_arguments");
                        }

                        string fragment = StringValue(argumentsValue) ?? string.Empty;
                        if (fragment.Length > 0)
                        {
                            Reserve(fragment.Length);
                            lane.Arguments.Append(fragment);
                        }
                    }
                }

                OpenToolIfReady(lane);
            }
        }

        private void OpenToolIfReady(BridgeLane lane)
        {
            if (string.IsNullOrEmpty(lane.Name) || string.IsNullOrEmpty(lane.UpstreamId))
            {
                return;
            }

            if (!lane.Opened)
            {
                lane.Opened = true;
                lane.OpenSequence = _openSequence++;
                Emit(new ConversationStreamEvent.PartStartedEvent(
                    lane.Key,
                    ConversationStreamPartKind.ToolCall,
                    ConversationText.FromOwned(lane.UpstreamId),
                    ConversationText.FromOwned(lane.Name)));
                if (lane.Arguments.Length > 0)
                {
                    Emit(new ConversationStreamEvent.ToolArgumentsDeltaEvent(
                        lane.Key,
                        ConversationText.FromOwned(lane.ArgumentsText)));
                    lane.EmittedLength = lane.Arguments.Length;
                }

                return;
            }

            if (lane.Arguments.Length > lane.EmittedLength)
            {
                string delta = lane.Arguments.ToString(lane.EmittedLength, lane.Arguments.Length - lane.EmittedLength);
                lane.EmittedLength = lane.Arguments.Length;
                Emit(new ConversationStreamEvent.ToolArgumentsDeltaEvent(
                    lane.Key,
                    ConversationText.FromOwned(delta)));
            }
        }

        private void Reserve(int length)
        {
            if (_outputChars + length > _maxOutputChars)
            {
                throw Invalid(
                    "Upstream Chat Completions exceeded the buffered output limit.",
                    "upstream_output_too_large");
            }

            _outputChars += length;
        }

        private void Emit(ConversationStreamEvent item)
        {
            if (_emitStreamEvents)
            {
                _emit(item);
            }
        }

        public static (ConversationStopReason Stop, string? ErrorMessage, string? ErrorKind) MapFinish(string reason) =>
            reason switch
            {
                "stop" => (ConversationStopReason.EndTurn, null, null),
                "tool_calls" => (ConversationStopReason.ToolUse, null, null),
                "length" => (ConversationStopReason.MaxTokens, null, null),
                "content_filter" => (ConversationStopReason.ContentFilter, null, null),
                "error" => (ConversationStopReason.Failed,
                    "Upstream Chat Completions returned an error finish reason.", "upstream_chat_error"),
                _ => (ConversationStopReason.Unmapped,
                    "Upstream Chat Completions returned an unsupported finish reason.", "unknown_finish_reason"),
            };

        private static bool Own(JsonRewriteNode node, string property) =>
            node.Kind == JsonRewriteNodeKind.ObjectValue && node.FindPropertyEntry(property) is not null;

        private static string? StringValue(JsonRewriteNode? node) =>
            node is { Kind: JsonRewriteNodeKind.StringValue } && node.TryGetString(out string? text) ? text : null;

        private static string? ReadOptionalString(JsonRewriteNode record, string key)
        {
            if (!Own(record, key))
            {
                return null;
            }

            JsonRewriteNode value = record.FindProperty(key)!;
            if (value.Kind == JsonRewriteNodeKind.Null)
            {
                return null;
            }

            string? text = value.Kind == JsonRewriteNodeKind.StringValue ? StringValue(value) : null;
            if (string.IsNullOrEmpty(text))
            {
                throw Invalid($"Upstream Chat Completions field \"{key}\" is invalid.", $"invalid_{key}");
            }

            return text;
        }

        private static string? ReadUpstreamError(JsonRewriteNode chunk)
        {
            string? type = StringValue(chunk.FindProperty("type"));
            if (type == "error")
            {
                JsonRewriteNode? error = chunk.FindProperty("error");
                if (error is { Kind: JsonRewriteNodeKind.ObjectValue } && error.FindProperty("message") is { } messageNode
                    && messageNode.Kind == JsonRewriteNodeKind.StringValue)
                {
                    return Sanitize(StringValue(messageNode) ?? string.Empty);
                }

                if (chunk.FindProperty("message") is { Kind: JsonRewriteNodeKind.StringValue } chunkMessage)
                {
                    return Sanitize(StringValue(chunkMessage) ?? string.Empty);
                }

                return "Upstream Chat Completions returned an error frame.";
            }

            if (!Own(chunk, "error"))
            {
                return null;
            }

            JsonRewriteNode? errorValue = chunk.FindProperty("error");
            if (errorValue is { Kind: JsonRewriteNodeKind.ObjectValue } && errorValue.FindProperty("message") is { } msg
                && msg.Kind == JsonRewriteNodeKind.StringValue)
            {
                return Sanitize(StringValue(msg) ?? string.Empty);
            }

            return "Upstream Chat Completions returned an error frame.";
        }

        private static string Sanitize(string value)
        {
            string message = SubagentMarkerText.TrimStartJs(SubagentMarkerText.TrimEndJs(value));
            if (message.Length == 0 || message.Length > 240
                || message.Contains('{') || message.Contains('}') || message.Contains('[') || message.Contains(']'))
            {
                return "Upstream Chat Completions returned an error frame.";
            }

            return message;
        }

        private static ConversationTokenUsage? ParseUsage(JsonRewriteNode? value)
        {
            if (value is null || value.Kind == JsonRewriteNodeKind.Null)
            {
                return null;
            }

            if (value.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                throw Invalid("Upstream Chat Completions usage is invalid.", "invalid_upstream_usage");
            }

            double? prompt = ReadNullableFiniteNumber(value, "prompt_tokens");
            double? completion = ReadNullableFiniteNumber(value, "completion_tokens");
            double? total = ReadNullableFiniteNumber(value, "total_tokens");
            double? cached = null;
            JsonRewriteNode? promptDetails = value.FindProperty("prompt_tokens_details");
            if (promptDetails is not null && promptDetails.Kind != JsonRewriteNodeKind.Null)
            {
                if (promptDetails.Kind != JsonRewriteNodeKind.ObjectValue)
                {
                    throw Invalid("Upstream Chat Completions prompt token details are invalid.", "invalid_upstream_usage");
                }

                cached = ReadNullableFiniteNumber(promptDetails, "cached_tokens");
            }

            double? reasoning = null;
            JsonRewriteNode? completionDetails = value.FindProperty("completion_tokens_details");
            if (completionDetails is not null && completionDetails.Kind != JsonRewriteNodeKind.Null)
            {
                if (completionDetails.Kind != JsonRewriteNodeKind.ObjectValue)
                {
                    throw Invalid("Upstream Chat Completions completion token details are invalid.", "invalid_upstream_usage");
                }

                reasoning = ReadNullableFiniteNumber(completionDetails, "reasoning_tokens");
            }

            if (prompt is null || total is null)
            {
                return null;
            }

            return new ConversationTokenUsage(
                InputTokens: prompt,
                OutputTokens: completion,
                CacheReadInputTokens: cached,
                ReasoningTokens: reasoning,
                TotalTokens: total);
        }

        private static double? ReadNullableFiniteNumber(JsonRewriteNode record, string key)
        {
            if (!Own(record, key))
            {
                return null;
            }

            JsonRewriteNode value = record.FindProperty(key)!;
            if (value.Kind == JsonRewriteNodeKind.Null)
            {
                return null;
            }

            if (value.Kind != JsonRewriteNodeKind.Number || !value.TryGetNumber(out double number)
                || !double.IsFinite(number))
            {
                throw Invalid($"Upstream Chat Completions field \"{key}\" is invalid.", $"invalid_{key}");
            }

            return number;
        }
    }
}
