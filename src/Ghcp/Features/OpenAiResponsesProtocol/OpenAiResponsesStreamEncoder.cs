using System.Buffers;
using System.Text;
using System.Text.Json;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.OpenAiResponsesProtocol;

/// <summary>Writes one bridge stream's Responses SSE events; mirrors the reference ChatToResponses stream translator.</summary>
public sealed class OpenAiResponsesStreamEncoder : IDisposable
{
    private sealed class MessagePartState
    {
        public bool Refusal { get; init; }

        public int ContentIndex { get; init; }

        public StringBuilder Text { get; } = new();

        public string TextValue => Text.ToString();
    }

    private sealed class MessageState
    {
        public string Id { get; init; } = string.Empty;

        public int OutputIndex { get; init; }

        public List<MessagePartState> Parts { get; } = [];

        public string? Phase { get; set; }
    }

    private sealed class StreamLane
    {
        public required OpenAiResponsesResponseEncoder.ToolState Tool { get; init; }

        public bool Opened { get; set; }

        public int EmittedArgumentLength { get; set; }
    }

    private sealed class ReasoningState
    {
        public string Id { get; init; } = string.Empty;

        public int OutputIndex { get; init; }

        public StringBuilder Text { get; } = new();

        public bool PartAdded { get; set; }

        public bool Completed { get; set; }

        public string TextValue => Text.ToString();
    }

    private readonly OpenAiResponsesBridgeContext _context;
    private readonly string? _modelOverride;
    private readonly IBufferWriter<byte> _output;
    private readonly Utf8JsonWriter _writer;
    private readonly string _responseId;
    private readonly List<object> _outputStates = [];
    private readonly List<StreamLane> _allLanes = [];
    private readonly Dictionary<int, StreamLane> _lanesByKey = [];
    private readonly Dictionary<int, ReasoningState> _reasoningByIndex = [];
    private MessageState? _message;
    private string _model;
    private long _createdAt;
    private string? _phase;
    private ConversationTokenUsage? _usage;
    private int _nextSequenceNumber;
    private int _nextOutputIndex;
    private bool _responseCreated;
    private bool _done;

    public OpenAiResponsesStreamEncoder(
        IBufferWriter<byte> output,
        OpenAiResponsesBridgeContext context,
        string? modelOverride = null,
        TimeProvider? timeProvider = null)
    {
        _output = output;
        _context = context;
        _modelOverride = modelOverride;
        _writer = new Utf8JsonWriter(output);
        _responseId = OpenAiResponsesResponseEncoder.ResponseId("resp");
        _createdAt = (timeProvider ?? TimeProvider.System).GetUtcNow().ToUnixTimeSeconds();
        _model = modelOverride ?? context.RequestModel;
    }

    public void Dispose() => _writer.Dispose();

    public void Write(ConversationStreamEvent item)
    {
        if (_done)
        {
            return;
        }

        try
        {
            switch (item.Kind)
            {
                case ConversationStreamEventKind.ResponseStarted:
                    OnResponseStarted(item);
                    break;
                case ConversationStreamEventKind.PartStarted:
                    OnPartStarted(item);
                    break;
                case ConversationStreamEventKind.ReasoningDelta:
                    OnReasoningDelta(item.Index, item.Text);
                    break;
                case ConversationStreamEventKind.PartCompleted:
                    OnPartCompleted(item.Index);
                    break;
                case ConversationStreamEventKind.TextDelta:
                    OnMessageDelta(item.Index, false, item.Text);
                    break;
                case ConversationStreamEventKind.RefusalDelta:
                    OnMessageDelta(item.Index, true, item.RefusalText);
                    break;
                case ConversationStreamEventKind.PhaseChanged:
                    _phase = item.Phase.Decode();
                    if (_message is not null)
                    {
                        _message.Phase = _phase;
                    }

                    break;
                case ConversationStreamEventKind.ToolArgumentsDelta:
                    OnToolArgumentsDelta(item.Index, item.Text);
                    break;
                case ConversationStreamEventKind.UsageUpdated:
                    _usage = item.Usage;
                    break;
                case ConversationStreamEventKind.ResponseCompleted:
                    OnResponseCompleted(item);
                    break;
                case ConversationStreamEventKind.StreamFailed:
                    Fail(item.Error!);
                    break;
            }
        }
        catch (ProxyErrorException exception)
        {
            Fail(exception.Error);
        }
    }

