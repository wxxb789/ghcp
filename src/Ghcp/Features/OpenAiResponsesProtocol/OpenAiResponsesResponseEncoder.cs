using System.Buffers;
using System.Text;
using System.Text.Json;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsJson;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.OpenAiResponsesProtocol;

/// <summary>Encodes a decoded Chat bridge result as a Responses API JSON object.</summary>
public static class OpenAiResponsesResponseEncoder
{
    internal sealed class ToolState
    {
        public string UpstreamId { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        public StringBuilder Arguments { get; } = new();

        public OpenAiResponsesBridgeTool? Metadata { get; set; }

        public int? OutputIndex { get; set; }

        public string? ItemId { get; set; }

        public string? CallId { get; set; }

        public string ArgumentsText => Arguments.ToString();
    }

    internal readonly record struct ToolValidation(bool Valid, string? CustomInput = null);

    internal static ProxyErrorException Invalid(string message, string kind) =>
        new(new ProxyError(ProxyErrorKind.TranslationFailure, 502, message, Code: kind));

    internal static string ResponseId(string prefix) =>
        $"{prefix}_{Guid.NewGuid():N}"[..(prefix.Length + 25)];

    internal static string KindText(OpenAiResponsesBridgeToolKind kind) =>
        kind == OpenAiResponsesBridgeToolKind.Custom ? "custom" : "function";

    internal static OpenAiResponsesBridgeTool? ResolveMetadata(
        OpenAiResponsesBridgeContext context,
        string upstreamName)
    {
        if (context.ToolMap.TryGetValue(upstreamName, out OpenAiResponsesBridgeTool? direct))
        {
            return direct;
        }

        OpenAiResponsesBridgeTool? match = null;
        foreach (OpenAiResponsesBridgeTool metadata in context.ToolMap.Values)
        {
            if (metadata.Name != upstreamName)
            {
                continue;
            }

            if (match is not null)
            {
                return null;
            }

            match = metadata;
        }

        return match;
    }

    internal static bool MatchesChoice(OpenAiResponsesBridgeToolReference reference, OpenAiResponsesBridgeTool tool) =>
        reference.Name == tool.Name
        && (reference.Namespace is null || reference.Namespace == tool.Namespace)
        && (reference.Type == KindText(tool.Kind)
            || (reference.Type == "function" && tool.Kind == OpenAiResponsesBridgeToolKind.Custom && tool.Name == "apply_patch"));

    internal static Dictionary<ToolState, ToolValidation> ValidateToolCalls(
        OpenAiResponsesBridgeContext context,
        IReadOnlyList<ToolState> lanes,
        string status)
    {
        if (status == "completed")
        {
            ValidateToolChoice(context, lanes);
        }

        if (context.ParallelToolCalls == false && lanes.Count > 1)
        {
            throw Invalid(
                "Upstream Chat Completions returned multiple tool calls while parallel_tool_calls was disabled.",
                "parallel_tool_calls_violation");
        }

        if (context.ToolChoiceNone && lanes.Count > 0)
        {
            throw Invalid(
                "Upstream Chat Completions returned a tool call while tool_choice was none.",
                "tool_choice_violation");
        }

        var validations = new Dictionary<ToolState, ToolValidation>();
        foreach (ToolState lane in lanes)
        {
            if (string.IsNullOrEmpty(lane.Name)
                || string.IsNullOrEmpty(lane.UpstreamId)
                || lane.Metadata is null
                || lane.OutputIndex is null)
            {
                if (status == "completed")
                {
                    throw Invalid(
                        "Upstream Chat Completions returned an incomplete tool call identity.",
                        "missing_upstream_tool_identity");
                }

                continue;
            }

            if (status == "failed")
            {
                validations[lane] = new ToolValidation(false);
                continue;
            }

            if (lane.Metadata.Kind == OpenAiResponsesBridgeToolKind.Custom)
            {
                try
                {
                    string input = ParseCustomInput(lane.ArgumentsText);
                    validations[lane] = new ToolValidation(true, input);
                }
                catch (ProxyErrorException)
                {
                    if (status == "completed")
                    {
                        throw;
                    }

                    validations[lane] = new ToolValidation(false);
                }

                continue;
            }

            try
            {
                ParseFunctionArguments(lane.ArgumentsText);
                validations[lane] = new ToolValidation(true);
            }
            catch (ProxyErrorException)
            {
                if (status == "completed")
                {
                    throw;
                }

                validations[lane] = new ToolValidation(false);
            }
        }

        return validations;
    }

