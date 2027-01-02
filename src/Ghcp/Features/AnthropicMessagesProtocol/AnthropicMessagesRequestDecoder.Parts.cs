using System.Buffers;
using System.Text;
using System.Text.Json;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.AnthropicMessagesProtocol;

public static partial class AnthropicMessagesRequestDecoder
{
    private ref partial struct MessagesRequestReader
    {
        private ConversationPart[] ReadPartSequence(string path, bool stripMarkers)
        {
            if (_reader.TokenType == JsonTokenType.String)
            {
                ConversationText text = stripMarkers ? ReadPromptText() : ReadText();
                return stripMarkers && text.IsEmpty ? [] : [new ConversationPart.TextPart(text)];
            }

            var parts = new List<ConversationPart>();
            while (_reader.Read() && _reader.TokenType != JsonTokenType.EndArray)
            {
                ConversationPart? part = ReadPart(path, stripMarkers);
                if (part is not null)
                {
                    parts.Add(part);
                }
            }

            return parts.ToArray();
        }

        private ConversationPart? ReadPart(string path, bool stripMarkers)
        {
            // Look up only the already-validated discriminator. `content` may precede `type`:
            // regular tool results have typed parts but server results are opaque JSON, so the
            // reader must know which grammar to use before reaching the value, without rewinding.
            string type = PeekType();
            if (type == "text")
            {
                ConversationText text = ReadTextBlock(path, stripMarkers, out ConversationJson? cache, out ConversationJson? citations);
                if (stripMarkers && text.IsEmpty)
                {
                    if (cache is { } cacheValue)
                    {
                        AddExtension(path + ".cache_control", cacheValue);
                    }

                    if (citations is { } citationsValue)
                    {
                        AddExtension(path + ".citations", citationsValue);
                    }

                    return null;
                }

                return new ConversationPart.TextPart(text) { CacheHint = cache, Citations = citations };
            }

            bool call = type is "tool_use" or "server_tool_use" or "mcp_tool_use";
            bool result = type is "tool_result" or "mcp_tool_result";
            bool serverResult = !result && type.EndsWith("_tool_result", StringComparison.Ordinal);
            ConversationText? name = null;
            ConversationText? serverName = null;
            ConversationText id = default;
            ConversationText source = default;
            ConversationText? title = null;
            ConversationText[] searchContent = [];
            ConversationText? summary = null;
            ConversationPart[] resultParts = [];
            ConversationJson rawInput = default;
            ConversationJson? resultJson = null;
            ConversationText? resultText = null;
            ConversationJson? definition = null;
            ConversationJson? cacheHint = null;
            bool? isError = null;
            ConversationText? imageMediaType = null;
            ConversationText? imageData = null;
            ConversationText? documentText = null;
            ConversationText? documentUrl = null;
            ConversationText? documentFileId = null;
            ConversationText? documentData = null;
            ConversationText? documentMediaType = null;
            ConversationText? signature = null;
            ConversationText? redactedData = null;

            while (ReadProperty() is { } property)
            {
                switch (property)
                {
                    case "type":
                        break;
                    case "source" when type == "image":
                        (imageMediaType, imageData) = ReadImageSource(path);
                        break;
                    case "source" when type == "document":
                        (source, documentText, documentUrl, documentFileId, documentData, documentMediaType) =
                            ReadDocumentSource(path);
                        break;
                    case "source" when type == "search_result":
                        source = ReadText();
                        break;
                    case "title" when type is "search_result" or "document" && _reader.TokenType == JsonTokenType.String:
                        title = ReadText();
                        break;
                    case "content" when type == "search_result":
                        searchContent = ReadSearchContent(path);
                        break;
                    case "content" when result:
                        if (_reader.TokenType == JsonTokenType.String)
                        {
                            resultText = ReadText();
                            resultParts = [new ConversationPart.TextPart(resultText.Value)];
                        }
                        else
                        {
                            resultParts = ReadPartSequence(ContentPath(path), stripMarkers: false);
                        }

                        break;
                    case "content" when serverResult:
                        if (_reader.TokenType == JsonTokenType.String)
                        {
                            resultText = ReadText();
                            resultParts = [new ConversationPart.TextPart(resultText.Value)];
                        }
                        else
                        {
                            resultJson = ReadRaw();
                        }

                        break;
                    case "id" when call:
                    case "tool_use_id" when result || serverResult:
                        id = ReadText();
                        break;
                    case "name" when call:
                    case "tool_name" when type == "tool_reference":
                        name = ReadText();
                        break;
                    case "input" when call:
                        rawInput = FilterValidatedObject(ReadRaw());
                        break;
                    case "is_error" when result || serverResult:
                        isError = _reader.GetBoolean();
                        break;
                    case "thinking" when type == "thinking":
                        summary = ReadText();
                        break;
                    case "signature" when type == "thinking":
                        signature = ReadText();
                        break;
                    case "data" when type == "redacted_thinking":
                        redactedData = ReadText();
                        break;
                    case "tool" when type is "tool_addition" or "tool_removal":
                        (name, serverName) = ReadToolChange(path);
                        break;
                    case "definition" when type == "tool_addition":
                        definition = ReadRaw();
                        break;
                    case "cache_control":
                        cacheHint = ReadRaw();
                        break;
                    default:
                        ReadExtension(path + "." + property);
                        break;
                }
            }

            ConversationPart part = type switch
            {
                "image" => new ConversationPart.ImagePart(null, imageData, imageMediaType),
                "document" => new ConversationPart.DocumentPart(
                    source, title, documentText, documentUrl, documentFileId, documentData, documentMediaType),
                "search_result" => new ConversationPart.SearchResultPart(source, title!.Value, searchContent),
                "tool_use" => new ConversationPart.ToolCallPart(id, name!.Value, rawInput),
                "server_tool_use" => new ConversationPart.ToolCallPart(id, name!.Value, rawInput, ConversationToolCallKind.Builtin),
                "mcp_tool_use" => new ConversationPart.ToolCallPart(id, name!.Value, rawInput, ConversationToolCallKind.Mcp),
                "thinking" => new ConversationPart.ReasoningPart(summary)
                {
                    Carrier = ConversationOpaqueCarrierCodec.Decode(signature.GetValueOrDefault()),
                },
                "redacted_thinking" => new ConversationPart.ReasoningPart
                {
                    Carrier = new ConversationOpaqueCarrier(
                        default,
                        ConversationCarrierKind.Redacted,
                        EncryptedContent: redactedData),
                },
                "tool_addition" => new ConversationPart.ToolAdditionPart(name.GetValueOrDefault(), serverName, definition),
                "tool_removal" => new ConversationPart.ToolRemovalPart(name.GetValueOrDefault(), serverName),
                "tool_reference" => new ConversationPart.ToolReferencePart(name!.Value),
                _ when result || serverResult => new ConversationPart.ToolResultPart(id, resultParts, isError, resultJson)
                {
                    ContentText = resultText,
                },
                _ => throw new JsonException("Unexpected Messages content block."),
            };

            return cacheHint is null ? part : part with { CacheHint = cacheHint };
        }

        /// <summary>
        /// The path of a block's content items. Every depth the schema allows is a literal, so a path is
        /// only built when an extension is recorded under it.
        /// </summary>
        private static string ContentPath(string path) => path switch
        {
            "system[*]" => "system[*].content[*]",
            "messages[*].content[*]" => "messages[*].content[*].content[*]",
            "messages[*].content[*].content[*]" => "messages[*].content[*].content[*].content[*]",
            _ => path + ".content[*]",
        };

        private ConversationText ReadTextBlock(
            string path,
            bool stripMarkers,
            out ConversationJson? cacheHint,
            out ConversationJson? citations)
        {
            ConversationText text = default;
            cacheHint = null;
            citations = null;
            while (ReadProperty() is { } property)
            {
                switch (property)
                {
                    case "type":
                        break;
                    case "text":
                        text = stripMarkers ? ReadPromptText() : ReadText();
                        break;
                    case "cache_control":
                        cacheHint = ReadRaw();
                        break;
                    case "citations":
                        citations = ReadRaw();
                        break;
                    default:
                        ReadExtension(path + "." + property);
                        break;
                }
            }

            return text;
        }

        private (ConversationText MediaType, ConversationText Data) ReadImageSource(string path)
        {
            ConversationText mediaType = default;
            ConversationText data = default;
            while (ReadProperty() is { } property)
            {
                switch (property)
                {
                    case "type":
                        break; // Validated as base64.
                    case "media_type":
                        mediaType = ReadText();
                        break;
                    case "data":
                        data = ReadText();
                        break;
                    default:
                        ReadExtension(path + ".source." + property);
                        break;
                }
            }

            return (mediaType, data);
        }

        private (
            ConversationText Type,
            ConversationText? Text,
            ConversationText? Url,
            ConversationText? FileId,
            ConversationText? Data,
            ConversationText? MediaType) ReadDocumentSource(string path)
        {
            ConversationText? sourceType = null;
            ConversationText? data = null;
            ConversationText? content = null;
            ConversationText? url = null;
            ConversationText? file = null;
            ConversationText? mediaType = null;
            while (ReadProperty() is { } property)
            {
                // source is a loose JSON object, not the image schema.
                switch (property)
                {
                    case "type" when _reader.TokenType == JsonTokenType.String:
                        sourceType = ReadText();
                        break;
                    case "data" when _reader.TokenType == JsonTokenType.String:
                        data = ReadText();
                        break;
                    case "content" when _reader.TokenType == JsonTokenType.String:
                        content = ReadText();
                        break;
                    case "content" when _reader.TokenType == JsonTokenType.StartArray:
                        content = ReadDocumentContent(path);
                        break;
                    case "url" when _reader.TokenType == JsonTokenType.String:
                        url = ReadText();
                        break;
                    case "file_id" when _reader.TokenType == JsonTokenType.String:
                        file = ReadText();
                        break;
                    case "media_type" when _reader.TokenType == JsonTokenType.String:
                        mediaType = ReadText();
                        break;
                    default:
                        ReadExtension(path + ".source." + property);
                        break;
                }
            }

            ConversationText type = sourceType ?? ConversationText.FromOwned("unknown");
            ConversationText? text = type.Decode() switch { "text" => data, "content" => content, _ => null };
            return (type, text, url, file, data, mediaType);
        }

        // Zod's jsonObjectSchema rebuilds a validated object, dropping an own `__proto__` key at
        // the object's top level while leaving nested unknown values untouched.
        private static ConversationJson FilterValidatedObject(ConversationJson raw)
        {
            ReadOnlySpan<byte> span = raw.Span;
            if (span.IndexOf("proto"u8) < 0 && span.IndexOf("\\u"u8) < 0)
            {
                return raw;
            }

            var options = new JsonReaderOptions { MaxDepth = 1024 };
            var reader = new Utf8JsonReader(span, options);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return raw;
            }

            bool found = false;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                found |= TokenEquals(ref reader, "__proto__"u8);
                reader.Read();
                reader.Skip();
            }