    private void OnResponseStarted(ConversationStreamEvent item)
    {
        if (_responseCreated)
        {
            return;
        }

        if (_modelOverride is null && item.Model is { IsEmpty: false } model)
        {
            _model = model.Decode();
        }

        if (item.Created is { } created)
        {
            _createdAt = created;
        }

        EnsureResponseCreated();
    }

    private void EnsureResponseCreated()
    {
        if (_responseCreated)
        {
            return;
        }

        _responseCreated = true;
        WriteEnvelopeEvent("response.created", "in_progress", static _ => { }, string.Empty, null, null, null);
        WriteEnvelopeEvent("response.in_progress", "in_progress", static _ => { }, string.Empty, null, null, null);
    }

    private void OnPartStarted(ConversationStreamEvent item)
    {
        switch (item.PartKind)
        {
            case ConversationStreamPartKind.Text:
            case ConversationStreamPartKind.Refusal:
                OnMessagePartStarted(item.Index, item.PartKind == ConversationStreamPartKind.Refusal);
                break;
            case ConversationStreamPartKind.ToolCall:
                OnToolStarted(item);
                break;
            case ConversationStreamPartKind.Reasoning:
                OnReasoningStarted(item.Index);
                break;
        }
    }

    private void OnReasoningStarted(int partIndex)
    {
        if (_reasoningByIndex.ContainsKey(partIndex))
        {
            return;
        }

        var state = new ReasoningState
        {
            Id = OpenAiResponsesResponseEncoder.ResponseId("rs"),
            OutputIndex = _nextOutputIndex++,
        };
        _reasoningByIndex[partIndex] = state;
        _outputStates.Add(state);
        EmitEvent("response.output_item.added", writer =>
        {
            writer.WriteNumber("output_index", state.OutputIndex);
            writer.WritePropertyName("item");
            OpenAiResponsesResponseEncoder.WriteReasoningItem(writer, state.Id, null, "in_progress");
        });
    }

    private void OnReasoningDelta(int partIndex, ConversationText text)
    {
        if (!_reasoningByIndex.TryGetValue(partIndex, out ReasoningState? state))
        {
            return;
        }

        string delta = text.Decode();
        if (!state.PartAdded)
        {
            state.PartAdded = true;
            EmitEvent("response.reasoning_summary_part.added", writer =>
            {
                writer.WriteString("item_id", state.Id);
                writer.WriteNumber("output_index", state.OutputIndex);
                writer.WriteNumber("summary_index", 0);
                writer.WriteStartObject("part");
                writer.WriteString("type", "summary_text");
                writer.WriteString("text", string.Empty);
                writer.WriteEndObject();
            });
        }

        state.Text.Append(delta);
        EmitEvent("response.reasoning_summary_text.delta", writer =>
        {
            writer.WriteString("item_id", state.Id);
            writer.WriteNumber("output_index", state.OutputIndex);
            writer.WriteNumber("summary_index", 0);
            writer.WriteString("delta", delta);
        });
    }

    private void OnPartCompleted(int partIndex)
    {
        if (_reasoningByIndex.TryGetValue(partIndex, out ReasoningState? state))
        {
            CompleteReasoning(state);
        }
    }

    private void CompleteReasoning(ReasoningState state)
    {
        if (state.Completed)
        {
            return;
        }

        state.Completed = true;
        EmitEvent("response.reasoning_summary_text.done", writer =>
        {
            writer.WriteString("item_id", state.Id);
            writer.WriteNumber("output_index", state.OutputIndex);
            writer.WriteNumber("summary_index", 0);
            writer.WriteString("text", state.TextValue);
        });
        EmitEvent("response.reasoning_summary_part.done", writer =>
        {
            writer.WriteString("item_id", state.Id);
            writer.WriteNumber("output_index", state.OutputIndex);
            writer.WriteNumber("summary_index", 0);
            writer.WriteStartObject("part");
            writer.WriteString("type", "summary_text");
            writer.WriteString("text", state.TextValue);
            writer.WriteEndObject();
        });
        EmitEvent("response.output_item.done", writer =>
        {
            writer.WriteNumber("output_index", state.OutputIndex);
            writer.WritePropertyName("item");
            OpenAiResponsesResponseEncoder.WriteReasoningItem(writer, state.Id, state.TextValue, "completed");
        });
    }

