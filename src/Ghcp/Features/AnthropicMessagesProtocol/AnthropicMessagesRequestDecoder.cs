using System.Text;
using System.Text.Json;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.WireSelection;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.AnthropicMessagesProtocol;

/// <summary>Decodes validated Messages bytes into IR that borrows the runner's request lease.</summary>
public static partial class AnthropicMessagesRequestDecoder
{
    internal static IReadOnlyList<AnthropicRequestField> KnownFields => Enum.GetValues<AnthropicRequestField>();

    internal static IReadOnlySet<AnthropicRequestField> MappedFields { get; } = new HashSet<AnthropicRequestField>
    {
        AnthropicRequestField.Model,
        AnthropicRequestField.Messages,
        AnthropicRequestField.System,
        AnthropicRequestField.MaxOutputTokens,
        AnthropicRequestField.StopSequences,
        AnthropicRequestField.Streaming,
        AnthropicRequestField.Temperature,
        AnthropicRequestField.TopP,
        AnthropicRequestField.TopK,
        AnthropicRequestField.UserId,
        AnthropicRequestField.FunctionTool,
        AnthropicRequestField.ToolChoice,
        AnthropicRequestField.ReasoningMode,
        AnthropicRequestField.ReasoningBudget,
        AnthropicRequestField.ReasoningEffort,
        AnthropicRequestField.Text,
        AnthropicRequestField.Image,
        AnthropicRequestField.ToolCall,
        AnthropicRequestField.ToolResult,
    };

    public static ConversationRequest Decode(
        RequestBufferLease lease,
        AnthropicMessagesRequestFacts facts,
        string resolvedModel,
        CopilotRequestContext context)
    {
        JsonParseObserver.IrDecode();
        ConversationJson source = lease.Borrow();
        if (facts.HadBom)
        {
            source = source.Slice(3, source.Span.Length - 3);
        }

        var decoder = new MessagesRequestReader(source);
        return decoder.ReadRequest(facts, resolvedModel, SubagentMarker.Apply(context, facts.Marker));
    }

    // Every property name and discriminator the reader switches on, most frequent first.
    private static readonly (byte[] Utf8, string Text)[] KnownTexts = Array.ConvertAll<string, (byte[], string)>(
    [
        "type", "text", "role", "content", "user", "assistant", "name", "input", "id", "tool_use_id", "tool_use",
        "tool_result", "cache_control", "thinking", "signature", "description", "input_schema", "is_error",
        "source", "data", "media_type", "image", "model", "messages", "system", "tools", "tool_choice",
        "max_tokens", "metadata", "user_id", "stream", "temperature", "top_p", "top_k", "stop_sequences",
        "output_config", "output_format", "effort", "format", "schema", "strict", "context_management",
        "service_tier", "budget_tokens", "disable_parallel_tool_use", "enabled", "disabled", "adaptive", "auto",
        "any", "none", "tool", "redacted_thinking", "server_tool_use", "mcp_tool_use", "mcp_tool_result",
        "server_tool_result", "advisor_tool_result", "web_search_tool_result", "web_fetch_tool_result",
        "code_execution_tool_result", "bash_code_execution_tool_result",
        "text_editor_code_execution_tool_result", "tool_search_tool_result", "document", "search_result",
        "title", "citations", "tool_reference", "tool_name", "tool_addition", "tool_removal", "definition",
        "server_name", "url", "file_id", "__proto__",
    ],
    static text => (Encoding.UTF8.GetBytes(text), text));

