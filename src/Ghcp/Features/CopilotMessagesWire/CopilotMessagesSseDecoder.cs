using System.Text.Json;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.CopilotMessagesWire;

/// <summary>
/// The Messages wire SSE -&gt; IR stream decoder: message/content/message_delta/message_stop events
/// with the Messages usage merge and stop reason.
/// </summary>
public sealed partial class CopilotMessagesSseDecoder
{
    private readonly Action<ConversationStreamEvent>? _sink;
    private ConversationStopReason _stopReason = ConversationStopReason.Unmapped;
    private ConversationText? _stopSequence;
    private double? _input;
    private bool _inputReported;
    private double? _cacheRead;
    private bool _cacheReadReported;
    private double? _cacheCreation;
    private bool _cacheCreationReported;
    private double? _output;
    private bool _outputReported;
    private bool _terminal;
    private bool _completed;

    public CopilotMessagesSseDecoder()
    {
        JsonParseObserver.IrDecode();
    }

    public CopilotMessagesSseDecoder(Action<ConversationStreamEvent> emit)
    {
        JsonParseObserver.IrDecode();
        ArgumentNullException.ThrowIfNull(emit);
        _sink = emit;
    }

    public bool IsCompleted => _completed;

    public bool CleanTerminal { get; private set; }

    public bool DecodeFrame(string? eventName, ReadOnlyMemory<byte> data, Action<ConversationStreamEvent> emit) =>
        DecodeCore(eventName, data, emit);

    public bool DecodeFrame(string? eventName, ReadOnlyMemory<byte> data) =>
        _sink is null ? true : DecodeCore(eventName, data, _sink);

    public void Complete(Action<ConversationStreamEvent> emit) => CompleteCore(emit);

    public void Complete()
    {
        if (_sink is not null)
        {
            CompleteCore(_sink);
        }
    }

    private bool DecodeCore(string? eventName, ReadOnlyMemory<byte> data, Action<ConversationStreamEvent> emit)
    {
        if (_terminal)
        {
            return false;
        }

        if (data.IsEmpty)
        {
            return true;
        }

        JsonRewriteParseResult parsed;
        try
        {
            parsed = JsonRewriteParser.Parse(data, rejectDuplicateKeys: false);
        }
        catch (JsonException)
        {
            return Fail("invalid_upstream_stream", "Upstream Messages stream carried an invalid event.", emit);
        }

        if (!parsed.Success || parsed.Root is not { Kind: JsonRewriteNodeKind.ObjectValue } root)
        {
            return Fail("invalid_upstream_stream", "Upstream Messages stream carried an invalid event.", emit);
        }

        string type = !string.IsNullOrEmpty(eventName)
            ? eventName
            : ReadString(root, "type") ?? string.Empty;
        return type switch
        {
            "message_start" => HandleMessageStart(root, emit),
            "content_block_start" => HandleContentBlockStart(root, emit),
            "content_block_delta" => HandleContentBlockDelta(root, emit),
            "content_block_stop" => HandleContentBlockStop(root, emit),
            "message_delta" => HandleMessageDelta(root, emit),
            "message_stop" => HandleMessageStop(emit),
            "ping" => HandlePing(emit),
            "error" => HandleError(root, emit),
            _ => Fail(
                "invalid_upstream_stream",
                "Upstream Messages stream carried an unsupported event.",
                emit),
        };
    }

    private void CompleteCore(Action<ConversationStreamEvent> emit)
    {
        if (_terminal)
        {
            return;
        }

        _terminal = true;
        _completed = true;
        emit(new ConversationStreamEvent.StreamFailedEvent(new ProxyError(
            ProxyErrorKind.TranslationFailure,
            502,
            "Upstream Messages stream ended without completion.",
            Code: "upstream_stream_eof")));
    }

    private bool HandleMessageStart(JsonRewriteNode root, Action<ConversationStreamEvent> emit)
    {
        JsonRewriteNode? message = root.FindProperty("message");
        if (message is not { Kind: JsonRewriteNodeKind.ObjectValue } envelope)
        {
            return Fail("invalid_upstream_stream", "Upstream Messages stream carried an invalid event.", emit);
        }

        ConversationText id = Text(envelope, "id");
        ConversationText model = Text(envelope, "model");
        _ = ApplyUsage(envelope.FindProperty("usage"));
        ConversationTokenUsage? usage = BuildUsage();
        emit(new ConversationStreamEvent.ResponseStartedEvent(id, model, usage));
        return true;
    }

