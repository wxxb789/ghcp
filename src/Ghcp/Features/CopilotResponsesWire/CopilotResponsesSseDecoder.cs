using System.Buffers;
using System.IO.Pipelines;
using System.Net.Sockets;
using System.Text.Json;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Sse;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.CopilotResponsesWire;

/// <summary>
/// Per-stream Responses SSE translation (ghc-proxy `responses-stream-translator.ts`): a stateful
/// content-block machine over `output_index`, function-call lanes with the whitespace guard, and the
/// protocol's terminal rules (a failed stream closes nothing).
/// </summary>
public sealed partial class CopilotResponsesSseDecoder
{
    public const string ThinkingText = CopilotResponsesResponseDecoder.ThinkingText;

    public const string StreamEndedMessage = "Responses stream ended without completion";

    public const string MalformedFrameMessage = "Responses stream carried a frame whose data was not JSON.";

    public const string MalformedShapeMessage = "Responses stream carried a frame whose shape was unexpected.";

    public const string FailedDefaultMessage = "The response failed due to an unknown error.";

    public const string ErrorDefaultMessage = "An unexpected error occurred during streaming.";

    public const string ReopenMessage = "Cannot reopen a completed tool call block.";

    private readonly Dictionary<int, ToolLane> _lanes = [];
    private static readonly JsonReaderOptions ReaderOptions = new() { MaxDepth = 1024 };
    private readonly ClientProtocol _client;
    private readonly HashSet<int> _blocksWithDelta = [];
    private readonly HashSet<string> _summaryPartsWithDelta = [];
    private string? _activeScalarKey;
    private int? _activeScalarIndex;
    private int _nextBlockIndex;
    private bool _completed;
    private bool _terminal;
    private bool _responseFailed;
    private bool _streamEof;

    public CopilotResponsesSseDecoder(ClientProtocol client = ClientProtocol.AnthropicMessages)
    {
        JsonParseObserver.IrDecode();
        _client = client;
    }

    /// <summary>True once a terminal event ended the translation: the driver stops reading frames.</summary>
    public bool IsCompleted => _completed;

    /// <summary>
    /// True when the terminal state came from the protocol's own end (`response.completed`,
    /// `response.incomplete`) or from a clean end of stream, so the final flush may ignore the
    /// upstream deadline. A failure frame keeps the deadline-supervised flush.
    /// </summary>
    public bool CleanTerminal { get; private set; }

    /// <summary>The Responses terminal classification observed on this upstream stream.</summary>
    public PatchTerminal Terminal =>
        _responseFailed ? PatchTerminal.ResponseFailed
        : _streamEof ? PatchTerminal.ResponseStreamEof
        : PatchTerminal.None;

    /// <summary>Consumes one borrowed frame. False means no further frames are wanted.</summary>
    public bool DecodeFrame(string? eventName, ReadOnlyMemory<byte> data, Action<ConversationStreamEvent> emit)
    {
        if (_terminal)
        {
            return false;
        }

        if (string.Equals(eventName, "ping", StringComparison.Ordinal))
        {
            emit(new ConversationStreamEvent.KeepAliveEvent());
            return true;
        }

        if (data.IsEmpty)
        {
            // The reference skips a frame with no data before parsing it.
            return true;
        }

        // The reference wraps the whole chunk translation, JSON.parse included, in the strategy's
        // catch, so every malformed or wrongly shaped frame becomes one error frame. Guarding only
        // the handlers that read arrays or throw on their own left the envelope and usage reads
        // outside the conversion, and an exception escaping here aborts the response instead.
        ConversationJson frame = ConversationJson.BorrowFrame(data);
        try
        {
            ValidateFrame(frame);
            return Dispatch(frame, emit);
        }
        catch (ResponsesShapeException)
        {
            return Fail(MalformedShapeMessage, emit);
        }
        catch (JsonException)
        {
            return Fail(MalformedFrameMessage, emit);
        }
        catch (ResponsesReopenException exception)
        {
            // The guard's reopen transition: the reference's throw carries its own text.
            return Fail(exception.Message, emit);
        }
    }

