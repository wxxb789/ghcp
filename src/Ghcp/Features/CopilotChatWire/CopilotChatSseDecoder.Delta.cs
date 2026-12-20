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
            if (TextEquals(ref reader, "delta"u8))
            {
                reader.Read();
                payload = choice.ReadValue(ref reader);
            }
            else if (TextEquals(ref reader, "finish_reason"u8))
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
            if (TextEquals(ref reader, "reasoning_text"u8))
            {
                reader.Read();
                reasoning = ReadNullableText(payload, ref reader);
            }
            else if (TextEquals(ref reader, "content"u8))
            {
                reader.Read();
                text = ReadNullableText(payload, ref reader);
            }
            else if (TextEquals(ref reader, "tool_calls"u8))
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
            ToolLaneKey lane = ToolLaneKey.Unindexed;
            ConversationText id = default;
            ConversationText name = default;
            ConversationText arguments = default;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                if (TextEquals(ref reader, "index"u8))
                {
                    reader.Read();
                    if (reader.TokenType == JsonTokenType.Null)
                    {
                        lane = ToolLaneKey.Null;
                    }
                    else
                    {
                        if (reader.TokenType != JsonTokenType.Number
                            || !reader.TryGetDouble(out double laneIndex)
                            || !double.IsFinite(laneIndex)
                            || Math.Truncate(laneIndex) != laneIndex
                            || laneIndex < int.MinValue
                            || laneIndex > int.MaxValue)
                        {
                            throw new JsonException("Invalid upstream Chat tool index.");
                        }

                        lane = ToolLaneKey.FromIndex((int)laneIndex);
                    }
                }
                else if (TextEquals(ref reader, "id"u8))
                {
                    reader.Read();
                    id = ReadNullableText(payload, ref reader) ?? default;
                }
                else if (TextEquals(ref reader, "function"u8))
                {
                    reader.Read();
                    (name, arguments) = ReadToolFunction(payload, ref reader);
                }
                else
                {
                    reader.Skip();
                }
            }

            (tools ??= []).Add(new ChatToolDelta(lane, id, name, arguments));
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
            if (TextEquals(ref reader, "name"u8))
            {
                reader.Read();
                name = ReadNullableText(payload, ref reader) ?? default;
            }
            else if (TextEquals(ref reader, "arguments"u8))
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

    private enum ToolLaneKind : byte
    {
        Unindexed,
        Null,
        Indexed,
    }

    private readonly record struct ToolLaneKey(ToolLaneKind Kind, int Index)
    {
        public static ToolLaneKey Unindexed => new(ToolLaneKind.Unindexed, 0);

        public static ToolLaneKey Null => new(ToolLaneKind.Null, 0);

        public static ToolLaneKey FromIndex(int index) => new(ToolLaneKind.Indexed, index);
    }

    private readonly record struct ChatToolDelta(
        ToolLaneKey Lane, ConversationText Id, ConversationText Name, ConversationText Arguments);
}