    internal static string ParseCustomInput(string raw)
    {
        string trimmed = SubagentMarkerText.TrimStartJs(SubagentMarkerText.TrimEndJs(raw));
        if (trimmed.Length == 0)
        {
            throw Invalid("Upstream custom tool arguments are empty.", "invalid_custom_tool_call");
        }

        JsonRewriteParseResult parsed;
        try
        {
            parsed = JsonRewriteParser.Parse(Encoding.UTF8.GetBytes(raw), rejectDuplicateKeys: false);
        }
        catch (JsonException)
        {
            throw Invalid("Upstream custom tool arguments are not complete JSON.", "invalid_custom_tool_call");
        }

        if (!parsed.Success)
        {
            throw Invalid("Upstream custom tool arguments are not complete JSON.", "invalid_custom_tool_call");
        }

        if (parsed.Root is not { Kind: JsonRewriteNodeKind.ObjectValue } root)
        {
            throw Invalid("Upstream custom tool arguments must contain a string input.", "invalid_custom_tool_call");
        }

        if (root.Properties is null || root.Properties.Count == 0)
        {
            throw Invalid("Upstream custom tool arguments must contain a string input.", "invalid_custom_tool_call");
        }

        string? input = null;
        foreach (JsonRewriteProperty property in root.Properties)
        {
            if (property.Name != "input" || property.Value.Kind != JsonRewriteNodeKind.StringValue
                || !property.Value.TryGetString(out string? text))
            {
                throw Invalid("Upstream custom tool arguments must contain a string input.", "invalid_custom_tool_call");
            }

            input = text;
        }

        return input ?? string.Empty;
    }

    internal static void ParseFunctionArguments(string raw)
    {
        if (SubagentMarkerText.TrimStartJs(SubagentMarkerText.TrimEndJs(raw)).Length == 0)
        {
            throw Invalid("Upstream function call arguments are empty.", "invalid_upstream_tool_arguments");
        }

        JsonRewriteParseResult parsed;
        try
        {
            parsed = JsonRewriteParser.Parse(Encoding.UTF8.GetBytes(raw), rejectDuplicateKeys: false);
        }
        catch (JsonException)
        {
            throw Invalid(
                "Upstream function call arguments are not complete JSON.",
                "invalid_upstream_tool_arguments");
        }

        if (!parsed.Success)
        {
            throw Invalid(
                "Upstream function call arguments are not complete JSON.",
                "invalid_upstream_tool_arguments");
        }

        if (parsed.Root is not { Kind: JsonRewriteNodeKind.ObjectValue })
        {
            throw Invalid("Upstream function call arguments must be a JSON object.", "invalid_upstream_tool_arguments");
        }
    }

    private static void ValidateToolChoice(OpenAiResponsesBridgeContext context, IReadOnlyList<ToolState> lanes)
    {
        if (context.ToolChoiceRequired && lanes.Count == 0)
        {
            throw Invalid("Upstream Chat Completions omitted a required tool call.", "tool_choice_violation");
        }

        if (context.AllowedTools is not { } allowed)
        {
            return;
        }

        foreach (ToolState lane in lanes)
        {
            if (lane.Metadata is null || !allowed.Any(reference => MatchesChoice(reference, lane.Metadata)))
            {
                throw Invalid("Upstream Chat Completions returned a tool outside tool_choice.", "tool_choice_violation");
            }
        }
    }

    public static byte[] Encode(
        ConversationResponse response,
        OpenAiResponsesBridgeContext context,
        string? modelOverride = null,
        TimeProvider? timeProvider = null,
        ResponsesResponseDecoration? decoration = null,
        Action<byte[]>? onTerminalResponse = null)
    {
        string status;
        string? incompleteReason;
        switch (response.StopReason)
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
                throw Invalid("Upstream Chat Completions returned an error finish reason.", "upstream_chat_error");
            case ConversationStopReason.Unmapped:
                throw Invalid("Upstream Chat Completions returned an unsupported finish reason.", "unknown_finish_reason");
            default:
                throw Invalid(
                    "Upstream Chat Completions stream ended before a finish reason was observed.",
                    "upstream_stream_eof");
        }

        var messageParts = new List<(bool Refusal, string Text)>();
        var lanes = new List<ToolState>();
        var reasoningParts = new List<ConversationPart.ReasoningPart>();
        foreach (ConversationPart part in response.Output)
        {
            if (part is ConversationPart.TextPart text)
            {
                messageParts.Add((false, text.Text.Decode()));
            }
            else if (part is ConversationPart.RefusalPart refusal)
            {
                messageParts.Add((true, refusal.Text.Decode()));
            }
            else if (part is ConversationPart.ReasoningPart reasoning)
            {
                reasoningParts.Add(reasoning);
            }
        }

