using System.Buffers;
using System.Text.Json;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.OpenAiChatProtocol;

/// <summary>Writes one translated stream's OpenAI Chat Completions SSE chunks.</summary>
public sealed class OpenAiChatStreamEncoder
{
    private sealed class ChatStreamToolLane
    {
        public string Id { get; init; } = string.Empty;

        public string Name { get; init; } = string.Empty;

        public int Ordinal { get; init; }

        public bool Started { get; set; }
    }

    private readonly IBufferWriter<byte> _output;
    private readonly ArrayBufferWriter<byte> _buffer = new(512);
    private readonly bool _includeUsage;
    private readonly string? _modelOverride;
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<int, ChatStreamToolLane> _tools = [];
    private int _nextToolOrdinal;
    private ConversationText _id;
    private ConversationText _model;
    private long _created;
    private ConversationTokenUsage? _usage;
    private bool _done;

    public OpenAiChatStreamEncoder(
        IBufferWriter<byte> output,
        OpenAiChatResponseContext context,
        string? modelOverride = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(context);
        _output = output;
        _includeUsage = context.IncludeUsage;
        _modelOverride = modelOverride;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _created = _timeProvider.GetUtcNow().ToUnixTimeSeconds();
    }

    public void Write(ConversationStreamEvent item)
    {
        if (_done)
        {
            return;
        }

        switch (item.Kind)
        {
            case ConversationStreamEventKind.ResponseStarted:
                OnResponseStarted(item);
                break;
            case ConversationStreamEventKind.PartStarted:
                OnPartStarted(item);
                break;
            case ConversationStreamEventKind.TextDelta:
                WriteDelta("content", item.Text);
                break;
            case ConversationStreamEventKind.ReasoningDelta:
                WriteDelta("reasoning_text", item.Text);
                break;
            case ConversationStreamEventKind.RefusalDelta:
                WriteDelta("refusal", item.RefusalText);
                break;
            case ConversationStreamEventKind.ToolArgumentsDelta:
                OnToolArgumentsDelta(item);
                break;
            case ConversationStreamEventKind.SignatureDelta:
            case ConversationStreamEventKind.PhaseChanged:
            case ConversationStreamEventKind.KeepAlive:
                break;
            case ConversationStreamEventKind.PartCompleted:
                OnPartCompleted(item);
                break;
            case ConversationStreamEventKind.UsageUpdated:
                _usage = item.Usage ?? _usage;
                break;
            case ConversationStreamEventKind.ResponseCompleted:
                OnResponseCompleted(item);
                break;
            case ConversationStreamEventKind.StreamFailed:
                WriteErrorFrame(item.Error ?? new ProxyError(ProxyErrorKind.TranslationFailure, 502, "Upstream Responses stream failed."));
                _done = true;
                break;
        }
    }

    private void OnResponseStarted(ConversationStreamEvent item)
    {
        _id = ConversationText.FromOwned(item.Id?.Decode() ?? string.Empty);
        _model = ConversationText.FromOwned(
            _modelOverride ?? (item.Model is { } model ? model.Decode() : string.Empty));
        _created = item.Created ?? _timeProvider.GetUtcNow().ToUnixTimeSeconds();
        _usage = item.Usage ?? _usage;
        WriteChunk(writer =>
        {
            writer.WriteStartObject("delta");
            writer.WriteString("role", "assistant");
            writer.WriteEndObject();
        }, finishReason: null, usage: null);
    }

    private void OnPartStarted(ConversationStreamEvent item)
    {
        if (item.PartKind != ConversationStreamPartKind.ToolCall || _tools.ContainsKey(item.Index))
        {
            return;
        }

        _tools[item.Index] = new ChatStreamToolLane
        {
            Id = item.CallId is { IsEmpty: false } id ? id.Decode() : string.Empty,
            Name = item.Name is { IsEmpty: false } name ? name.Decode() : string.Empty,
            Ordinal = _nextToolOrdinal++,
        };
    }

    private void OnToolArgumentsDelta(ConversationStreamEvent item)
    {
        if (!_tools.TryGetValue(item.Index, out ChatStreamToolLane? lane))
        {
            lane = new ChatStreamToolLane { Ordinal = _nextToolOrdinal++ };
            _tools[item.Index] = lane;
        }

        bool first = !lane.Started;
        lane.Started = true;
        WriteToolDeltaChunk(lane, first, writer => item.Text.WriteTo(writer));
    }