    private void OnMessagePartStarted(int contentIndex, bool refusal)
    {
        if (_message is null)
        {
            _message = new MessageState
            {
                Id = OpenAiResponsesResponseEncoder.ResponseId("msg"),
                OutputIndex = _nextOutputIndex++,
                Phase = _phase,
            };
            _outputStates.Add(_message);
            EmitEvent("response.output_item.added", writer =>
            {
                writer.WriteNumber("output_index", _message.OutputIndex);
                writer.WritePropertyName("item");
                WriteMessageItem(writer, _message, "in_progress");
            });
        }

        if (_message.Parts.Any(part => part.ContentIndex == contentIndex))
        {
            return;
        }

        var newPart = new MessagePartState { Refusal = refusal, ContentIndex = contentIndex };
        _message.Parts.Add(newPart);
        EmitEvent("response.content_part.added", writer =>
        {
            writer.WriteNumber("output_index", _message.OutputIndex);
            writer.WriteString("item_id", _message.Id);
            writer.WriteNumber("content_index", contentIndex);
            writer.WritePropertyName("part");
            WriteEmptyPart(writer, refusal);
        });
    }

    private void OnMessageDelta(int contentIndex, bool refusal, ConversationText text)
    {
        if (_message is null)
        {
            return;
        }

        MessagePartState? part = _message.Parts.Find(candidate => candidate.ContentIndex == contentIndex);
        if (part is null || part.Refusal != refusal)
        {
            return;
        }

        string value = text.Decode();
        part.Text.Append(value);
        EmitEvent(refusal ? "response.refusal.delta" : "response.output_text.delta", writer =>
        {
            writer.WriteNumber("output_index", _message.OutputIndex);
            writer.WriteString("item_id", _message.Id);
            writer.WriteNumber("content_index", part.ContentIndex);
            writer.WriteString("delta", value);
        });
    }

    private void OnToolStarted(ConversationStreamEvent item)
    {
        int key = item.Index;
        if (_lanesByKey.TryGetValue(key, out StreamLane? existing))
        {
            return;
        }

        var lane = new StreamLane
        {
            Tool = new OpenAiResponsesResponseEncoder.ToolState
            {
                UpstreamId = item.CallId is { } callId ? callId.Decode() : string.Empty,
                Name = item.Name is { } name ? name.Decode() : string.Empty,
            },
        };
        _lanesByKey[key] = lane;
        _allLanes.Add(lane);
        OpenAiResponsesResponseEncoder.ToolState tool = lane.Tool;
        if (tool.Name.Length > 0)
        {
            tool.Metadata = OpenAiResponsesResponseEncoder.ResolveMetadata(_context, tool.Name);
            if (tool.Metadata is null)
            {
                throw OpenAiResponsesResponseEncoder.Invalid(
                    "Upstream Chat Completions returned an unknown tool call.",
                    "unknown_upstream_tool");
            }
        }

        if (tool.Name.Length == 0 || tool.UpstreamId.Length == 0 || tool.Metadata is null)
        {
            return;
        }

        OpenTool(lane);
    }

    private void OpenTool(StreamLane lane)
    {
        if (lane.Opened)
        {
            return;
        }

        OpenAiResponsesResponseEncoder.ToolState tool = lane.Tool;
        lane.Opened = true;
        tool.OutputIndex = _nextOutputIndex++;
        tool.ItemId = OpenAiResponsesResponseEncoder.ResponseId(
            tool.Metadata!.Kind == OpenAiResponsesBridgeToolKind.Custom ? "ctc" : "fc");
        tool.CallId = tool.UpstreamId;
        _outputStates.Add(lane);
        EmitEvent("response.output_item.added", writer =>
        {
            writer.WriteNumber("output_index", tool.OutputIndex!.Value);
            writer.WritePropertyName("item");
            OpenAiResponsesResponseEncoder.WriteToolItem(
                writer,
                tool,
                "in_progress",
                new OpenAiResponsesResponseEncoder.ToolValidation(false));
        });
        if (tool.Metadata!.Kind == OpenAiResponsesBridgeToolKind.Function
            && tool.Arguments.Length > lane.EmittedArgumentLength)
        {
            string delta = tool.Arguments.ToString(lane.EmittedArgumentLength, tool.Arguments.Length - lane.EmittedArgumentLength);
            lane.EmittedArgumentLength = tool.Arguments.Length;
            EmitArgumentsDelta(tool, delta);
        }
    }

    private void OnToolArgumentsDelta(int key, ConversationText text)
    {
        if (!_lanesByKey.TryGetValue(key, out StreamLane? lane))
        {
            return;
        }

        OpenAiResponsesResponseEncoder.ToolState tool = lane.Tool;
        string fragment = text.Decode();
        tool.Arguments.Append(fragment);
        if (lane.Opened
            && tool.Metadata?.Kind == OpenAiResponsesBridgeToolKind.Function
            && fragment.Length > 0)
        {
            lane.EmittedArgumentLength = tool.Arguments.Length;
            EmitArgumentsDelta(tool, fragment);
        }
    }