    /// <summary>
    /// Parses the whole frame once before any handler reads a field, so a syntax error anywhere in
    /// `data` fails regardless of key order (the reference's <c>JSON.parse</c> covers the chunk). A
    /// JSON <c>null</c> root is the shape the reference rejects with a <c>TypeError</c>.
    /// </summary>
    private static void ValidateFrame(ConversationJson frame)
    {
        var reader = new Utf8JsonReader(frame.Span, ReaderOptions);
        if (!reader.Read())
        {
            throw new JsonException("The frame carried no JSON value.");
        }

        if (reader.TokenType == JsonTokenType.Null)
        {
            throw ResponsesShapeException.Unexpected();
        }

        reader.Skip();
        if (reader.Read())
        {
            throw new JsonException("The frame carried more than one JSON value.");
        }
    }

    private bool Dispatch(ConversationJson frame, Action<ConversationStreamEvent> emit) =>
        CopilotResponsesResponseDecoder.ReadString(frame, "type"u8) switch
        {
            "response.created" => HandleResponseCreated(frame, emit),
            "response.output_item.added" => HandleOutputItemAdded(frame, emit),
            "response.output_item.done" => HandleOutputItemDone(frame, emit),
            "response.output_text.delta" => HandleOutputTextDelta(frame, emit),
            "response.output_text.done" => HandleOutputTextDone(frame, emit),
            "response.reasoning_summary_text.delta" => HandleSummaryDelta(frame, emit),
            "response.reasoning_summary_text.done" => HandleSummaryDone(frame, emit),
            "response.refusal.delta" when _client == ClientProtocol.OpenAiChat => HandleRefusalDelta(frame, emit),
            "response.refusal.done" when _client == ClientProtocol.OpenAiChat => HandleRefusalDone(frame, emit),
            "response.function_call_arguments.delta" => HandleArgumentsDelta(frame, emit),
            "response.function_call_arguments.done" => HandleArgumentsDone(frame, emit),
            "response.completed" or "response.incomplete" => HandleCompleted(frame, emit),
            "response.failed" => HandleFailed(frame, emit),
            "error" => Fail(FieldText(frame, "message"u8) is { IsEmpty: false } message
                ? message.Decode()
                : ErrorDefaultMessage, emit),
            _ => true,
        };

    /// <summary>Finalizes on the upstream's end of stream: a stream with no terminal event fails.</summary>
    public void Complete(Action<ConversationStreamEvent> emit)
    {
        if (_terminal)
        {
            return;
        }

        if (_completed)
        {
            _terminal = true;
            return;
        }

        _completed = true;
        _terminal = true;
        CleanTerminal = true;
        _streamEof = true;
        emit(new ConversationStreamEvent.StreamFailedEvent(TranslationFailure(StreamEndedMessage)));
    }

    private static ProxyError TranslationFailure(string message) => new(ProxyErrorKind.TranslationFailure, 502, message);

    /// <summary>
    /// A malformed frame or a rejected state transition: one failure frame, nothing else. The
    /// reference's translator throw reaches the strategy's catch and becomes exactly this event, so
    /// the decoder owns the conversion instead of letting it abort the response.
    /// </summary>
    private bool Fail(string message, Action<ConversationStreamEvent> emit)
    {
        _terminal = true;
        _completed = true;
        emit(new ConversationStreamEvent.StreamFailedEvent(TranslationFailure(message)));
        return false;
    }

    private bool HandleResponseCreated(ConversationJson frame, Action<ConversationStreamEvent> emit)
    {
        ConversationJson response = Field(frame, "response"u8);
        ConversationText id = CopilotResponsesResponseDecoder.ReadTextField(response, "id"u8) ?? default;
        ConversationText model = CopilotResponsesResponseDecoder.ReadTextField(response, "model"u8) ?? default;
        var (_, usage) = CopilotResponsesResponseDecoder.MapTerminal(response, _client);
        ConversationTokenUsage? provisional;
        if (_client == ClientProtocol.OpenAiChat)
        {
            bool hasUsage = usage.InputTokens is not null
                || usage.OutputTokens is not null
                || usage.CacheReadInputTokens is not null
                || usage.CacheCreationInputTokens is not null
                || usage.ReasoningTokens is not null
                || usage.TotalTokens is not null;
            provisional = hasUsage ? usage : null;
        }
        else
        {
            provisional = new ConversationTokenUsage(
                InputTokens: usage.InputTokens ?? 0,
                CacheReadInputTokens: usage.CacheReadInputTokens ?? 0)
            {
                // `message_start` always reports the cache-read field, 0 when the upstream omitted it.
                CacheReadInputTokensPresent = true,
            };
        }

        emit(new ConversationStreamEvent.ResponseStartedEvent(id, model, provisional));
        return true;
    }

