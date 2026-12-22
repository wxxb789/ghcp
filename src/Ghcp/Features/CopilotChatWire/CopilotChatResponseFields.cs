using System.Text;
using System.Text.Json;
using System.Text.Unicode;
using Ghcp.Kernel.Conversation;

namespace Ghcp.Features.CopilotChatWire;

/// <summary>Fields shared by the Chat response and chunk decoders, independent of client protocol.</summary>
internal static class CopilotChatResponseFields
{
    public const string MultipleChoicesEffect = "lossy_multiple_choices_ignored";
    public const string ContentFilterEffect = "lossy_content_filter_mapped_to_refusal";
    public static readonly JsonReaderOptions ReaderOptions = new() { MaxDepth = 1024 };

    /// <summary>Decodes invalid UTF-8 with U+FFFD replacements, matching Response.text().</summary>
    public static ReadOnlyMemory<byte> EnsureValidUtf8(ReadOnlyMemory<byte> bytes)
    {
        if (Utf8.IsValid(bytes.Span))
        {
            return bytes;
        }

        return Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes.Span));
    }

    public static ChatResponseEnvelope ReadEnvelope(ConversationJson body)
    {
        var reader = new Utf8JsonReader(body.Span, ReaderOptions);
        Require(reader.Read() && reader.TokenType == JsonTokenType.StartObject);

        ConversationJson id = default;
        ConversationJson model = default;
        ConversationTokenUsage? usage = null;
        ConversationJson choice = default;
        int? choiceCount = null;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (TextEquals(ref reader, "choices"u8))
            {
                reader.Read();
                choice = ReadChoice(body, ref reader, out int count);
                choiceCount = count;
            }
            else if (TextEquals(ref reader, "id"u8))
            {
                reader.Read();
                id = body.ReadValue(ref reader);
            }
            else if (TextEquals(ref reader, "model"u8))
            {
                reader.Read();
                model = body.ReadValue(ref reader);
            }
            else if (TextEquals(ref reader, "usage"u8))
            {
                reader.Read();
                usage = ReadUsage(ref reader);
            }
            else
            {
                reader.Skip();
            }
        }

        Require(reader.TokenType == JsonTokenType.EndObject && !reader.Read());
        return new ChatResponseEnvelope(id, model, choice, choiceCount, usage);
    }

    public static ConversationText ReadText(ConversationJson source, ref Utf8JsonReader reader)
    {
        Require(reader.TokenType == JsonTokenType.String);
        return ConversationText.FromToken(source, ref reader);
    }

    public static ConversationText? ReadNullableText(ConversationJson source, ref Utf8JsonReader reader) =>
        reader.TokenType == JsonTokenType.Null ? null : ReadText(source, ref reader);

    public static ConversationStopReason ReadStopReason(ref Utf8JsonReader reader, bool streaming)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return ConversationStopReason.None;
        }

        Require(reader.TokenType == JsonTokenType.String);
        return reader.ValueSpan.IsEmpty && streaming ? ConversationStopReason.None
            : TextEquals(ref reader, "stop"u8) ? ConversationStopReason.EndTurn
            : TextEquals(ref reader, "length"u8) ? ConversationStopReason.MaxTokens
            : TextEquals(ref reader, "tool_calls"u8) ? ConversationStopReason.ToolUse
            : TextEquals(ref reader, "content_filter"u8) ? ConversationStopReason.ContentFilter
            : ConversationStopReason.Unmapped;
    }

    /// <summary>
    /// Surrogate-safe <see cref="Utf8JsonReader.ValueTextEquals(ReadOnlySpan{byte})"/> for known field
    /// names: an escaped unpaired UTF-16 surrogate cannot match an ASCII name and must not throw.
    /// </summary>
    public static bool TextEquals(ref Utf8JsonReader reader, ReadOnlySpan<byte> utf8Text)
    {
        if (!reader.ValueIsEscaped)
        {
            return reader.ValueSpan.SequenceEqual(utf8Text);
        }

        try
        {
            return reader.ValueTextEquals(utf8Text);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    public static void Require(bool condition)
    {
        if (!condition)
        {
            throw new JsonException("Invalid upstream Chat Completions response.");
        }
    }

    private static ConversationJson ReadChoice(ConversationJson source, ref Utf8JsonReader reader, out int count)
    {
        Require(reader.TokenType == JsonTokenType.StartArray);
        count = 0;
        double lowest = double.NaN;
        ConversationJson selected = default;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            Require(reader.TokenType == JsonTokenType.StartObject);
            int start = (int)reader.TokenStartIndex;
            double index = double.NaN;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                if (TextEquals(ref reader, "index"u8))
                {
                    reader.Read();
                    index = reader.TokenType == JsonTokenType.Number ? reader.GetDouble() : double.NaN;
                    reader.Skip();
                }
                else
                {
                    reader.Skip();
                }
            }

            // Ties retain their input order, as in the pinned stable choice sort.
            if (count++ == 0 || index < lowest)
            {
                lowest = index;
                selected = source.Slice(start, (int)reader.BytesConsumed - start);
            }
        }

        return selected;
    }

    private static ConversationTokenUsage? ReadUsage(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        Require(reader.TokenType == JsonTokenType.StartObject);
        double? prompt = null;
        double? completion = null;
        double? cached = null;
        bool cachedPresent = false;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (TextEquals(ref reader, "prompt_tokens"u8))
            {
                reader.Read();
                prompt = ReadNumber(ref reader);
            }
            else if (TextEquals(ref reader, "completion_tokens"u8))
            {
                reader.Read();
                completion = ReadNumber(ref reader);
            }
            else if (TextEquals(ref reader, "prompt_tokens_details"u8))
            {
                reader.Read();
                (cachedPresent, cached) = ReadCachedTokens(ref reader);
            }
            else
            {
                reader.Skip();
            }
        }

        return new ConversationTokenUsage((prompt ?? 0) - (cached ?? 0), completion, cached)
        {
            CacheReadInputTokensPresent = cachedPresent,
        };
    }

    private static (bool Present, double? Value) ReadCachedTokens(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return (false, null);
        }

        Require(reader.TokenType == JsonTokenType.StartObject);
        bool present = false;
        double? cached = null;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (TextEquals(ref reader, "cached_tokens"u8))
            {
                reader.Read();
                present = true;
                cached = ReadNumber(ref reader);
            }
            else
            {
                reader.Skip();
            }
        }

        return (present, cached);
    }

    private static double? ReadNumber(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        Require(reader.TokenType == JsonTokenType.Number);
        return reader.GetDouble();
    }

    public readonly record struct ChatResponseEnvelope(
        ConversationJson IdValue,
        ConversationJson ModelValue,
        ConversationJson Choice,
        int? ChoiceCount,
        ConversationTokenUsage? Usage)
    {
        // Only a finite response with choices or a stream's first choice-bearing frame uses these fields.
        public ConversationText Id => ReadMetadata(IdValue);

        public ConversationText Model => ReadMetadata(ModelValue);

        private static ConversationText ReadMetadata(ConversationJson value)
        {
            ReadOnlySpan<byte> bytes = value.Span;
            if (bytes.IsEmpty)
            {
                return default;
            }

            var reader = new Utf8JsonReader(bytes, ReaderOptions);
            reader.Read();
            return ReadText(value, ref reader);
        }
    }
}