            if (!found)
            {
                return raw;
            }

            var output = new ArrayBufferWriter<byte>();
            AppendBytes(output, "{"u8);
            reader = new Utf8JsonReader(span, options);
            reader.Read();
            bool first = true;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                int nameStart = checked((int)reader.TokenStartIndex);
                bool skip = TokenEquals(ref reader, "__proto__"u8);
                int nameEnd = JsonStringEnd(span, nameStart);
                reader.Read();
                int valueStart = checked((int)reader.TokenStartIndex);
                reader.Skip();
                int valueEnd = checked((int)reader.BytesConsumed);
                if (skip)
                {
                    continue;
                }

                if (!first)
                {
                    AppendBytes(output, ","u8);
                }

                AppendBytes(output, span[nameStart..nameEnd]);
                AppendBytes(output, ":"u8);
                AppendBytes(output, span[valueStart..valueEnd]);
                first = false;
            }

            AppendBytes(output, "}"u8);
            return ConversationJson.FromOwned(output.WrittenMemory.ToArray());
        }

        private static void AppendBytes(ArrayBufferWriter<byte> output, ReadOnlySpan<byte> bytes)
        {
            bytes.CopyTo(output.GetSpan(bytes.Length));
            output.Advance(bytes.Length);
        }

        private static int JsonStringEnd(ReadOnlySpan<byte> span, int start)
        {
            int index = start + 1;
            while (index < span.Length)
            {
                byte value = span[index++];
                if (value == (byte)'\\')
                {
                    index++;
                }
                else if (value == (byte)'"')
                {
                    return index;
                }
            }

            throw new JsonException("Unterminated JSON property name.");
        }

        private ConversationText ReadDocumentContent(string path)
        {
            StringBuilder? text = null;
            while (_reader.Read() && _reader.TokenType != JsonTokenType.EndArray)
            {
                if (_reader.TokenType != JsonTokenType.StartObject)
                {
                    _reader.Skip();
                    continue;
                }

                while (ReadProperty() is { } property)
                {
                    if (property == "text" && _reader.TokenType == JsonTokenType.String)
                    {
                        string value = SubagentMarkerText.TrimStartJs(SubagentMarkerText.TrimEndJs(ReadText().Decode()));
                        if (value.Length != 0)
                        {
                            if (text is null)
                            {
                                text = new StringBuilder(value);
                            }
                            else
                            {
                                text.Append('\n').Append(value);
                            }
                        }
                    }
                    else if (property == "type")
                    {
                        _reader.Skip();
                    }
                    else
                    {
                        ReadExtension(path + ".source.content[*]." + property);
                    }
                }
            }

            return text is null ? default : ConversationText.FromOwned(text.ToString());
        }

        private ConversationText[] ReadSearchContent(string path)
        {
            var values = new List<ConversationText>();
            string contentPath = ContentPath(path);
            while (_reader.Read() && _reader.TokenType != JsonTokenType.EndArray)
            {
                ConversationText value = ReadTextBlock(
                    contentPath,
                    stripMarkers: false,
                    out ConversationJson? cacheHint,
                    out ConversationJson? citations);
                if (cacheHint is { } hint)
                {
                    AddExtension(contentPath + ".cache_control", hint);
                }

                if (citations is { } citation)
                {
                    AddExtension(contentPath + ".citations", citation);
                }

                values.Add(value);
            }

            return values.ToArray();
        }

        private (ConversationText? Name, ConversationText? ServerName) ReadToolChange(string path)
        {
            ConversationText? name = null;
            ConversationText? serverName = null;
            while (ReadProperty() is { } property)
            {
                switch (property)
                {
                    case "type":
                        break;
                    case "name":
                        name = ReadText();
                        break;
                    case "server_name":
                        serverName = ReadText();
                        break;
                    default:
                        ReadExtension(path + ".tool." + property);
                        break;
                }
            }

            return (name, serverName);
        }
    }
}