    private bool HandleOutputItemAdded(ConversationJson frame, Action<ConversationStreamEvent> emit)
    {
        ConversationJson item = Field(frame, "item"u8);
        if (!string.Equals(
            CopilotResponsesResponseDecoder.ReadString(item, "type"u8), "function_call", StringComparison.Ordinal))
        {
            return true;
        }

        int outputIndex = Index(frame, "output_index"u8);
        int blockIndex = OpenToolBlock(outputIndex, item, emit);
        if (CopilotResponsesResponseDecoder.ReadTextField(item, "arguments"u8) is { IsEmpty: false } arguments)
        {
            emit(new ConversationStreamEvent.ToolArgumentsDeltaEvent(blockIndex, arguments));
            _blocksWithDelta.Add(blockIndex);
        }

        return true;
    }

    private bool HandleOutputItemDone(ConversationJson frame, Action<ConversationStreamEvent> emit)
    {
        ConversationJson item = Field(frame, "item"u8);
        int outputIndex = Index(frame, "output_index"u8);
        switch (CopilotResponsesResponseDecoder.ReadString(item, "type"u8))
        {
            case "compaction":
                {
                    if (_client == ClientProtocol.OpenAiChat)
                    {
                        return true;
                    }

                    ConversationText? id = CopilotResponsesResponseDecoder.ReadTextField(item, "id"u8);
                    ConversationText? encrypted = CopilotResponsesResponseDecoder.ReadTextField(item, "encrypted_content"u8);
                    if (id is null || id.Value.IsEmpty || encrypted is null || encrypted.Value.IsEmpty)
                    {
                        return true;
                    }

                    int blockIndex = OpenThinkingBlock(outputIndex, emit);
                    if (!_blocksWithDelta.Contains(blockIndex))
                    {
                        emit(new ConversationStreamEvent.ReasoningDeltaEvent(
                            blockIndex, ConversationText.FromOwned(ThinkingText)));
                    }

                    emit(new ConversationStreamEvent.SignatureDeltaEvent(
                        blockIndex,
                        ConversationText.FromOwned($"cm1#{encrypted.Value.Decode()}@{id.Value.Decode()}")));
                    _blocksWithDelta.Add(blockIndex);
                    CloseScalarBlock(ThinkingKey(outputIndex), emit);
                    return true;
                }

            case "reasoning":
                {
                    if (_client == ClientProtocol.OpenAiChat
                        && !HasSummary(item)
                        && !string.Equals(_activeScalarKey, ThinkingKey(outputIndex), StringComparison.Ordinal))
                    {
                        return true;
                    }

                    int blockIndex = OpenThinkingBlock(outputIndex, emit);
                    if (!HasSummary(item) && !_blocksWithDelta.Contains(blockIndex))
                    {
                        emit(new ConversationStreamEvent.ReasoningDeltaEvent(
                            blockIndex, ConversationText.FromOwned(ThinkingText)));
                    }

                    ConversationText? id = CopilotResponsesResponseDecoder.ReadTextField(item, "id"u8);
                    ConversationText encrypted =
                        CopilotResponsesResponseDecoder.ReadTextField(item, "encrypted_content"u8) ?? default;
                    emit(new ConversationStreamEvent.SignatureDeltaEvent(
                        blockIndex,
                        ConversationText.FromOwned($"{encrypted.Decode()}@{id?.Decode() ?? string.Empty}")));
                    _blocksWithDelta.Add(blockIndex);
                    CloseScalarBlock(ThinkingKey(outputIndex), emit);
                    return true;
                }

            case "function_call":
                {
                    if (_lanes.TryGetValue(outputIndex, out ToolLane? existing) && existing.Closed)
                    {
                        return true;
                    }

                    int blockIndex = OpenToolBlock(outputIndex, item, emit);
                    if (CopilotResponsesResponseDecoder.ReadTextField(item, "arguments"u8)
                            is { IsEmpty: false } arguments
                        && !_blocksWithDelta.Contains(blockIndex))
                    {
                        emit(new ConversationStreamEvent.ToolArgumentsDeltaEvent(blockIndex, arguments));
                        _blocksWithDelta.Add(blockIndex);
                    }

                    CloseToolBlock(outputIndex, emit);
                    return true;
                }

            default:
                return true;
        }
    }