    private bool HandleContentBlockStart(JsonRewriteNode root, Action<ConversationStreamEvent> emit)
    {
        int index = Index(root);
        JsonRewriteNode? block = root.FindProperty("content_block");
        if (block is not { Kind: JsonRewriteNodeKind.ObjectValue } content)
        {
            return Fail("invalid_upstream_stream", "Upstream Messages stream carried an invalid event.", emit);
        }

        string type = ReadString(content, "type") ?? string.Empty;
        switch (type)
        {
            case "text":
                emit(new ConversationStreamEvent.PartStartedEvent(index, ConversationStreamPartKind.Text));
                return true;
            case "thinking":
            case "redacted_thinking":
                emit(new ConversationStreamEvent.PartStartedEvent(index, ConversationStreamPartKind.Reasoning));
                return true;
            case "tool_use":
                emit(new ConversationStreamEvent.PartStartedEvent(
                    index,
                    ConversationStreamPartKind.ToolCall,
                    Text(content, "id"),
                    Text(content, "name")));
                return true;
            default:
                return Fail(
                    "invalid_upstream_stream",
                    "Upstream Messages stream carried an unsupported content block.",
                    emit);
        }
    }

    private bool HandleContentBlockDelta(JsonRewriteNode root, Action<ConversationStreamEvent> emit)
    {
        int index = Index(root);
        JsonRewriteNode? delta = root.FindProperty("delta");
        if (delta is not { Kind: JsonRewriteNodeKind.ObjectValue } value)
        {
            return UnknownDelta(emit);
        }

        switch (ReadString(value, "type") ?? string.Empty)
        {
            case "text_delta":
                emit(new ConversationStreamEvent.TextDeltaEvent(index, Text(value, "text")));
                return true;
            case "input_json_delta":
                emit(new ConversationStreamEvent.ToolArgumentsDeltaEvent(index, Text(value, "partial_json")));
                return true;
            case "thinking_delta":
                emit(new ConversationStreamEvent.ReasoningDeltaEvent(index, Text(value, "thinking")));
                return true;
            case "signature_delta":
                emit(new ConversationStreamEvent.SignatureDeltaEvent(index, Text(value, "signature")));
                return true;
            default:
                return UnknownDelta(emit);
        }
    }

    private bool UnknownDelta(Action<ConversationStreamEvent> emit) =>
        Fail("invalid_upstream_stream", "Upstream Messages stream carried an unknown content block delta.", emit);

    private static bool HandleContentBlockStop(JsonRewriteNode root, Action<ConversationStreamEvent> emit)
    {
        emit(new ConversationStreamEvent.PartCompletedEvent(Index(root)));
        return true;
    }

    private bool HandleMessageDelta(JsonRewriteNode root, Action<ConversationStreamEvent> emit)
    {
        JsonRewriteNode? delta = root.FindProperty("delta");
        if (delta is { Kind: JsonRewriteNodeKind.ObjectValue } deltaObject)
        {
            if (deltaObject.FindProperty("stop_reason") is { } stopNode)
            {
                string? reason = stopNode.Kind == JsonRewriteNodeKind.Null
                    ? null
                    : stopNode.Kind == JsonRewriteNodeKind.StringValue
                        ? ReadString(deltaObject, "stop_reason")
                        : null;
                _stopReason = CopilotMessagesResponseDecoder.MapStopReason(reason);
            }

            if (deltaObject.FindProperty("stop_sequence") is { } sequenceNode)
            {
                _stopSequence = sequenceNode.Kind == JsonRewriteNodeKind.StringValue
                    ? Text(deltaObject, "stop_sequence")
                    : null;
            }
        }

        bool any = ApplyUsage(root.FindProperty("usage"));
        if (any && BuildUsage() is { } usage)
        {
            emit(new ConversationStreamEvent.UsageUpdatedEvent(usage));
        }

        return true;
    }