        int nextOutputIndex = 0;
        bool hasMessage = messageParts.Count > 0;
        int messageOutputIndex = hasMessage ? nextOutputIndex++ : -1;
        string messageId = ResponseId("msg");
        foreach (ConversationPart part in response.Output)
        {
            if (part is not ConversationPart.ToolCallPart call)
            {
                continue;
            }

            var lane = new ToolState
            {
                UpstreamId = call.CallId.IsEmpty ? string.Empty : call.CallId.Decode(),
                Name = call.Name.IsEmpty ? string.Empty : call.Name.Decode(),
            };
            lane.Arguments.Append(call.ArgumentsText is { } argumentsText
                ? argumentsText.Decode()
                : (call.ArgumentsJson.IsEmpty ? string.Empty : JsJsonWriter.Stringify(call.ArgumentsJson.Span)));
            if (lane.Name.Length > 0)
            {
                lane.Metadata = ResolveMetadata(context, lane.Name);
                if (lane.Metadata is null)
                {
                    throw Invalid("Upstream Chat Completions returned an unknown tool call.", "unknown_upstream_tool");
                }
            }

            if (lane.Name.Length > 0 && lane.UpstreamId.Length > 0 && lane.Metadata is not null)
            {
                lane.OutputIndex = nextOutputIndex++;
                lane.ItemId = ResponseId(lane.Metadata.Kind == OpenAiResponsesBridgeToolKind.Custom ? "ctc" : "fc");
                lane.CallId = lane.UpstreamId;
            }

            lanes.Add(lane);
        }

        Dictionary<ToolState, ToolValidation> validations = ValidateToolCalls(context, lanes, status);
        string itemStatus = status == "completed" ? "completed" : "incomplete";
        string outputText = string.Join(string.Empty, messageParts.Where(static part => !part.Refusal).Select(static part => part.Text));
        var buffer = new ArrayBufferWriter<byte>(1024);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            WriteHeader(
                writer,
                context,
                ResponseId("resp"),
                modelOverride ?? (response.ServedModel.IsEmpty ? context.RequestModel : response.ServedModel.Decode()),
                response.Created ?? (timeProvider ?? TimeProvider.System).GetUtcNow().ToUnixTimeSeconds(),
                status,
                decoration);
            writer.WriteStartArray("output");
            foreach (ConversationPart.ReasoningPart reasoning in reasoningParts)
            {
                WriteReasoningItem(
                    writer,
                    ResponseId("rs"),
                    reasoning.SummaryText is { IsEmpty: false } summary ? summary.Decode() : null,
                    "completed");
            }

            if (hasMessage)
            {
                WriteMessageItem(
                    writer,
                    messageId,
                    itemStatus,
                    messageParts,
                    response.Phase is { IsEmpty: false } phase ? phase.Decode() : null);
            }

            foreach (ToolState lane in lanes)
            {
                if (lane.OutputIndex is null || lane.ItemId is null || lane.Metadata is null
                    || lane.Name.Length == 0 || lane.UpstreamId.Length == 0)
                {
                    continue;
                }

                ToolValidation validation = validations.TryGetValue(lane, out ToolValidation value)
                    ? value
                    : new ToolValidation(false);
                WriteToolItem(writer, lane, itemStatus, validation);
            }

            writer.WriteEndArray();
            writer.WriteString("output_text", outputText);
            writer.WriteString("status", status);
            WriteUsage(writer, HasUsage(response.Usage) ? response.Usage : null);
            writer.WriteNull("error");
            WriteIncompleteDetails(writer, incompleteReason);
            writer.WriteEndObject();
        }