    private bool HandleOutputTextDelta(ConversationJson frame, Action<ConversationStreamEvent> emit)
    {
        if (FieldText(frame, "delta"u8) is not { IsEmpty: false } delta)
        {
            return true;
        }

        int blockIndex = OpenScalarBlock(TextKey(frame), ConversationStreamPartKind.Text, emit);
        emit(new ConversationStreamEvent.TextDeltaEvent(blockIndex, delta));
        _blocksWithDelta.Add(blockIndex);
        return true;
    }

    private bool HandleOutputTextDone(ConversationJson frame, Action<ConversationStreamEvent> emit)
    {
        if (FieldText(frame, "text"u8) is not { IsEmpty: false } text)
        {
            return true;
        }

        string key = TextKey(frame);
        int blockIndex = OpenScalarBlock(key, ConversationStreamPartKind.Text, emit);
        if (!_blocksWithDelta.Contains(blockIndex))
        {
            emit(new ConversationStreamEvent.TextDeltaEvent(blockIndex, text));
        }

        CloseScalarBlock(key, emit);
        return true;
    }

    private bool HandleSummaryDelta(ConversationJson frame, Action<ConversationStreamEvent> emit)
    {
        if (FieldText(frame, "delta"u8) is not { } delta)
        {
            return true;
        }

        int outputIndex = Index(frame, "output_index"u8);
        int blockIndex = OpenThinkingBlock(outputIndex, emit);
        emit(new ConversationStreamEvent.ReasoningDeltaEvent(blockIndex, delta));
        _blocksWithDelta.Add(blockIndex);
        _summaryPartsWithDelta.Add($"{outputIndex}:{Index(frame, "summary_index"u8)}");
        return true;
    }

    private bool HandleSummaryDone(ConversationJson frame, Action<ConversationStreamEvent> emit)
    {
        if (FieldText(frame, "text"u8) is not { IsEmpty: false } text)
        {
            return true;
        }

        int outputIndex = Index(frame, "output_index"u8);
        int blockIndex = OpenThinkingBlock(outputIndex, emit);
        // Per part, not per block: summary_index > 0 may arrive only as `.done`.
        string partKey = $"{outputIndex}:{Index(frame, "summary_index"u8)}";
        if (!_summaryPartsWithDelta.Contains(partKey))
        {
            emit(new ConversationStreamEvent.ReasoningDeltaEvent(blockIndex, text));
            _summaryPartsWithDelta.Add(partKey);
            _blocksWithDelta.Add(blockIndex);
        }

        // The block stays open until `response.output_item.done` attaches the signature.
        return true;
    }

    private bool HandleRefusalDelta(ConversationJson frame, Action<ConversationStreamEvent> emit)
    {
        if (FieldText(frame, "delta"u8) is not { } delta)
        {
            return true;
        }

        int blockIndex = OpenScalarBlock(RefusalKey(frame), ConversationStreamPartKind.Refusal, emit);
        emit(new ConversationStreamEvent.RefusalDeltaEvent(blockIndex, delta));
        _blocksWithDelta.Add(blockIndex);
        return true;
    }

    private bool HandleRefusalDone(ConversationJson frame, Action<ConversationStreamEvent> emit)
    {
        string key = RefusalKey(frame);
        int blockIndex = OpenScalarBlock(key, ConversationStreamPartKind.Refusal, emit);
        ConversationText? text = FieldText(frame, "refusal"u8) ?? FieldText(frame, "text"u8);
        if (!_blocksWithDelta.Contains(blockIndex) && text is { IsEmpty: false } value)
        {
            emit(new ConversationStreamEvent.RefusalDeltaEvent(blockIndex, value));
            _blocksWithDelta.Add(blockIndex);
        }

        CloseScalarBlock(key, emit);
        return true;
    }

