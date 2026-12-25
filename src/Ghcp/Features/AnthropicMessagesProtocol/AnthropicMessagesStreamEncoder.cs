using System.Buffers;
using System.Text.Json;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.ProxyErrors;
using static Ghcp.Features.AnthropicMessagesProtocol.AnthropicMessagesResponseFields;

namespace Ghcp.Features.AnthropicMessagesProtocol;

/// <summary>Writes one stream's Anthropic events directly to the response buffer.</summary>
public sealed class AnthropicMessagesStreamEncoder(IBufferWriter<byte> output) : IDisposable
{
    private readonly Utf8JsonWriter _writer = new(output);
    private ConversationTokenUsage? _lastUsage;

    public void Write(ConversationStreamEvent item)
    {
        switch (item.Kind)
        {
            case ConversationStreamEventKind.ResponseStarted:
                WriteStart(item);
                break;
            case ConversationStreamEventKind.PartStarted:
                WritePartStart(item);
                break;
            case ConversationStreamEventKind.TextDelta:
                WriteDelta(item, "text_delta"u8, "text"u8, item.Text);
                break;
            case ConversationStreamEventKind.ReasoningDelta:
                WriteDelta(item, "thinking_delta"u8, "thinking"u8, item.Text);
                break;
            case ConversationStreamEventKind.SignatureDelta:
                WriteDelta(item, "signature_delta"u8, "signature"u8, item.Signature.GetValueOrDefault());
                break;
            case ConversationStreamEventKind.ToolArgumentsDelta:
                WriteDelta(item, "input_json_delta"u8, "partial_json"u8, item.Text);
                break;
            case ConversationStreamEventKind.PartCompleted:
                Begin("content_block_stop"u8);
                _writer.WriteNumber("index"u8, item.Index);
                End();
                break;
            case ConversationStreamEventKind.UsageUpdated:
                _lastUsage = item.Usage;
                break;
            case ConversationStreamEventKind.ResponseCompleted:
                WriteCompletion(item);
                break;
            case ConversationStreamEventKind.StreamFailed:
                WriteError(item.Error!);
                break;
            case ConversationStreamEventKind.KeepAlive:
                // A Responses upstream ping is forwarded; the Chat decoder never emits one.
                Begin("ping"u8);
                End();
                break;
            default:
                throw new NotSupportedException($"Unsupported Anthropic stream event: {item.Kind}.");
        }
    }

    public void Dispose() => _writer.Dispose();

    private void WriteStart(ConversationStreamEvent item)
    {
        _lastUsage = item.Usage ?? _lastUsage;
        Begin("message_start"u8);
        _writer.WriteStartObject("message"u8);
        WriteText(_writer, "id"u8, item.Id!.Value);
        _writer.WriteString("type"u8, "message"u8);
        _writer.WriteString("role"u8, "assistant"u8);
        _writer.WriteStartArray("content"u8);
        _writer.WriteEndArray();
        WriteText(_writer, "model"u8, item.Model!.Value);
        WriteStop(_writer, ConversationStopReason.None, null, null);
        WriteUsage(_writer, item.Usage ?? default, atStart: true);
        _writer.WriteEndObject();
        End();
    }

    private void WritePartStart(ConversationStreamEvent item)
    {
        ReadOnlySpan<byte> type = item.PartKind switch
        {
            ConversationStreamPartKind.Text => "text"u8,
            ConversationStreamPartKind.Reasoning => "thinking"u8,
            ConversationStreamPartKind.ToolCall => "tool_use"u8,
            _ => throw new NotSupportedException($"Unsupported Anthropic stream part: {item.PartKind}."),
        };
        Begin("content_block_start"u8);
        _writer.WriteNumber("index"u8, item.Index);
        _writer.WriteStartObject("content_block"u8);
        _writer.WriteString("type"u8, type);
        if (item.PartKind == ConversationStreamPartKind.ToolCall)
        {
            WriteText(_writer, "id"u8, item.CallId!.Value);
            WriteText(_writer, "name"u8, item.Name!.Value);
            _writer.WriteStartObject("input"u8);
            _writer.WriteEndObject();
        }
        else
        {
            _writer.WriteString(type, ""u8);
        }

        _writer.WriteEndObject();
        End();
    }

    private void WriteDelta(
        ConversationStreamEvent item, ReadOnlySpan<byte> type, ReadOnlySpan<byte> field, ConversationText text)
    {
        Begin("content_block_delta"u8);
        _writer.WriteNumber("index"u8, item.Index);
        _writer.WriteStartObject("delta"u8);
        _writer.WriteString("type"u8, type);
        WriteText(_writer, field, text);
        _writer.WriteEndObject();
        End();
    }

    private void WriteCompletion(ConversationStreamEvent item)
    {
        string? reason = StopReasonText(item.StopReason);
        Begin("message_delta"u8);
        _writer.WriteStartObject("delta"u8);
        WriteStop(_writer, item.StopReason, reason, item.StopSequence);
        _writer.WriteEndObject();
        if ((item.Usage ?? _lastUsage) is { } usage)
        {
            WriteUsage(_writer, usage);
        }

        End();
        Begin("message_stop"u8);
        End();
    }

    private void WriteError(ProxyError error)
    {
        Begin("error"u8);
        _writer.WriteStartObject("error"u8);
        _writer.WriteString("type"u8, "api_error"u8);
        if (error.Kind == ProxyErrorKind.TranslationFailure)
        {
            // A translated cell's failure text is the frame's payload (ghc-proxy forwards it verbatim).
            _writer.WriteString("message"u8, error.Message);
        }
        else
        {
            _writer.WriteString("message"u8, error.Kind == ProxyErrorKind.Timeout
                ? "Upstream streaming request timed out. Please retry."u8
                : "An unexpected error occurred during streaming."u8);
        }
        _writer.WriteEndObject();
        End();
    }

    private void Begin(ReadOnlySpan<byte> type)
    {
        output.Write("event: "u8);
        output.Write(type);
        output.Write("\ndata: "u8);
        _writer.Reset(output);
        _writer.WriteStartObject();
        _writer.WriteString("type"u8, type);
    }

    private void End()
    {
        _writer.WriteEndObject();
        _writer.Flush();
        output.Write("\n\n"u8);
    }
}