    private void OnPartCompleted(ConversationStreamEvent item)
    {
        if (_tools.TryGetValue(item.Index, out ChatStreamToolLane? lane))
        {
            FlushToolLane(lane);
        }
    }

    private void FlushToolLane(ChatStreamToolLane lane)
    {
        if (lane.Started)
        {
            return;
        }

        lane.Started = true;
        WriteToolDeltaChunk(lane, includeHeader: true, static writer => writer.WriteStringValue(string.Empty));
    }

    private void WriteToolDeltaChunk(
        ChatStreamToolLane lane,
        bool includeHeader,
        Action<Utf8JsonWriter> writeArguments)
    {
        WriteChunk(writer =>
        {
            writer.WriteStartObject("delta");
            writer.WriteStartArray("tool_calls");
            writer.WriteStartObject();
            writer.WriteNumber("index", lane.Ordinal);
            if (includeHeader)
            {
                writer.WriteString("id", lane.Id);
                writer.WriteString("type", "function");
            }

            writer.WriteStartObject("function");
            if (includeHeader)
            {
                writer.WriteString("name", lane.Name);
            }

            writer.WritePropertyName("arguments");
            writeArguments(writer);
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteEndObject();
        }, finishReason: null, usage: null);
    }

    private void WriteDelta(string field, ConversationText text)
    {
        WriteChunk(writer =>
        {
            writer.WriteStartObject("delta");
            writer.WritePropertyName(field);
            text.WriteTo(writer);
            writer.WriteEndObject();
        }, finishReason: null, usage: null);
    }

    private void OnResponseCompleted(ConversationStreamEvent item)
    {
        if (item.StopReason == ConversationStopReason.Failed)
        {
            WriteErrorFrame(OpenAiChatResponseEncoder.FailedFinish().Error);
            _done = true;
            return;
        }

        string finishReason = OpenAiChatResponseEncoder.MapFinishReason(item.StopReason);
        foreach (ChatStreamToolLane lane in _tools.Values.OrderBy(static lane => lane.Ordinal))
        {
            FlushToolLane(lane);
        }

        WriteChunk(writer =>
        {
            writer.WriteStartObject("delta");
            writer.WriteEndObject();
        }, finishReason, usage: null);

        ConversationTokenUsage? usage = item.Usage ?? _usage;
        if (_includeUsage && usage is { } present && OpenAiChatResponseEncoder.HasUsage(present))
        {
            WriteUsageChunk(present);
        }

        _output.Write("data: [DONE]\n\n"u8);
        _done = true;
    }

    private void WriteChunk(Action<Utf8JsonWriter> writeDelta, string? finishReason, ConversationTokenUsage? usage)
    {
        WriteFrame(writer =>
        {
            WriteEnvelope(writer);
            writer.WriteStartArray("choices");
            writer.WriteStartObject();
            writer.WriteNumber("index", 0);
            writeDelta(writer);
            if (finishReason is null)
            {
                writer.WriteNull("finish_reason");
            }
            else
            {
                writer.WriteString("finish_reason", finishReason);
            }

            writer.WriteEndObject();
            writer.WriteEndArray();
            if (usage is { } present)
            {
                OpenAiChatResponseEncoder.WriteUsage(writer, present);
            }

            writer.WriteEndObject();
        });
    }

    private void WriteUsageChunk(ConversationTokenUsage usage)
    {
        WriteFrame(writer =>
        {
            WriteEnvelope(writer);
            writer.WriteStartArray("choices");
            writer.WriteEndArray();
            OpenAiChatResponseEncoder.WriteUsage(writer, usage);
            writer.WriteEndObject();
        });
    }

    private void WriteEnvelope(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WritePropertyName("id");
        _id.WriteTo(writer);
        writer.WriteString("object", "chat.completion.chunk");
        writer.WriteNumber("created", _created);
        writer.WritePropertyName("model");
        _model.WriteTo(writer);
    }

    private void WriteErrorFrame(ProxyError error)
    {
        _output.Write("data: "u8);
        _output.Write(OpenAiErrorEncoder.Encode(error));
        _output.Write("\n\n"u8);
    }

    private void WriteFrame(Action<Utf8JsonWriter> write)
    {
        _buffer.Clear();
        using (var writer = new Utf8JsonWriter(_buffer))
        {
            write(writer);
        }

        _output.Write("data: "u8);
        _output.Write(_buffer.WrittenSpan);
        _output.Write("\n\n"u8);
    }
}