    private bool HandleArgumentsDelta(ConversationJson frame, Action<ConversationStreamEvent> emit)
    {
        // The reference returns early on a falsy delta, so an empty delta neither opens the lane
        // nor marks it as having a payload: the following `.done` still carries the arguments.
        if (FieldText(frame, "delta"u8) is not { IsEmpty: false } delta)
        {
            return true;
        }

        int outputIndex = Index(frame, "output_index"u8);
        int blockIndex = OpenToolBlock(outputIndex, default, emit);
        ToolLane lane = _lanes[outputIndex];
        if (ResponsesFunctionCallGuard.UpdateWhitespaceRunState(ref lane.Whitespace, delta.Decode().AsSpan()))
        {
            CloseAllOpenBlocks(emit);
            return Fail(ResponsesFunctionCallGuard.TripMessage, emit);
        }

        emit(new ConversationStreamEvent.ToolArgumentsDeltaEvent(blockIndex, delta));
        _blocksWithDelta.Add(blockIndex);
        return true;
    }

    private bool HandleArgumentsDone(ConversationJson frame, Action<ConversationStreamEvent> emit)
    {
        int outputIndex = Index(frame, "output_index"u8);
        int blockIndex = OpenToolBlock(outputIndex, default, emit);
        if (CopilotResponsesResponseDecoder.ReadTextField(frame, "arguments"u8) is { IsEmpty: false } arguments
            && !_blocksWithDelta.Contains(blockIndex))
        {
            emit(new ConversationStreamEvent.ToolArgumentsDeltaEvent(blockIndex, arguments));
            _blocksWithDelta.Add(blockIndex);
        }

        CloseToolBlock(outputIndex, emit);
        return true;
    }

    private bool HandleCompleted(ConversationJson frame, Action<ConversationStreamEvent> emit)
    {
        if (_completed)
        {
            return false;
        }

        CloseAllOpenBlocks(emit);
        var (stop, usage) = CopilotResponsesResponseDecoder.MapTerminal(Field(frame, "response"u8), _client);
        _completed = true;
        _terminal = true;
        CleanTerminal = true;
        emit(new ConversationStreamEvent.ResponseCompletedEvent(stop, usage));
        return false;
    }

    private bool HandleFailed(ConversationJson frame, Action<ConversationStreamEvent> emit)
    {
        if (_completed)
        {
            return false;
        }

        // `response.failed` closes nothing: the reference emits the error frame alone.
        ConversationJson error = Field(Field(frame, "response"u8), "error"u8);
        _responseFailed = true;
        return Fail(CopilotResponsesResponseDecoder.ReadTextField(error, "message"u8) is { IsEmpty: false } message
            ? message.Decode()
            : FailedDefaultMessage, emit);
    }

    private static string TextKey(ConversationJson frame) =>
        $"text:{Index(frame, "output_index"u8)}:{Index(frame, "content_index"u8)}";

    private static string RefusalKey(ConversationJson frame) =>
        $"refusal:{Index(frame, "output_index"u8)}:{Index(frame, "content_index"u8)}";

    private static string ThinkingKey(int outputIndex) => $"thinking:{outputIndex}";

    private int OpenThinkingBlock(int outputIndex, Action<ConversationStreamEvent> emit) =>
        OpenScalarBlock(ThinkingKey(outputIndex), ConversationStreamPartKind.Reasoning, emit);

    private int OpenScalarBlock(string key, ConversationStreamPartKind kind, Action<ConversationStreamEvent> emit)
    {
        if (string.Equals(_activeScalarKey, key, StringComparison.Ordinal) && _activeScalarIndex is { } open)
        {
            return open;
        }

        CloseActiveScalarBlock(emit);
        int index = _nextBlockIndex++;
        emit(new ConversationStreamEvent.PartStartedEvent(index, kind));
        _activeScalarKey = key;
        _activeScalarIndex = index;
        return index;
    }

    private void CloseScalarBlock(string key, Action<ConversationStreamEvent> emit)
    {
        if (string.Equals(_activeScalarKey, key, StringComparison.Ordinal))
        {
            CloseActiveScalarBlock(emit);
        }
    }

    private void CloseActiveScalarBlock(Action<ConversationStreamEvent> emit)
    {
        if (_activeScalarIndex is not { } index)
        {
            return;
        }

        emit(new ConversationStreamEvent.PartCompletedEvent(index));
        _blocksWithDelta.Remove(index);
        _activeScalarKey = null;
        _activeScalarIndex = null;
    }

