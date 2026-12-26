using System.Buffers;
using System.Text.Json;
using Ghcp.Kernel.Conversation;
using static Ghcp.Features.AnthropicMessagesProtocol.AnthropicMessagesResponseFields;

namespace Ghcp.Features.AnthropicMessagesProtocol;

/// <summary>Encodes a canonical response as an Anthropic Messages JSON body.</summary>
public static class AnthropicMessagesResponseEncoder
{
    public static void Write(IBufferWriter<byte> output, ConversationResponse response)
    {
        string? reason = StopReasonText(response.StopReason);
        using var writer = new Utf8JsonWriter(output);
        writer.WriteStartObject();
        WriteText(writer, "id"u8, response.Id);
        writer.WriteString("type"u8, "message"u8);
        writer.WriteString("role"u8, "assistant"u8);
        WriteText(writer, "model"u8, response.ServedModel);
        writer.WriteStartArray("content"u8);
        foreach (ConversationPart part in response.Output)
        {
            WritePart(writer, part);
        }

        writer.WriteEndArray();
        WriteStop(writer, response.StopReason, reason, response.StopSequence);
        WriteUsage(writer, response.Usage);
        writer.WriteEndObject();
    }

    private static void WritePart(Utf8JsonWriter writer, ConversationPart part)
    {
        writer.WriteStartObject();
        switch (part)
        {
            case ConversationPart.TextPart text:
                writer.WriteString("type"u8, "text"u8);
                WriteText(writer, "text"u8, text.Text);
                break;
            case ConversationPart.ReasoningPart reasoning:
                writer.WriteString("type"u8, "thinking"u8);
                WriteText(writer, "thinking"u8, reasoning.SummaryText ?? default);
                if (reasoning.Carrier is { } carrier)
                {
                    WriteText(writer, "signature"u8, ConversationOpaqueCarrierCodec.Encode(reasoning));
                }

                break;
            case ConversationPart.ToolCallPart { Kind: ConversationToolCallKind.Function } tool:
                writer.WriteString("type"u8, "tool_use"u8);
                WriteText(writer, "id"u8, tool.CallId);
                WriteText(writer, "name"u8, tool.Name);
                writer.WritePropertyName("input"u8);
                tool.ArgumentsJson.WriteTo(writer);
                break;
            case ConversationPart.ImagePart { MediaType: { } media }:
                writer.WriteString("type"u8, "text"u8);
                writer.WriteString("text"u8, $"[unsupported image content omitted: {media.Decode()}]");
                break;
            case ConversationPart.ToolResultPart result:
                writer.WriteString("type"u8, "text"u8);
                writer.WriteString("text"u8, $"[unsupported tool_result omitted: {result.CallId.Decode()}]");
                break;
            default:
                throw new NotSupportedException($"Unsupported Anthropic message content: {part.GetType().Name}.");
        }

        writer.WriteEndObject();
    }
}