    private void EmitArgumentsDelta(OpenAiResponsesResponseEncoder.ToolState tool, string delta)
    {
        EmitEvent("response.function_call_arguments.delta", writer =>
        {
            writer.WriteNumber("output_index", tool.OutputIndex!.Value);
            writer.WriteString("item_id", tool.ItemId);
            writer.WriteString("delta", delta);
        });
    }

    private void OnResponseCompleted(ConversationStreamEvent item)
    {
        _usage = item.Usage ?? _usage;
        string status;
        string? incompleteReason;
        switch (item.StopReason)
        {
            case ConversationStopReason.EndTurn:
            case ConversationStopReason.ToolUse:
            case ConversationStopReason.StopSequence:
            case ConversationStopReason.PauseTurn:
            case ConversationStopReason.Refusal:
                status = "completed";
                incompleteReason = null;
                break;
            case ConversationStopReason.MaxTokens:
            case ConversationStopReason.Incomplete:
                status = "incomplete";
                incompleteReason = "max_output_tokens";
                break;
            case ConversationStopReason.ContentFilter:
                status = "incomplete";
                incompleteReason = "content_filter";
                break;
            case ConversationStopReason.Failed:
                Fail(OpenAiResponsesResponseEncoder.Invalid(
                    "Upstream Chat Completions returned an error finish reason.",
                    "upstream_chat_error").Error);
                return;
            case ConversationStopReason.Unmapped:
                Fail(OpenAiResponsesResponseEncoder.Invalid(
                    "Upstream Chat Completions returned an unsupported finish reason.",
                    "unknown_finish_reason").Error);
                return;
            default:
                Fail(OpenAiResponsesResponseEncoder.Invalid(
                    "Upstream Chat Completions stream ended before a finish reason was observed.",
                    "upstream_stream_eof").Error);
                return;
        }

        Finish(status, incompleteReason, errorMessage: null, emitError: true);
    }

    private void Fail(ProxyError error)
    {
        if (_done)
        {
            return;
        }

        EnsureResponseCreated();
        EmitEvent("error", writer =>
        {
            writer.WriteString("code", error.Code ?? "upstream_chat_error");
            writer.WriteString("message", error.Message);
            writer.WriteNull("param");
        });
        Finish("failed", null, error.Message, emitError: false);
    }

    private void Finish(string status, string? incompleteReason, string? errorMessage, bool emitError)
    {
        if (_done)
        {
            return;
        }

        string finalStatus = status;
        string? finalIncomplete = incompleteReason;
        string? finalMessage = errorMessage;
        ProxyError? failure = null;
        var validations = new Dictionary<OpenAiResponsesResponseEncoder.ToolState, OpenAiResponsesResponseEncoder.ToolValidation>();
        try
        {
            var tools = _allLanes.Select(static lane => lane.Tool).ToList();
            validations = OpenAiResponsesResponseEncoder.ValidateToolCalls(_context, tools, status);
        }
        catch (ProxyErrorException exception)
        {
            failure = exception.Error;
            finalStatus = "failed";
            finalIncomplete = null;
            finalMessage = exception.Error.Message;
        }

        EnsureResponseCreated();
        CloseOutputStates(finalStatus, validations);
        if (finalStatus == "failed" && emitError)
        {
            string code = failure?.Code ?? "upstream_chat_error";
            string message = finalMessage ?? "Upstream Chat Completions response failed.";
            EmitEvent("error", writer =>
            {
                writer.WriteString("code", code);
                writer.WriteString("message", message);
                writer.WriteNull("param");
            });
        }

        string itemStatus = finalStatus == "completed" ? "completed" : "incomplete";
        string outputText = _message is null
            ? string.Empty
            : string.Concat(_message.Parts.Where(static part => !part.Refusal).Select(static part => part.TextValue));
        string? terminalError = finalStatus == "failed"
            ? finalMessage ?? "Upstream Chat Completions response failed."
            : null;
        string terminalEvent = finalStatus switch
        {
            "completed" => "response.completed",
            "incomplete" => "response.incomplete",
            _ => "response.failed",
        };
        WriteEnvelopeEvent(terminalEvent, finalStatus, writer =>
        {
            foreach (object state in _outputStates)
            {
                if (state is ReasoningState reasoning)
                {
                    OpenAiResponsesResponseEncoder.WriteReasoningItem(
                        writer,
                        reasoning.Id,
                        reasoning.TextValue,
                        itemStatus);
                    continue;
                }

                if (state is MessageState message)
                {
                    WriteMessageItem(writer, message, itemStatus);
                }
                else
                {
                    var lane = (StreamLane)state;
                    OpenAiResponsesResponseEncoder.ToolState tool = lane.Tool;
                    if (tool.OutputIndex is null || tool.ItemId is null || tool.Metadata is null
                        || tool.Name.Length == 0 || tool.UpstreamId.Length == 0)
                    {
                        continue;
                    }

                    var validation = validations.TryGetValue(tool, out OpenAiResponsesResponseEncoder.ToolValidation value)
                        ? value
                        : new OpenAiResponsesResponseEncoder.ToolValidation(false);
                    OpenAiResponsesResponseEncoder.WriteToolItem(writer, tool, itemStatus, validation);
                }
            }
        }, outputText, HasUsage(_usage) ? _usage : null, terminalError, finalIncomplete);
        _done = true;
    }