    private bool HandleMessageStop(Action<ConversationStreamEvent> emit)
    {
        _terminal = true;
        _completed = true;
        CleanTerminal = true;
        emit(new ConversationStreamEvent.ResponseCompletedEvent(_stopReason, BuildUsage(), _stopSequence));
        return false;
    }

    private static bool HandlePing(Action<ConversationStreamEvent> emit)
    {
        emit(new ConversationStreamEvent.KeepAliveEvent());
        return true;
    }

    private bool HandleError(JsonRewriteNode root, Action<ConversationStreamEvent> emit)
    {
        JsonRewriteNode? error = root.FindProperty("error");
        string? code = null;
        string message = "Upstream Messages stream returned an error.";
        if (error is { Kind: JsonRewriteNodeKind.ObjectValue } errorObject)
        {
            string? type = ReadString(errorObject, "type");
            code = string.IsNullOrEmpty(type) ? null : type;
            string? text = ReadString(errorObject, "message");
            if (!string.IsNullOrEmpty(text))
            {
                message = text;
            }
        }

        _terminal = true;
        _completed = true;
        emit(new ConversationStreamEvent.StreamFailedEvent(new ProxyError(
            ProxyErrorKind.TranslationFailure,
            502,
            message,
            Code: code)));
        return false;
    }

    private bool Fail(string code, string message, Action<ConversationStreamEvent> emit)
    {
        _terminal = true;
        _completed = true;
        emit(new ConversationStreamEvent.StreamFailedEvent(new ProxyError(
            ProxyErrorKind.TranslationFailure,
            502,
            message,
            Code: code)));
        return false;
    }

    private bool ApplyUsage(JsonRewriteNode? usage)
    {
        if (usage is not { Kind: JsonRewriteNodeKind.ObjectValue } value)
        {
            return false;
        }

        bool any = false;
        if (value.FindProperty("input_tokens") is { Kind: JsonRewriteNodeKind.Number } input
            && TryNumber(input, out double inputTokens))
        {
            _input = inputTokens;
            _inputReported = true;
            any = true;
        }

        if (value.FindProperty("cache_read_input_tokens") is { Kind: JsonRewriteNodeKind.Number } cacheRead
            && TryNumber(cacheRead, out double cacheReadTokens))
        {
            _cacheRead = cacheReadTokens;
            _cacheReadReported = true;
            any = true;
        }

        if (value.FindProperty("cache_creation_input_tokens") is { Kind: JsonRewriteNodeKind.Number } cacheCreation
            && TryNumber(cacheCreation, out double cacheCreationTokens))
        {
            _cacheCreation = cacheCreationTokens;
            _cacheCreationReported = true;
            any = true;
        }

        if (value.FindProperty("output_tokens") is { Kind: JsonRewriteNodeKind.Number } output
            && TryNumber(output, out double outputTokens))
        {
            _output = outputTokens;
            _outputReported = true;
            any = true;
        }

        return any;
    }

    private ConversationTokenUsage? BuildUsage()
    {
        if (!_inputReported && !_cacheReadReported && !_cacheCreationReported && !_outputReported)
        {
            return null;
        }

        return CopilotMessagesResponseDecoder.BuildUsage(
            _input,
            _inputReported,
            _cacheRead,
            _cacheReadReported,
            _cacheCreation,
            _cacheCreationReported,
            _output,
            _outputReported);
    }

    private static bool TryNumber(JsonRewriteNode node, out double value) =>
        node.TryGetNumber(out value) && double.IsFinite(value);

    private static int Index(JsonRewriteNode root)
    {
        if (root.FindProperty("index") is { Kind: JsonRewriteNodeKind.Number } node
            && node.TryGetNumber(out double value)
            && double.IsFinite(value))
        {
            return (int)value;
        }

        return 0;
    }

    private static ConversationText Text(JsonRewriteNode node, string name) =>
        node.FindProperty(name) is { Kind: JsonRewriteNodeKind.StringValue } value
            ? ConversationText.FromOwned(value.TryGetString(out string? text) ? text ?? string.Empty : string.Empty)
            : default;

    private static string? ReadString(JsonRewriteNode node, string name) =>
        node.FindProperty(name) is { Kind: JsonRewriteNodeKind.StringValue } value
            && value.TryGetString(out string? text)
            ? text
            : null;
}