    private ref partial struct MessagesRequestReader
    {
        private readonly ConversationJson _source;
        private Utf8JsonReader _reader;
        private List<ConversationExtension>? _extensions;

        public MessagesRequestReader(ConversationJson source)
        {
            _source = source;
            _reader = new Utf8JsonReader(source.Span, new JsonReaderOptions { MaxDepth = 1024 });
        }

        public ConversationRequest ReadRequest(AnthropicMessagesRequestFacts facts, string resolvedModel, CopilotRequestContext context)
        {
            ConversationPart[] instructions = [];
            ConversationTurn[] turns = [];
            ConversationToolDeclaration[]? tools = null;
            ConversationToolChoice? toolChoice = null;
            ConversationOutputFormat? format = null;
            ConversationOutputFormat? legacyFormat = null;
            ConversationReasoningMode mode = ConversationReasoningMode.Unspecified;
            double? budget = null;
            ConversationText? effort = null;
            ConversationText? user = null;
            ConversationText? serviceTier = null;
            ConversationJson? metadata = null;
            ConversationJson? contextManagement = null;
            double? maxOutputTokens = null;
            double? temperature = null;
            double? topP = null;
            double? topK = null;
            ConversationText[]? stop = null;
            bool? stream = null;

            _reader.Read(); // Validated root object.
            while (ReadProperty() is { } property)
            {
                switch (property)
                {
                    case "model":
                        break; // The initial facts already have this exact string.
                    case "messages":
                        turns = ReadTurns();
                        break;
                    case "system":
                        instructions = ReadPartSequence("system[*]", stripMarkers: true);
                        break;
                    case "tools":
                        tools = ReadTools();
                        break;
                    case "tool_choice":
                        toolChoice = ReadToolChoice();
                        break;
                    case "thinking":
                        (mode, budget) = ReadThinking();
                        break;
                    case "output_config":
                        (format, effort) = ReadOutputConfig();
                        break;
                    case AnthropicMessagesRequestValidator.LegacyOutputFormatKey when _reader.TokenType != JsonTokenType.Null:
                        legacyFormat = ReadOutputFormat();
                        break;
                    case "metadata":
                        int start = (int)_reader.TokenStartIndex;
                        user = ReadMetadataUser();
                        metadata = _source.Slice(start, (int)_reader.BytesConsumed - start);
                        break;
                    case "context_management":
                        contextManagement = ReadRaw();
                        break;
                    case "service_tier":
                        serviceTier = ReadText();
                        break;
                    case "max_tokens":
                        maxOutputTokens = _reader.GetDouble();
                        break;
                    case "temperature":
                        temperature = _reader.GetDouble();
                        break;
                    case "top_p":
                        topP = _reader.GetDouble();
                        break;
                    case "top_k":
                        topK = _reader.GetDouble();
                        break;
                    case "stop_sequences":
                        stop = ReadStrings();
                        break;
                    case "stream":
                        stream = _reader.GetBoolean();
                        break;
                    default:
                        ReadExtension(property);
                        break;
                }
            }

            return new ConversationRequest(facts.Model, resolvedModel)
            {
                Instructions = instructions,
                Turns = turns,
                Tools = tools,
                ToolChoice = toolChoice,
                Generation = new ConversationGeneration
                {
                    MaxOutputTokens = maxOutputTokens,
                    Temperature = temperature,
                    TopP = topP,
                    TopK = topK,
                    StopSequences = stop,
                },
                Streaming = new ConversationStreaming(stream),
                Reasoning = new ConversationReasoning(mode, budget, effort),
                OutputFormat = format ?? legacyFormat,
                Metadata = new ConversationMetadata
                {
                    User = user,
                    ServiceTier = serviceTier,
                    Raw = metadata,
                    ContextManagement = contextManagement,
                },
                ClientContext = new ConversationClientContext
                {
                    InteractionType = context.InteractionType,
                    InteractionId = context.InteractionId,
                    AgentTaskId = context.AgentTaskId,
                    ParentAgentTaskId = context.ParentAgentTaskId,
                    ClientSessionId = context.ClientSessionId,
                    ClientMachineId = context.ClientMachineId,
                    IsSubagent = facts.HasMarker,
                },
                Extensions = new ConversationExtensions { Fields = _extensions?.ToArray() ?? [] },
            };
        }

        private ConversationTurn[] ReadTurns()
        {
            var turns = new List<ConversationTurn>();
            while (_reader.Read() && _reader.TokenType != JsonTokenType.EndArray)
            {
                ConversationRole role = default;
                ConversationPart[] parts = [];
                bool contentIsString = false;
                while (ReadProperty() is { } property)
                {
                    switch (property)
                    {
                        case "role":
                            role = ReadKnownText() switch
                            {
                                "user" => ConversationRole.User,
                                "assistant" => ConversationRole.Assistant,
                                "system" => ConversationRole.System,
                                _ => throw new JsonException("Unexpected Messages role."),
                            };
                            break;
                        case "content":
                            contentIsString = _reader.TokenType == JsonTokenType.String;
                            parts = ReadPartSequence("messages[*].content[*]", stripMarkers: true);
                            break;
                        default:
                            ReadExtension("messages[*]." + property);
                            break;
                    }
                }

                if (parts.Length != 0)
                {
                    turns.Add(new ConversationTurn(role, parts) { ContentIsString = contentIsString });
                }
            }

            return turns.ToArray();
        }

        private ConversationToolDeclaration[] ReadTools()
        {
            var tools = new List<ConversationToolDeclaration>();
            while (_reader.Read() && _reader.TokenType != JsonTokenType.EndArray)
            {
                int start = (int)_reader.TokenStartIndex;
                ConversationText? type = null;
                ConversationText name = default;
                ConversationText? description = null;
                ConversationJson schema = default;
                bool? strict = null;
                while (ReadProperty() is { } property)
                {
                    switch (property)
                    {
                        case "type":
                            type = ReadOptionalText();
                            break;
                        case "name":
                            name = ReadText();
                            break;
                        case "description":
                            description = ReadText();
                            break;
                        case "input_schema":
                            schema = FilterValidatedObject(ReadRaw());
                            break;
                        case "strict" when _reader.TokenType is JsonTokenType.True or JsonTokenType.False:
                            strict = _reader.GetBoolean();
                            break;
                        default:
                            ReadExtension("tools[*]." + property);
                            break;
                    }
                }

                tools.Add(type is { } tag && tag.Decode() != "custom"
                    ? new ConversationToolDeclaration.BuiltinTool(tag,
                        _source.Slice(start, (int)_reader.BytesConsumed - start), ClientProtocol.AnthropicMessages)
                    : new ConversationToolDeclaration.FunctionTool(name, description, schema, strict));
            }

            return tools.ToArray();
        }

        private ConversationToolChoice ReadToolChoice()
        {
            ConversationToolChoiceKind kind = PeekType() switch
            {
                "auto" => ConversationToolChoiceKind.Auto,
                "none" => ConversationToolChoiceKind.None,
                "any" => ConversationToolChoiceKind.Required,
                "tool" => ConversationToolChoiceKind.Named,
                _ => throw new JsonException("Unexpected Messages tool choice."),
            };
            ConversationText? name = null;
            bool? parallel = null;
            while (ReadProperty() is { } property)
            {
                switch (property)
                {
                    case "type":
                        break;
                    case "name" when kind == ConversationToolChoiceKind.Named:
                        name = ReadText();
                        break;
                    case "disable_parallel_tool_use" when _reader.TokenType is JsonTokenType.True or JsonTokenType.False:
                        parallel = !_reader.GetBoolean();
                        break;
                    default:
                        ReadExtension("tool_choice." + property);
                        break;
                }
            }

            return new ConversationToolChoice(kind, name, parallel);
        }

        private (ConversationReasoningMode, double?) ReadThinking()
        {
            ConversationReasoningMode mode = PeekType() switch
            {
                "disabled" => ConversationReasoningMode.Disabled,
                "enabled" => ConversationReasoningMode.Enabled,
                "adaptive" => ConversationReasoningMode.Adaptive,
                _ => throw new JsonException("Unexpected Messages thinking mode."),
            };
            double? budget = null;
            while (ReadProperty() is { } property)
            {
                switch (property)
                {
                    case "type":
                        break;
                    case "budget_tokens" when mode == ConversationReasoningMode.Enabled:
                        budget = _reader.GetDouble();
                        break;
                    default:
                        ReadExtension("thinking." + property);
                        break;
                }
            }

            return (mode, budget);
        }

        private (ConversationOutputFormat?, ConversationText?) ReadOutputConfig()
        {
            ConversationOutputFormat? format = null;
            ConversationText? effort = null;
            while (ReadProperty() is { } property)
            {
                switch (property)
                {
                    case "format":
                        format = ReadOutputFormat();
                        break;
                    case "effort":
                        effort = ReadOptionalText();
                        break;
                    default:
                        ReadExtension("output_config." + property);
                        break;
                }
            }

            return (format, effort);
        }

        private ConversationOutputFormat.JsonSchemaFormat ReadOutputFormat()
        {
            ConversationJson schema = default;
            ConversationText? name = null;
            ConversationText? description = null;
            bool? strict = null;
            while (ReadProperty() is { } property)
            {
                switch (property)
                {
                    case "schema":
                        schema = FilterValidatedObject(ReadRaw());
                        break;
                    case "name":
                        name = ReadText();
                        break;
                    case "description":
                        description = ReadOptionalText();
                        break;
                    case "strict":
                        strict = _reader.GetBoolean();
                        break;
                    case "type":
                        break; // Validated as json_schema.
                }
            }

            return new ConversationOutputFormat.JsonSchemaFormat(schema, name, description, strict);
        }

        private ConversationText? ReadMetadataUser()
        {
            ConversationText? user = null;
            while (ReadProperty() is { } property)
            {
                if (property == "user_id")
                {
                    user = ReadText();
                }
                else
                {
                    ReadExtension("metadata." + property);
                }
            }

            return user;
        }

        private ConversationText[] ReadStrings()
        {
            var values = new List<ConversationText>();
            while (_reader.Read() && _reader.TokenType != JsonTokenType.EndArray)
            {
                values.Add(ReadText());
            }

            return values.ToArray();
        }

        private ConversationText ReadText() => ConversationText.FromToken(_source, ref _reader);

        private ConversationText? ReadOptionalText() => _reader.TokenType == JsonTokenType.Null ? null : ReadText();

        private ConversationText ReadPromptText()
        {
            ConversationText text = ReadText();
            // Without escapes only a literal spelling can be the marker: skip the second scan for one.
            bool mayContainMarker = _reader.ValueIsEscaped
                ? JsonStringProbe.MayContainMarker(_reader.ValueSpan)
                : _reader.ValueSpan.IndexOf(SubagentMarkerText.PrefixUtf8) >= 0;
            if (!mayContainMarker)
            {
                return text;
            }

            string stripped = SubagentMarkerText.Strip(text.Decode(), out SubagentMarkerPayload? marker);
            return marker is null ? text : ConversationText.FromOwned(stripped);
        }

        private ConversationJson ReadRaw() => _source.ReadValue(ref _reader);

        private ConversationJson ReadExtension(string path)
        {
            ConversationJson value = ReadRaw();
            AddExtension(path, value);
            return value;
        }

        private void AddExtension(string path, ConversationJson value) =>
            (_extensions ??= []).Add(new ConversationExtension(ClientProtocol.AnthropicMessages, path, value));

        private string? ReadProperty()
        {
            if (!_reader.Read() || _reader.TokenType == JsonTokenType.EndObject)
            {
                return null;
            }

            string property = ReadKnownText();
            _reader.Read();
            return property;
        }

        /// <summary>
        /// The `type` of the object the reader is on, read ahead on a copy of the reader because other
        /// properties may precede it. The object is already validated.
        /// </summary>
        private readonly string PeekType()
        {
            Utf8JsonReader ahead = _reader;
            while (ahead.Read() && ahead.TokenType == JsonTokenType.PropertyName)
            {
                bool isType = TokenEquals(ref ahead, "type"u8);
                ahead.Read();
                if (isType)
                {
                    return ReadKnownText(ref ahead);
                }

                ahead.Skip();
            }

            throw new JsonException("A validated Messages object has no type.");
        }

        private string ReadKnownText() => ReadKnownText(ref _reader);

        private static bool TokenEquals(ref Utf8JsonReader reader, ReadOnlySpan<byte> ascii) =>
            reader.ValueIsEscaped
                ? JsonStringProbe.Matches(reader.ValueSpan, ascii)
                : reader.ValueSpan.SequenceEqual(ascii);

        /// <summary>A protocol name or discriminator as its literal; only an unknown one is decoded.</summary>
        private static string ReadKnownText(ref Utf8JsonReader reader)
        {
            foreach ((byte[] utf8, string text) in KnownTexts)
            {
                if (TokenEquals(ref reader, utf8))
                {
                    return text;
                }
            }

            return JsonWireString.Decode(ref reader);
        }
    }
}