        _ = messageOutputIndex;
        byte[] result = buffer.WrittenSpan.ToArray();
        onTerminalResponse?.Invoke(result);
        return result;
    }

    internal static void WriteReasoningItem(
        Utf8JsonWriter writer,
        string id,
        string? summaryText,
        string status)
    {
        writer.WriteStartObject();
        writer.WriteString("id", id);
        writer.WriteString("type", "reasoning");
        writer.WriteStartArray("summary");
        if (!string.IsNullOrEmpty(summaryText))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "summary_text");
            writer.WriteString("text", summaryText);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteString("status", status);
        writer.WriteEndObject();
    }

    internal static bool HasUsage(ConversationTokenUsage usage) =>
        usage.InputTokens is not null
        || usage.OutputTokens is not null
        || usage.TotalTokens is not null
        || usage.CacheReadInputTokens is not null
        || usage.ReasoningTokens is not null;

    internal static void WriteHeader(
        Utf8JsonWriter writer,
        OpenAiResponsesBridgeContext context,
        string responseId,
        string model,
        long createdAt,
        string status,
        ResponsesResponseDecoration? decoration = null)
    {
        _ = status;
        writer.WriteString("id", responseId);
        writer.WriteString("object", "response");
        writer.WriteNumber("created_at", createdAt);
        writer.WriteString("model", decoration?.Model ?? model);
        context.Echo.Write(writer, decoration);
    }

    internal static void WriteUsage(Utf8JsonWriter writer, ConversationTokenUsage? usage)
    {
        writer.WritePropertyName("usage");
        if (usage is not { } value || !HasUsage(value))
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteStartObject();
        if (value.InputTokens is { } input)
        {
            WriteNumber(writer, "input_tokens", input);
        }

        if (value.OutputTokens is { } output)
        {
            WriteNumber(writer, "output_tokens", output);
        }

        if (value.TotalTokens is { } total)
        {
            WriteNumber(writer, "total_tokens", total);
        }

        if (value.CacheReadInputTokens is { } cached)
        {
            writer.WriteStartObject("input_tokens_details");
            WriteNumber(writer, "cached_tokens", cached);
            writer.WriteEndObject();
        }

        if (value.ReasoningTokens is { } reasoning)
        {
            writer.WriteStartObject("output_tokens_details");
            WriteNumber(writer, "reasoning_tokens", reasoning);
            writer.WriteEndObject();
        }

        writer.WriteEndObject();
    }

    internal static void WriteNumber(Utf8JsonWriter writer, string property, double value)
    {
        writer.WritePropertyName(property);
        JsJsonWriter.WriteNumber(writer, value);
    }

    internal static void WriteIncompleteDetails(Utf8JsonWriter writer, string? reason)
    {
        writer.WritePropertyName("incomplete_details");
        if (reason is null)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteStartObject();
        writer.WriteString("reason", reason);
        writer.WriteEndObject();
    }

    internal static void WriteMessageItem(
        Utf8JsonWriter writer,
        string id,
        string status,
        IReadOnlyList<(bool Refusal, string Text)> parts,
        string? phase)
    {
        writer.WriteStartObject();
        writer.WriteString("id", id);
        writer.WriteString("type", "message");
        writer.WriteString("role", "assistant");
        writer.WriteString("status", status);
        writer.WriteStartArray("content");
        foreach ((bool refusal, string text) in parts)
        {
            writer.WriteStartObject();
            if (refusal)
            {
                writer.WriteString("type", "refusal");
                writer.WriteString("refusal", text);
            }
            else
            {
                writer.WriteString("type", "output_text");
                writer.WriteString("text", text);
                writer.WriteStartArray("annotations");
                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        if (!string.IsNullOrEmpty(phase))
        {
            writer.WriteString("phase", phase);
        }

        writer.WriteEndObject();
    }

    internal static void WriteToolItem(
        Utf8JsonWriter writer,
        ToolState lane,
        string status,
        ToolValidation validation)
    {
        OpenAiResponsesBridgeTool? metadata = lane.Metadata;
        string name = metadata?.Name ?? lane.Name;
        string callId = lane.CallId ?? lane.ItemId ?? string.Empty;
        writer.WriteStartObject();
        writer.WriteString("id", lane.ItemId);
        if (metadata?.Kind == OpenAiResponsesBridgeToolKind.Custom)
        {
            writer.WriteString("type", "custom_tool_call");
            writer.WriteString("call_id", callId);
            writer.WriteString("name", name);
            string input = validation.Valid
                ? validation.CustomInput ?? string.Empty
                : (status == "in_progress" ? string.Empty : lane.ArgumentsText);
            writer.WriteString("input", input);
        }
        else
        {
            writer.WriteString("type", "function_call");
            writer.WriteString("call_id", callId);
            writer.WriteString("name", name);
            string arguments = validation.Valid || status != "in_progress" ? lane.ArgumentsText : string.Empty;
            writer.WriteString("arguments", arguments);
        }

        if (!string.IsNullOrEmpty(metadata?.Namespace))
        {
            writer.WriteString("namespace", metadata.Namespace);
        }

        writer.WriteString("status", status);
        writer.WriteEndObject();
    }
}
