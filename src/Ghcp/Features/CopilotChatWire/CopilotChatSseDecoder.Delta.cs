using System.Text.Json;
using Ghcp.Kernel.Conversation;
using static Ghcp.Features.CopilotChatWire.CopilotChatResponseFields;

namespace Ghcp.Features.CopilotChatWire;

public sealed partial class CopilotChatSseDecoder
{
    private static ChatStreamDelta ReadDelta(ConversationJson choice)
    {
        var reader = new Utf8JsonReader(choice.Span, ReaderOptions);
        reader.Read();
        ConversationJson payload = default;
        ConversationStopReason stop = ConversationStopReason.None;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals("delta"u8))
            {
                reader.Read();
                payload = choice.ReadValue(ref reader);
            }
            else if (reader.ValueTextEquals("finish_reason"u8))
            {
                reader.Read();
                stop = ReadStopReason(ref reader, streaming: true);
            }
            else
            {
                reader.Skip();
            }
        }

        reader = new Utf8JsonReader(payload.Span, ReaderOptions);
        Require(reader.Read() && reader.TokenType == JsonTokenType.StartObject);
        ConversationText? text = null;
        ConversationText? reasoning = null;
        List<ChatToolDelta>? tools = null;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals("reasoning_text"u8))
            {
                reader.Read();
                reasoning = ReadNullableText(payload, ref reader);
            }
            else if (reader.ValueTextEquals("content"u8))
            {
                reader.Read();
                text = ReadNullableText(payload, ref reader);
            }
            else if (reader.ValueTextEquals("tool_calls"u8))
            {
                reader.Read();
                tools = ReadToolDeltas(payload, ref reader);
            }
            else
            {
                reader.Skip();
            }
        }

        return new ChatStreamDelta(reasoning, text, tools, stop);
    }

    private static List<ChatToolDelta>? ReadToolDeltas(ConversationJson payload, ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        Require(reader.TokenType == JsonTokenType.StartArray);
        List<ChatToolDelta>? tools = null;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            Require(reader.TokenType == JsonTokenType.StartObject);
            int index = 0;
            ConversationText id = default;
            ConversationText name = default;
            ConversationText arguments = default;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                if (reader.ValueTextEquals("index"u8))
                {
                    reader.Read();
                    if (reader.TokenType != JsonTokenType.Number
                        || !reader.TryGetDouble(out double lane)
                        || !double.IsFinite(lane)
                        || Math.Truncate(lane) != lane
                        || lane < int.MinValue
                        || lane > int.MaxValue)
                    {
                        throw new JsonException("Invalid upstream Chat tool index.");
                    }

                    index = (int)lane;
                }
                else if (reader.ValueTextEquals("id"u8))
                {
                    reader.Read();
                    id = ReadNullableText(payload, ref reader) ?? default;
                }
                else if (reader.ValueTextEquals("function"u8))
                {
                    reader.Read();
                    (name, arguments) = ReadToolFunction(payload, ref reader);
                }
                else
                {
                    reader.Skip();
                }
            }

            (tools ??= []).Add(new ChatToolDelta(index, id, name, arguments));
        }

        return tools;
    }

    private static (ConversationText Name, ConversationText Arguments) ReadToolFunction(ConversationJson payload, ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return default;
        }

        Require(reader.TokenType == JsonTokenType.StartObject);
        ConversationText name = default;
        ConversationText arguments = default;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals("name"u8))
            {
                reader.Read();
                name = ReadNullableText(payload, ref reader) ?? default;
            }
            else if (reader.ValueTextEquals("arguments"u8))
            {
                reader.Read();
                arguments = ReadNullableText(payload, ref reader) ?? default;
            }
            else
            {
                reader.Skip();
            }
        }

        return (name, arguments);
    }

    private readonly record struct ChatStreamDelta(
        ConversationText? Reasoning, ConversationText? Content, List<ChatToolDelta>? Tools, ConversationStopReason StopReason);

    private readonly record struct ChatToolDelta(int Lane, ConversationText Id, ConversationText Name, ConversationText Arguments);
}