    private static bool HasUsage(ConversationTokenUsage? usage) =>
        usage is { } value && OpenAiResponsesResponseEncoder.HasUsage(value);

    private void CloseOutputStates(
        string status,
        Dictionary<OpenAiResponsesResponseEncoder.ToolState, OpenAiResponsesResponseEncoder.ToolValidation> validations)
    {
        string itemStatus = status == "completed" ? "completed" : "incomplete";
        foreach (object state in _outputStates)
        {
            if (state is ReasoningState reasoning)
            {
                CompleteReasoning(reasoning);
                continue;
            }

            if (state is MessageState message)
            {
                foreach (MessagePartState part in message.Parts)
                {
                    MessagePartState captured = part;
                    if (part.Refusal)
                    {
                        EmitEvent("response.refusal.done", writer =>
                        {
                            writer.WriteNumber("output_index", message.OutputIndex);
                            writer.WriteString("item_id", message.Id);
                            writer.WriteNumber("content_index", captured.ContentIndex);
                            writer.WriteString("refusal", captured.TextValue);
                        });
                        EmitEvent("response.content_part.done", writer =>
                        {
                            writer.WriteNumber("output_index", message.OutputIndex);
                            writer.WriteString("item_id", message.Id);
                            writer.WriteNumber("content_index", captured.ContentIndex);
                            writer.WritePropertyName("part");
                            WriteRefusalPart(writer, captured.TextValue);
                        });
                    }
                    else
                    {
                        EmitEvent("response.output_text.done", writer =>
                        {
                            writer.WriteNumber("output_index", message.OutputIndex);
                            writer.WriteString("item_id", message.Id);
                            writer.WriteNumber("content_index", captured.ContentIndex);
                            writer.WriteString("text", captured.TextValue);
                        });
                        EmitEvent("response.content_part.done", writer =>
                        {
                            writer.WriteNumber("output_index", message.OutputIndex);
                            writer.WriteString("item_id", message.Id);
                            writer.WriteNumber("content_index", captured.ContentIndex);
                            writer.WritePropertyName("part");
                            WriteTextPart(writer, captured.TextValue);
                        });
                    }
                }

                EmitEvent("response.output_item.done", writer =>
                {
                    writer.WriteNumber("output_index", message.OutputIndex);
                    writer.WritePropertyName("item");
                    WriteMessageItem(writer, message, itemStatus);
                });
                continue;
            }

            var lane = (StreamLane)state;
            OpenAiResponsesResponseEncoder.ToolState tool = lane.Tool;
            if (!validations.TryGetValue(tool, out OpenAiResponsesResponseEncoder.ToolValidation validation)
                || !validation.Valid
                || status != "completed"
                || tool.OutputIndex is null
                || tool.ItemId is null)
            {
                continue;
            }

            if (tool.Metadata?.Kind == OpenAiResponsesBridgeToolKind.Custom)
            {
                string input = validation.CustomInput ?? string.Empty;
                EmitEvent("response.custom_tool_call_input.delta", writer =>
                {
                    writer.WriteNumber("output_index", tool.OutputIndex!.Value);
                    writer.WriteString("item_id", tool.ItemId);
                    writer.WriteString("delta", input);
                });
                EmitEvent("response.custom_tool_call_input.done", writer =>
                {
                    writer.WriteNumber("output_index", tool.OutputIndex!.Value);
                    writer.WriteString("item_id", tool.ItemId);
                    writer.WriteString("input", input);
                });
            }
            else
            {
                EmitEvent("response.function_call_arguments.done", writer =>
                {
                    writer.WriteNumber("output_index", tool.OutputIndex!.Value);
                    writer.WriteString("item_id", tool.ItemId);
                    writer.WriteString("name", tool.Metadata?.Name ?? tool.Name);
                    writer.WriteString("arguments", tool.ArgumentsText);
                });
            }

            EmitEvent("response.output_item.done", writer =>
            {
                writer.WriteNumber("output_index", tool.OutputIndex!.Value);
                writer.WritePropertyName("item");
                OpenAiResponsesResponseEncoder.WriteToolItem(writer, tool, itemStatus, validation);
            });
        }
    }