    /// <summary>Opens (or reuses) a tool-call lane's block; a closed lane cannot be reopened.</summary>
    private int OpenToolBlock(int outputIndex, ConversationJson item, Action<ConversationStreamEvent> emit)
    {
        if (!_lanes.TryGetValue(outputIndex, out ToolLane? lane))
        {
            int index = _nextBlockIndex++;
            lane = new ToolLane
            {
                BlockIndex = index,
                // The reference synthesizes an id and a name when the lane opens without them.
                CallId = CopilotResponsesResponseDecoder.ReadTextField(item, "call_id"u8)
                    ?? ConversationText.FromOwned($"tool_call_{index}"),
                Name = CopilotResponsesResponseDecoder.ReadTextField(item, "name"u8)
                    ?? ConversationText.FromOwned("function"),
            };
            _lanes.Add(outputIndex, lane);
        }
        else if (lane.Closed)
        {
            throw new ResponsesReopenException(ReopenMessage);
        }

        if (!lane.Started)
        {
            lane.Started = true;
            emit(new ConversationStreamEvent.PartStartedEvent(
                lane.BlockIndex, ConversationStreamPartKind.ToolCall, lane.CallId, lane.Name));
        }

        return lane.BlockIndex;
    }

    private void CloseToolBlock(int outputIndex, Action<ConversationStreamEvent> emit)
    {
        if (!_lanes.TryGetValue(outputIndex, out ToolLane? lane) || !lane.Started || lane.Closed)
        {
            return;
        }

        emit(new ConversationStreamEvent.PartCompletedEvent(lane.BlockIndex));
        _blocksWithDelta.Remove(lane.BlockIndex);
        lane.Closed = true;
    }

    private void CloseAllOpenBlocks(Action<ConversationStreamEvent> emit)
    {
        CloseActiveScalarBlock(emit);
        List<ToolLane> open = [];
        foreach (ToolLane lane in _lanes.Values)
        {
            if (lane.Started && !lane.Closed)
            {
                open.Add(lane);
            }
        }

        open.Sort(static (left, right) => left.BlockIndex.CompareTo(right.BlockIndex));
        foreach (ToolLane lane in open)
        {
            emit(new ConversationStreamEvent.PartCompletedEvent(lane.BlockIndex));
            _blocksWithDelta.Remove(lane.BlockIndex);
            lane.Closed = true;
        }
    }

    private static bool HasSummary(ConversationJson item)
    {
        ConversationJson summary = Field(item, "summary"u8);
        if (summary.IsEmpty)
        {
            return false;
        }

        var reader = new Utf8JsonReader(summary.Span, ReaderOptions);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray)
        {
            return false;
        }

        return reader.Read() && reader.TokenType != JsonTokenType.EndArray;
    }

    private static ConversationJson Field(ConversationJson body, ReadOnlySpan<byte> name)
    {
        if (body.IsEmpty)
        {
            return default;
        }

        var reader = new Utf8JsonReader(body.Span, new JsonReaderOptions { MaxDepth = 1024 });
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            return default;
        }

        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals(name))
            {
                reader.Read();
                return reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray
                    ? body.ReadValue(ref reader)
                    : default;
            }

            reader.Skip();
        }

        return default;
    }

    private static ConversationText? FieldText(ConversationJson body, ReadOnlySpan<byte> name) =>
        CopilotResponsesResponseDecoder.ReadTextField(body, name);

    private static int Index(ConversationJson body, ReadOnlySpan<byte> name)
    {
        if (body.IsEmpty)
        {
            return 0;
        }

        var reader = new Utf8JsonReader(body.Span, new JsonReaderOptions { MaxDepth = 1024 });
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            return 0;
        }

        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals(name))
            {
                reader.Read();
                return reader.TokenType == JsonTokenType.Number ? (int)reader.GetDouble() : 0;
            }

            reader.Skip();
        }

        return 0;
    }

    private sealed class ToolLane
    {
        public int BlockIndex { get; init; }

        public ConversationText CallId { get; init; }

        public ConversationText Name { get; init; }

        public bool Started { get; set; }

        public bool Closed { get; set; }

        public RunState Whitespace;
    }
}
