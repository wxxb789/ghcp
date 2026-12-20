using System.Text.Json;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsJson;
using Ghcp.Kernel.ProxyErrors;
using static Ghcp.Features.CopilotChatWire.CopilotChatResponseFields;

namespace Ghcp.Features.CopilotChatWire;

/// <summary>Decodes a finite Chat response onto the canonical conversation boundary.</summary>
public static class CopilotChatResponseDecoder
{
    private static readonly byte[] NullArguments = "null"u8.ToArray();

    public static ConversationResponse Decode(ReadOnlyMemory<byte> body, List<string> effects)
    {
        try
        {
            ReadOnlyMemory<byte> payload = body.Span.StartsWith("\uFEFF"u8) ? body[3..] : body;
            payload = EnsureValidUtf8(payload);
            ChatResponseEnvelope envelope = ReadEnvelope(ConversationJson.BorrowFrame(payload));
            if (envelope.ChoiceCount is null or 0)
            {
                // Goal 0007's messages-chat-no-choices delta only changes the absent-key case.
                throw new ProxyErrorException(envelope.ChoiceCount is null
                    ? new ProxyError(ProxyErrorKind.Internal, 500, "Upstream response contained no choices")
                    : new ProxyError(ProxyErrorKind.TranslationFailure, 502, "Upstream response contained no choices"));
            }

            if (envelope.ChoiceCount > 1)
            {
                effects.Add(MultipleChoicesEffect);
            }

            var reader = new Utf8JsonReader(envelope.Choice.Span, ReaderOptions);
            reader.Read();
            ConversationJson message = default;
            ConversationStopReason stop = ConversationStopReason.Unmapped;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                if (TextEquals(ref reader, "message"u8))
                {
                    reader.Read();
                    message = envelope.Choice.ReadValue(ref reader);
                }
                else if (TextEquals(ref reader, "finish_reason"u8))
                {
                    reader.Read();
                    stop = ReadStopReason(ref reader, streaming: false);
                }
                else
                {
                    reader.Skip();
                }
            }

            if (stop == ConversationStopReason.ContentFilter)
            {
                effects.Add(ContentFilterEffect);
            }

            return new ConversationResponse(envelope.Id, envelope.Model, ReadMessage(message), stop, envelope.Usage ?? default);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            throw new ProxyErrorException(ProxyError.Internal("Invalid upstream Chat Completions response."));
        }
    }

    private static ConversationPart[] ReadMessage(ConversationJson message)
    {
        var reader = new Utf8JsonReader(message.Span, ReaderOptions);
        Require(reader.Read() && reader.TokenType == JsonTokenType.StartObject);
        ConversationText? reasoning = null;
        ConversationJson content = default;
        ConversationJson tools = default;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (TextEquals(ref reader, "reasoning_text"u8))
            {
                reader.Read();
                reasoning = ReadNullableText(message, ref reader);
            }
            else if (TextEquals(ref reader, "content"u8))
            {
                reader.Read();
                content = message.ReadValue(ref reader);
            }
            else if (TextEquals(ref reader, "tool_calls"u8))
            {
                reader.Read();
                tools = message.ReadValue(ref reader);
            }
            else
            {
                reader.Skip();
            }
        }

        var parts = new List<ConversationPart>();
        if (reasoning is { IsEmpty: false } thinking)
        {
            parts.Add(new ConversationPart.ReasoningPart(thinking));
        }

        AppendContent(content, parts);
        AppendTools(tools, parts);
        return parts.ToArray();
    }

    private static void AppendContent(ConversationJson content, List<ConversationPart> parts)
    {
        if (content.IsEmpty)
        {
            return;
        }

        var reader = new Utf8JsonReader(content.Span, ReaderOptions);
        Require(reader.Read());
        if (reader.TokenType == JsonTokenType.Null)
        {
            return;
        }

        if (reader.TokenType == JsonTokenType.String)
        {
            ConversationText text = ReadText(content, ref reader);
            if (!text.IsEmpty)
            {
                parts.Add(new ConversationPart.TextPart(text));
            }

            return;
        }

        Require(reader.TokenType == JsonTokenType.StartArray);
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            Require(reader.TokenType == JsonTokenType.StartObject);
            ConversationText type = default;
            ConversationText text = default;
            ConversationJson image = default;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                if (TextEquals(ref reader, "type"u8))
                {
                    reader.Read();
                    type = ReadText(content, ref reader);
                }
                else if (TextEquals(ref reader, "text"u8))
                {
                    reader.Read();
                    text = ReadText(content, ref reader);
                }
                else if (TextEquals(ref reader, "image_url"u8))
                {
                    reader.Read();
                    image = content.ReadValue(ref reader);
                }
                else
                {
                    reader.Skip();
                }
            }

            parts.Add(type.Decode() switch
            {
                "text" => new ConversationPart.TextPart(text),
                "image_url" => ReadImage(image),
                _ => throw new JsonException("Unsupported upstream Chat content part."),
            });
        }
    }

    private static ConversationPart.ImagePart ReadImage(ConversationJson image)
    {
        var reader = new Utf8JsonReader(image.Span, ReaderOptions);
        Require(reader.Read() && reader.TokenType == JsonTokenType.StartObject);
        ConversationText url = default;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (TextEquals(ref reader, "url"u8))
            {
                reader.Read();
                url = ReadText(image, ref reader);
            }
            else
            {
                reader.Skip();
            }
        }

        // Pinned openai-normalizer.ts:16-49 recognizes a nonempty media type and data, not a decoded image.
        ReadOnlySpan<char> value = url.Decode();
        const string prefix = "data:";
        const string separator = ";base64,";
        int mediaEnd = value.LastIndexOf(separator, StringComparison.Ordinal);
        if (!value.StartsWith(prefix, StringComparison.Ordinal) || mediaEnd <= prefix.Length
            || mediaEnd + separator.Length == value.Length || value.IndexOfAny("\r\n\u2028\u2029") >= 0)
        {
            throw BadGateway("OpenAI image_url must be a data URL");
        }

        string media = value[prefix.Length..mediaEnd].ToString();
        if (media is not ("image/jpeg" or "image/png" or "image/gif" or "image/webp"))
        {
            throw BadGateway($"Unsupported image media type: {media}");
        }

        return new ConversationPart.ImagePart(url, null, ConversationText.FromOwned(media));
    }

    private static void AppendTools(ConversationJson tools, List<ConversationPart> parts)
    {
        if (tools.IsEmpty)
        {
            return;
        }

        var reader = new Utf8JsonReader(tools.Span, ReaderOptions);
        Require(reader.Read());
        if (reader.TokenType == JsonTokenType.Null)
        {
            return;
        }

        Require(reader.TokenType == JsonTokenType.StartArray);
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            Require(reader.TokenType == JsonTokenType.StartObject);
            ConversationText id = default;
            ConversationJson function = default;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                if (TextEquals(ref reader, "id"u8))
                {
                    reader.Read();
                    id = ReadText(tools, ref reader);
                }
                else if (TextEquals(ref reader, "function"u8))
                {
                    reader.Read();
                    function = tools.ReadValue(ref reader);
                }
                else
                {
                    reader.Skip();
                }
            }

            parts.Add(ReadToolCall(id, function));
        }
    }

    private static ConversationPart.ToolCallPart ReadToolCall(ConversationText id, ConversationJson function)
    {
        var reader = new Utf8JsonReader(function.Span, ReaderOptions);
        Require(reader.Read() && reader.TokenType == JsonTokenType.StartObject);
        ConversationText name = default;
        ConversationText arguments = default;
        bool argumentsNull = false;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (TextEquals(ref reader, "name"u8))
            {
                reader.Read();
                name = ReadText(function, ref reader);
            }
            else if (TextEquals(ref reader, "arguments"u8))
            {
                reader.Read();
                if (reader.TokenType == JsonTokenType.String)
                {
                    arguments = ReadText(function, ref reader);
                    argumentsNull = false;
                }
                else if (reader.TokenType == JsonTokenType.Null)
                {
                    arguments = default;
                    argumentsNull = true;
                }
                else
                {
                    reader.Skip();
                }
            }
            else
            {
                reader.Skip();
            }
        }

        if (argumentsNull)
        {
            return new ConversationPart.ToolCallPart(id, name, ConversationJson.FromOwned(NullArguments));
        }

        try
        {
            byte[] canonical = JsJsonWriter.Canonicalize(arguments.Decode());
            return new ConversationPart.ToolCallPart(id, name, ConversationJson.FromOwned(canonical));
        }
        catch (JsonException)
        {
            throw BadGateway($"Invalid upstream tool arguments for tool \"{name.Decode()}\"");
        }
    }

    private static ProxyErrorException BadGateway(string message) =>
        new(new ProxyError(ProxyErrorKind.TranslationFailure, 502, message));
}