    private static void WriteMessageItem(Utf8JsonWriter writer, MessageState message, string status)
    {
        writer.WriteStartObject();
        writer.WriteString("id", message.Id);
        writer.WriteString("type", "message");
        writer.WriteString("role", "assistant");
        writer.WriteString("status", status);
        writer.WriteStartArray("content");
        foreach (MessagePartState part in message.Parts)
        {
            if (part.Refusal)
            {
                writer.WriteStartObject();
                writer.WriteString("type", "refusal");
                writer.WriteString("refusal", part.TextValue);
                writer.WriteEndObject();
            }
            else
            {
                writer.WriteStartObject();
                writer.WriteString("type", "output_text");
                writer.WriteString("text", part.TextValue);
                writer.WriteStartArray("annotations");
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
        }

        writer.WriteEndArray();
        if (!string.IsNullOrEmpty(message.Phase))
        {
            writer.WriteString("phase", message.Phase);
        }

        writer.WriteEndObject();
    }

    private static void WriteEmptyPart(Utf8JsonWriter writer, bool refusal)
    {
        writer.WriteStartObject();
        if (refusal)
        {
            writer.WriteString("type", "refusal");
            writer.WriteString("refusal", string.Empty);
        }
        else
        {
            writer.WriteString("type", "output_text");
            writer.WriteString("text", string.Empty);
            writer.WriteStartArray("annotations");
            writer.WriteEndArray();
        }

        writer.WriteEndObject();
    }

    private static void WriteTextPart(Utf8JsonWriter writer, string text)
    {
        writer.WriteStartObject();
        writer.WriteString("type", "output_text");
        writer.WriteString("text", text);
        writer.WriteStartArray("annotations");
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void WriteRefusalPart(Utf8JsonWriter writer, string text)
    {
        writer.WriteStartObject();
        writer.WriteString("type", "refusal");
        writer.WriteString("refusal", text);
        writer.WriteEndObject();
    }

    private void WriteEnvelopeEvent(
        string eventName,
        string status,
        Action<Utf8JsonWriter> writeOutput,
        string outputText,
        ConversationTokenUsage? usage,
        string? errorMessage,
        string? incompleteReason)
    {
        EmitEvent(eventName, writer =>
        {
            writer.WritePropertyName("response");
            writer.WriteStartObject();
            OpenAiResponsesResponseEncoder.WriteHeader(
                writer,
                _context,
                _responseId,
                _model,
                _createdAt,
                status);
            writer.WriteStartArray("output");
            writeOutput(writer);
            writer.WriteEndArray();
            writer.WriteString("output_text", outputText);
            writer.WriteString("status", status);
            OpenAiResponsesResponseEncoder.WriteUsage(writer, usage);
            if (errorMessage is null)
            {
                writer.WriteNull("error");
            }
            else
            {
                writer.WriteStartObject("error");
                writer.WriteString("message", errorMessage);
                writer.WriteString("type", "server_error");
                writer.WriteEndObject();
            }

            OpenAiResponsesResponseEncoder.WriteIncompleteDetails(writer, incompleteReason);
            writer.WriteEndObject();
        });
    }

    private void EmitEvent(string eventName, Action<Utf8JsonWriter> body)
    {
        _output.Write("event: "u8);
        _output.Write(Encoding.UTF8.GetBytes(eventName));
        _output.Write("\ndata: "u8);
        _writer.Reset(_output);
        _writer.WriteStartObject();
        _writer.WriteString("type", eventName);
        body(_writer);
        _writer.WriteNumber("sequence_number", _nextSequenceNumber++);
        _writer.WriteEndObject();
        _writer.Flush();
        _output.Write("\n\n"u8);
    }
}
