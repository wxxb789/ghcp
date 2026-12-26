using System.Buffers;
using System.Text;
using System.Text.Json;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsJson;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.OpenAiResponsesProtocol;

public static partial class OpenAiResponsesRequestDecoder
{
    private static readonly HashSet<string> MessageKeys = new(StringComparer.Ordinal)
    {
        "type", "id", "role", "content", "status", "phase", "annotations", "logprobs",
    };

    private static readonly HashSet<string> TextContentKeys = new(StringComparer.Ordinal)
    {
        "type", "text", "prompt_cache_breakpoint", "annotations", "logprobs",
    };

    private static readonly HashSet<string> ImageContentKeys = new(StringComparer.Ordinal)
    {
        "type", "image_url", "file_id", "detail", "prompt_cache_breakpoint", "annotations", "logprobs",
    };

    private static readonly HashSet<string> RefusalContentKeys = new(StringComparer.Ordinal) { "type", "refusal" };
    private static readonly HashSet<string> BreakpointKeys = new(StringComparer.Ordinal) { "mode" };

    private static readonly HashSet<string> FunctionCallKeys = new(StringComparer.Ordinal)
    {
        "type", "id", "call_id", "name", "namespace", "arguments", "status",
    };

    private static readonly HashSet<string> CustomCallKeys = new(StringComparer.Ordinal)
    {
        "type", "id", "call_id", "name", "namespace", "input", "status",
    };

    private static readonly HashSet<string> ToolOutputKeys = new(StringComparer.Ordinal)
    {
        "type", "id", "call_id", "name", "namespace", "output", "status",
    };

    private static readonly HashSet<string> ReasoningKeys = new(StringComparer.Ordinal)
    {
        "type", "id", "summary", "encrypted_content", "status",
    };

    private static readonly HashSet<string> CompactionKeys = new(StringComparer.Ordinal)
    {
        "type", "id", "encrypted_content",
    };

    private static readonly HashSet<string> SummaryItemKeys = new(StringComparer.Ordinal) { "type", "text" };

    private static readonly byte[] CustomInputSchema =
        Encoding.UTF8.GetBytes("""{"type":"object","properties":{"input":{"type":"string"}},"required":["input"]}""");

    internal abstract class ParsedItem;

    internal sealed class ParsedMessage(ConversationTurn turn) : ParsedItem
    {
        public ConversationTurn Turn { get; } = turn;
    }

    internal sealed class ParsedCall(
        bool isCustom,
        string callId,
        string name,
        string? ns,
        string argumentsText,
        byte[] argumentsBytes) : ParsedItem
    {
        public bool IsCustom { get; } = isCustom;

        public string CallId { get; } = callId;

        public string Name { get; } = name;

        public string? Namespace { get; } = ns;

        public string ArgumentsText { get; } = argumentsText;

        public byte[] ArgumentsBytes { get; } = argumentsBytes;
    }

    internal sealed class ParsedOutput(
        bool isCustom,
        string callId,
        string? name,
        string? ns,
        ConversationPart[] content) : ParsedItem
    {
        public bool IsCustom { get; } = isCustom;

        public string CallId { get; } = callId;

        public string? Name { get; } = name;

        public string? Namespace { get; } = ns;

        public ConversationPart[] Content { get; } = content;
    }

    private enum InputMode : byte
    {
        Absent,
        String,
        Array,
        Invalid,
    }

    private sealed class PreparedInput
    {
        public InputMode Mode { get; init; }

        public string? Text { get; init; }

        public List<PreparedItem> Items { get; } = [];
    }

    private sealed class PreparedItem
    {
        public required JsonRewriteNode Node { get; init; }

        public bool ContentOverride { get; init; }

        public string? ContentString { get; init; }

        public List<PreparedPart>? ContentParts { get; init; }
    }

    private sealed class PreparedPart
    {
        public required JsonRewriteNode Node { get; init; }

        public string? StrippedText { get; init; }
    }

    private static string? StripInstructions(JsonRewriteNode root, ref SubagentMarkerPayload? marker)
    {
        JsonRewriteNode? node = root.FindProperty("instructions");
        if (node is not { Kind: JsonRewriteNodeKind.StringValue } || !node.TryGetString(out string? text))
        {
            return null;
        }

        string stripped = SubagentMarkerText.Strip(text ?? string.Empty, out SubagentMarkerPayload? found);
        marker ??= found;
        return stripped.Length == 0 ? null : stripped;
    }

    private static PreparedInput PrepareInput(JsonRewriteNode root, ref SubagentMarkerPayload? marker)
    {
        JsonRewriteNode? input = root.FindProperty("input");
        if (input is null || input.Kind == JsonRewriteNodeKind.Null)
        {
            return new PreparedInput { Mode = InputMode.Absent };
        }

        if (input.Kind == JsonRewriteNodeKind.StringValue)
        {
            string raw = StringValue(input) ?? string.Empty;
            string stripped = SubagentMarkerText.Strip(raw, out SubagentMarkerPayload? found);
            marker ??= found;
            return stripped.Length == 0
                ? new PreparedInput { Mode = InputMode.Absent }
                : new PreparedInput { Mode = InputMode.String, Text = stripped };
        }

        if (input.Kind != JsonRewriteNodeKind.Array)
        {
            return new PreparedInput { Mode = InputMode.Invalid };
        }

        var prepared = new PreparedInput { Mode = InputMode.Array };
        foreach (JsonRewriteNode item in input.Elements!)
        {
            if (item.Kind != JsonRewriteNodeKind.ObjectValue
                || StringValue(item.FindProperty("type")) != "message")
            {
                prepared.Items.Add(new PreparedItem { Node = item });
                continue;
            }

            JsonRewriteNode? content = item.FindProperty("content");
            if (content is { Kind: JsonRewriteNodeKind.StringValue })
            {
                string raw = StringValue(content) ?? string.Empty;
                string stripped = SubagentMarkerText.Strip(raw, out SubagentMarkerPayload? found);
                marker ??= found;
                if (stripped.Length == 0)
                {
                    continue;
                }

                prepared.Items.Add(new PreparedItem { Node = item, ContentOverride = true, ContentString = stripped });
                continue;
            }

            if (content is { Kind: JsonRewriteNodeKind.Array })
            {
                var parts = new List<PreparedPart>();
                foreach (JsonRewriteNode part in content.Elements!)
                {
                    if (part.Kind == JsonRewriteNodeKind.ObjectValue
                        && StringValue(part.FindProperty("type")) is "input_text" or "output_text"
                        && part.FindProperty("text") is { Kind: JsonRewriteNodeKind.StringValue } textNode
                        && textNode.TryGetString(out string? rawText))
                    {
                        string stripped = SubagentMarkerText.Strip(rawText ?? string.Empty, out SubagentMarkerPayload? found);
                        marker ??= found;
                        if (stripped.Length == 0)
                        {
                            continue;
                        }

                        parts.Add(new PreparedPart { Node = part, StrippedText = stripped });
                        continue;
                    }

                    parts.Add(new PreparedPart { Node = part });
                }

                if (parts.Count == 0)
                {
                    continue;
                }

                prepared.Items.Add(new PreparedItem { Node = item, ContentOverride = true, ContentParts = parts });
                continue;
            }

            prepared.Items.Add(new PreparedItem { Node = item });
        }

        return prepared;
    }

    private static List<ParsedItem> ParseInputItems(
        PreparedInput input,
        OpenAiResponsesRequestFacts facts,
        ref SubagentMarkerPayload? marker)
    {
        _ = facts;
        var result = new List<ParsedItem>();
        if (input.Mode == InputMode.Absent)
        {
            return result;
        }

        if (input.Mode == InputMode.String)
        {
            result.Add(new ParsedMessage(new ConversationTurn(
                ConversationRole.User,
                [new ConversationPart.TextPart(ConversationText.FromOwned(input.Text!))])));
            return result;
        }

        if (input.Mode == InputMode.Invalid)
        {
            throw TranslationFail("unsupported_input_content", "input must be a string or an array.");
        }

        var callIds = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < input.Items.Count; index++)
        {
            PreparedItem prepared = input.Items[index];
            JsonRewriteNode item = prepared.Node;
            string path = $"input[{index}]";
            if (item.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                throw TranslationFail("unsupported_input_content", $"{path} must be an object.");
            }

            JsonRewriteNode? typeNode = item.FindProperty("type");
            string? type = typeNode is null || typeNode.Kind == JsonRewriteNodeKind.Null ? null : StringValue(typeNode);
            if (typeNode is null || typeNode.Kind == JsonRewriteNodeKind.Null || type == "message")
            {
                result.Add(new ParsedMessage(ParseMessageItem(prepared, path)));
                continue;
            }

            if (type is null)
            {
                throw TranslationFail(
                    "unsupported_hosted_tool",
                    $"Input item type {JsValueText(typeNode)} cannot be represented by Chat Completions.");
            }

            ParsedItem parsed;
            switch (type)
            {
                case "function_call":
                    parsed = ParseFunctionCallItem(item, path);
                    break;
                case "custom_tool_call":
                    parsed = ParseCustomCallItem(item, path);
                    break;
                case "function_call_output":
                    parsed = ParseOutputItem(item, path, isCustom: false);
                    break;
                case "custom_tool_call_output":
                    parsed = ParseOutputItem(item, path, isCustom: true);
                    break;
                case "reasoning":
                    ParseReasoningItem(item, path);
                    continue;
                case "compaction":
                    AssertKnownKeys(item, CompactionKeys, path);
                    throw TranslationFail(
                        "unsupported_responses_compaction",
                        "Compaction history cannot be replayed through Chat Completions.");
                case "item_reference":
                    throw TranslationFail(
                        "unsupported_responses_state",
                        "item_reference requires server-side Responses state and is not resolvable by Chat.");
                default:
                    throw TranslationFail(
                        "unsupported_hosted_tool",
                        $"Input item type {type} cannot be represented by Chat Completions.");
            }

            if (parsed is ParsedCall call && !callIds.Add(call.CallId))
            {
                throw TranslationFail("invalid_function_call_history", $"Duplicate function call ID {call.CallId}.");
            }

            result.Add(parsed);
        }

        _ = marker;
        return result;
    }

    private static ConversationTurn ParseMessageItem(PreparedItem prepared, string path)
    {
        JsonRewriteNode item = prepared.Node;
        AssertKnownKeys(item, MessageKeys, path);
        string roleText = RequiredString(item.FindProperty("role"), $"{path}.role");
        ConversationRole role = roleText switch
        {
            "user" => ConversationRole.User,
            "assistant" => ConversationRole.Assistant,
            "system" => ConversationRole.System,
            "developer" => ConversationRole.Developer,
            _ => throw TranslationFail("unsupported_message_role", $"{path}.role={roleText} is not supported."),
        };

        var effects = CurrentEffects;
        JsonRewriteNode? status = item.FindProperty("status");
        if (status is { Kind: JsonRewriteNodeKind.StringValue } && StringValue(status) is "in_progress" or "incomplete")
        {
            throw TranslationFail(
                "invalid_function_call_history",
                $"{path}.status={StringValue(status)} is not a complete message.");
        }

        if (IsNonNull(status) && StringValue(status) != "completed")
        {
            effects.Add("lossy_message_status");
        }

        JsonRewriteNode? id = item.FindProperty("id");
        if (IsNonNull(id))
        {
            _ = OptionalString(id, $"{path}.id");
            effects.Add("lossy_response_item_metadata");
        }

        RecordOutputMetadata(item.FindProperty("annotations"), effects);
        RecordOutputMetadata(item.FindProperty("logprobs"), effects);

        ConversationText? phase = null;
        JsonRewriteNode? phaseNode = item.FindProperty("phase");
        if (IsNonNull(phaseNode))
        {
            string? phaseText = StringValue(phaseNode);
            if (phaseText is not ("commentary" or "final_answer"))
            {
                throw TranslationFail(
                    "unsupported_responses_field",
                    $"{path}.phase={JsValueText(phaseNode)} is not supported.");
            }

            if (!string.IsNullOrEmpty(phaseText) && role != ConversationRole.Assistant)
            {
                effects.Add("lossy_message_phase");
            }
            else if (role == ConversationRole.Assistant)
            {
                phase = ConversationText.FromOwned(phaseText);
            }
        }

        ConversationPart[] blocks;
        if (prepared.ContentOverride && prepared.ContentParts is not null)
        {
            var parsedParts = new List<ConversationPart>();
            for (int index = 0; index < prepared.ContentParts.Count; index++)
            {
                PreparedPart part = prepared.ContentParts[index];
                parsedParts.Add(ParseContentPart(part.Node, $"{path}.content[{index}]", part.StrippedText, effects));
            }

            blocks = [.. parsedParts];
        }
        else if (prepared.ContentOverride && prepared.ContentString is not null)
        {
            blocks = [new ConversationPart.TextPart(ConversationText.FromOwned(prepared.ContentString))];
        }
        else
        {
            blocks = ParseContentBlocks(item.FindProperty("content"), $"{path}.content", effects);
        }

        return new ConversationTurn(role, blocks) { Phase = phase };
    }

    [ThreadStatic]
    private static List<string>? _currentEffects;

    private static List<string> CurrentEffects =>
        _currentEffects ?? throw new InvalidOperationException("Bridge effects list is not active.");

    private static void RecordOutputMetadata(JsonRewriteNode? value, List<string> effects)
    {
        if (value is null || value.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        if (value.Kind != JsonRewriteNodeKind.Array)
        {
            throw TranslationFail("unsupported_responses_field", "Responses output metadata must be an array when replayed as input.");
        }

        if (value.Elements!.Count > 0)
        {
            effects.Add("lossy_response_item_metadata");
        }
    }

    private static void RecordPromptCacheBreakpoint(JsonRewriteNode? value, string path, List<string> effects)
    {
        if (value is null || value.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        if (value.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            throw TranslationFail("unsupported_responses_field", $"{path}.prompt_cache_breakpoint must be an object.");
        }

        AssertKnownKeys(value, BreakpointKeys, $"{path}.prompt_cache_breakpoint");
        if (StringValue(value.FindProperty("mode")) != "explicit")
        {
            throw TranslationFail(
                "unsupported_responses_field",
                $"{path}.prompt_cache_breakpoint.mode must be explicit.");
        }

        effects.Add("lossy_prompt_cache_breakpoint");
    }

    private static ConversationPart[] ParseContentBlocks(JsonRewriteNode? content, string path, List<string> effects)
    {
        if (content is null || content.Kind == JsonRewriteNodeKind.Null)
        {
            return [new ConversationPart.TextPart(ConversationText.FromOwned(string.Empty))];
        }

        if (content.Kind == JsonRewriteNodeKind.StringValue)
        {
            return [new ConversationPart.TextPart(ConversationText.FromOwned(StringValue(content) ?? string.Empty))];
        }

        if (content.Kind != JsonRewriteNodeKind.Array)
        {
            throw TranslationFail("unsupported_input_content", $"{path} must be a string or content array.");
        }

        if (content.Elements!.Count == 0)
        {
            return [new ConversationPart.TextPart(ConversationText.FromOwned(string.Empty))];
        }

        var blocks = new List<ConversationPart>(content.Elements.Count);
        for (int index = 0; index < content.Elements.Count; index++)
        {
            blocks.Add(ParseContentPart(content.Elements[index], $"{path}[{index}]", null, effects));
        }

        return [.. blocks];
    }

    private static ConversationPart ParseContentPart(
        JsonRewriteNode rawBlock,
        string path,
        string? strippedText,
        List<string> effects)
    {
        if (rawBlock.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            throw TranslationFail("unsupported_input_content", $"{path} must be an object.");
        }

        JsonRewriteNode? typeNode = rawBlock.FindProperty("type");
        string type = RequiredString(typeNode, $"{path}.type");
        switch (type)
        {
            case "input_text":
            case "output_text":
                AssertKnownKeys(rawBlock, TextContentKeys, path);
                RecordOutputMetadata(rawBlock.FindProperty("annotations"), effects);
                RecordOutputMetadata(rawBlock.FindProperty("logprobs"), effects);
                RecordPromptCacheBreakpoint(rawBlock.FindProperty("prompt_cache_breakpoint"), path, effects);
                string text = strippedText ?? RequiredText(rawBlock.FindProperty("text"), $"{path}.text");
                return new ConversationPart.TextPart(ConversationText.FromOwned(text));
            case "refusal":
                AssertKnownKeys(rawBlock, RefusalContentKeys, path);
                effects.Add("lossy_refusal_content");
                return new ConversationPart.TextPart(
                    ConversationText.FromOwned(RequiredText(rawBlock.FindProperty("refusal"), $"{path}.refusal")));
            case "input_image":
                return ParseImageContent(rawBlock, path, effects);
            case "input_file":
                throw TranslationFail("unsupported_input_file", $"{path} file attachments are not supported by the Chat bridge.");
            default:
                throw TranslationFail(
                    "unsupported_input_content",
                    $"{path}.type={type} is not supported by the Chat bridge.");
        }
    }

    private static ConversationPart.ImagePart ParseImageContent(JsonRewriteNode content, string path, List<string> effects)
    {
        AssertKnownKeys(content, ImageContentKeys, path);
        JsonRewriteNode? fileId = content.FindProperty("file_id");
        if (IsNonNull(fileId))
        {
            throw TranslationFail("unsupported_input_file", $"{path}.file_id cannot be resolved by the Chat bridge.");
        }

        string url = RequiredString(content.FindProperty("image_url"), $"{path}.image_url");
        bool validUrl = url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || IsDataUrl(url);
        if (!validUrl)
        {
            throw TranslationFail("unsupported_input_image", $"{path}.image_url must be an HTTP(S) or data URL.");
        }

        ConversationText? detail = null;
        JsonRewriteNode? detailNode = content.FindProperty("detail");
        if (IsNonNull(detailNode))
        {
            string? detailText = StringValue(detailNode);
            if (detailText is not ("low" or "high" or "auto"))
            {
                throw TranslationFail(
                    "unsupported_image_detail",
                    $"{path}.detail={JsValueText(detailNode)} is not supported by Chat.");
            }

            detail = ConversationText.FromOwned(detailText);
        }

        RecordPromptCacheBreakpoint(content.FindProperty("prompt_cache_breakpoint"), path, effects);
        RecordOutputMetadata(content.FindProperty("annotations"), effects);
        RecordOutputMetadata(content.FindProperty("logprobs"), effects);
        return new ConversationPart.ImagePart(ConversationText.FromOwned(url), null, null, detail);
    }

    private static bool IsDataUrl(string value)
    {
        if (!value.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int comma = value.IndexOf(',');
        return comma > "data:".Length;
    }

    private static ParsedCall ParseFunctionCallItem(JsonRewriteNode item, string path)
    {
        AssertKnownKeys(item, FunctionCallKeys, path);
        string callId = RequiredString(item.FindProperty("call_id"), $"{path}.call_id");
        string name = RequiredString(item.FindProperty("name"), $"{path}.name");
        string? ns = OptionalString(item.FindProperty("namespace"), $"{path}.namespace");
        var effects = CurrentEffects;
        JsonRewriteNode? id = item.FindProperty("id");
        if (IsNonNull(id))
        {
            _ = OptionalString(id, $"{path}.id");
            effects.Add("lossy_response_item_metadata");
        }

        JsonRewriteNode? argumentsNode = item.FindProperty("arguments");
        if (argumentsNode is not { Kind: JsonRewriteNodeKind.StringValue } || !argumentsNode.TryGetString(out string? arguments))
        {
            throw TranslationFail("invalid_function_call_history", $"{path}.arguments must be a JSON string.");
        }

        JsonRewriteNode? status = item.FindProperty("status");
        if (IsNonNull(status) && StringValue(status) != "completed")
        {
            throw TranslationFail("invalid_function_call_history", $"{path}.status={JsValueText(status)} is unresolved.");
        }

        JsonRewriteParseResult parsedArguments;
        try
        {
            parsedArguments = JsonRewriteParser.Parse(Encoding.UTF8.GetBytes(arguments ?? string.Empty), rejectDuplicateKeys: false);
        }
        catch (JsonException)
        {
            throw TranslationFail("invalid_function_call_history", $"{path}.arguments is not valid JSON.");
        }

        if (!parsedArguments.Success)
        {
            throw TranslationFail("invalid_function_call_history", $"{path}.arguments is not valid JSON.");
        }

        if (parsedArguments.Root is not { Kind: JsonRewriteNodeKind.ObjectValue })
        {
            throw TranslationFail("invalid_function_call_history", $"{path}.arguments must decode to a JSON object.");
        }

        byte[] bytes = Encoding.UTF8.GetBytes(arguments ?? string.Empty);
        return new ParsedCall(false, callId, name, ns, arguments ?? string.Empty, bytes);
    }

    private static ParsedCall ParseCustomCallItem(JsonRewriteNode item, string path)
    {
        AssertKnownKeys(item, CustomCallKeys, path);
        string callId = RequiredString(item.FindProperty("call_id"), $"{path}.call_id");
        string name = RequiredString(item.FindProperty("name"), $"{path}.name");
        string? ns = OptionalString(item.FindProperty("namespace"), $"{path}.namespace");
        var effects = CurrentEffects;
        JsonRewriteNode? id = item.FindProperty("id");
        if (IsNonNull(id))
        {
            _ = OptionalString(id, $"{path}.id");
            effects.Add("lossy_response_item_metadata");
        }

        string input = RequiredText(item.FindProperty("input"), $"{path}.input");
        JsonRewriteNode? status = item.FindProperty("status");
        if (IsNonNull(status) && StringValue(status) != "completed")
        {
            throw TranslationFail("invalid_custom_tool_call", $"{path}.status={JsValueText(status)} is unresolved.");
        }

        byte[] bytes = CustomWrapper(input);
        return new ParsedCall(true, callId, name, ns, Encoding.UTF8.GetString(bytes), bytes);
    }

    private static byte[] CustomWrapper(string input)
    {
        var buffer = new ArrayBufferWriter<byte>(input.Length + 16);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("input");
            JsJsonWriter.WriteString(writer, input);
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    private static ParsedOutput ParseOutputItem(JsonRewriteNode item, string path, bool isCustom)
    {
        AssertKnownKeys(item, ToolOutputKeys, path);
        string callId = RequiredString(item.FindProperty("call_id"), $"{path}.call_id");
        JsonRewriteNode? nameNode = item.FindProperty("name");
        string? name = nameNode is null || nameNode.Kind == JsonRewriteNodeKind.Null
            ? null
            : RequiredString(nameNode, $"{path}.name");
        string? ns = OptionalString(item.FindProperty("namespace"), $"{path}.namespace");
        var effects = CurrentEffects;
        JsonRewriteNode? id = item.FindProperty("id");
        if (IsNonNull(id))
        {
            _ = OptionalString(id, $"{path}.id");
            effects.Add("lossy_response_item_metadata");
        }

        JsonRewriteNode? status = item.FindProperty("status");
        if (IsNonNull(status) && StringValue(status) != "completed")
        {
            throw TranslationFail("invalid_function_call_history", $"{path}.status={JsValueText(status)} is unresolved.");
        }

        if (isCustom)
        {
            string text = RequiredText(item.FindProperty("output"), $"{path}.output");
            return new ParsedOutput(true, callId, name, ns, [new ConversationPart.TextPart(ConversationText.FromOwned(text))]);
        }

        JsonRewriteNode? output = item.FindProperty("output");
        if (output is null || output.Kind == JsonRewriteNodeKind.Null)
        {
            throw TranslationFail("invalid_function_call_history", $"{path}.output is required.");
        }

        return new ParsedOutput(false, callId, name, ns, ParseContentBlocks(output, $"{path}.output", effects));
    }

    private static void ParseReasoningItem(JsonRewriteNode item, string path)
    {
        AssertKnownKeys(item, ReasoningKeys, path);
        JsonRewriteNode? encrypted = item.FindProperty("encrypted_content");
        if (IsNonNull(encrypted))
        {
            throw TranslationFail(
                "unsupported_encrypted_reasoning",
                $"{path}.encrypted_content cannot be decrypted or replayed through Chat.");
        }

        JsonRewriteNode? summary = item.FindProperty("summary");
        if (IsNonNull(summary))
        {
            if (summary!.Kind != JsonRewriteNodeKind.Array)
            {
                throw TranslationFail("unsupported_responses_field", $"{path}.summary must be an array.");
            }

            for (int index = 0; index < summary.Elements!.Count; index++)
            {
                JsonRewriteNode value = summary.Elements[index];
                string summaryPath = $"{path}.summary[{index}]";
                if (value.Kind != JsonRewriteNodeKind.ObjectValue)
                {
                    throw TranslationFail("unsupported_responses_field", $"{summaryPath} must be an object.");
                }

                AssertKnownKeys(value, SummaryItemKeys, summaryPath);
                if (StringValue(value.FindProperty("type")) != "summary_text"
                    || value.FindProperty("text") is not { Kind: JsonRewriteNodeKind.StringValue })
                {
                    throw TranslationFail(
                        "unsupported_responses_field",
                        $"{summaryPath} is not a summary_text item.");
                }
            }
        }

        CurrentEffects.Add("lossy_reasoning_omitted_from_prompt");
    }

    private static void AddHistoricalDescriptors(List<ParsedItem> items, Dictionary<string, ToolDescriptor> declared)
    {
        foreach (ParsedItem item in items)
        {
            if (item is not ParsedCall call)
            {
                continue;
            }

            string key = ToolKey(call.IsCustom, call.Name, call.Namespace);
            if (declared.ContainsKey(key))
            {
                continue;
            }

            declared[key] = new ToolDescriptor
            {
                Key = key,
                Custom = call.IsCustom,
                Name = call.Name,
                Namespace = call.Namespace,
                Parameters = call.IsCustom ? CustomInputSchema : DefaultFunctionParameters,
                Current = false,
            };
        }
    }

    private static bool ContainsImage(List<ParsedItem> items)
    {
        foreach (ParsedItem item in items)
        {
            if (item is ParsedMessage message && message.Turn.Parts.Any(static part => part is ConversationPart.ImagePart))
            {
                return true;
            }

            if (item is ParsedOutput output && output.Content.Any(static part => part is ConversationPart.ImagePart))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasParallelBatch(List<ParsedItem> items)
    {
        int consecutive = 0;
        foreach (ParsedItem item in items)
        {
            if (item is ParsedCall)
            {
                consecutive++;
                if (consecutive > 1)
                {
                    return true;
                }

                continue;
            }

            consecutive = 0;
        }

        return false;
    }

    private static ConversationTurn[] BuildTurns(
        string? instructions,
        List<ParsedItem> items,
        AliasRegistry aliases,
        Dictionary<string, ToolDescriptor> descriptors)
    {
        var turns = new List<ConversationTurn>();
        if (instructions is not null)
        {
            turns.Add(new ConversationTurn(
                ConversationRole.System,
                [new ConversationPart.TextPart(ConversationText.FromOwned(instructions))]));
        }

        var unresolved = new Dictionary<string, ParsedCall>(StringComparer.Ordinal);
        var pendingCalls = new List<ParsedCall>();
        var resolved = new HashSet<string>(StringComparer.Ordinal);

        void FlushCalls()
        {
            if (pendingCalls.Count == 0)
            {
                return;
            }

            var parts = new List<ConversationPart>(pendingCalls.Count);
            foreach (ParsedCall call in pendingCalls)
            {
                string alias = aliases.AliasFor(ToolKey(call.IsCustom, call.Name, call.Namespace));
                parts.Add(new ConversationPart.ToolCallPart(
                    ConversationText.FromOwned(call.CallId),
                    ConversationText.FromOwned(alias),
                    ConversationJson.FromOwned(call.ArgumentsBytes))
                {
                    ArgumentsText = ConversationText.FromOwned(call.ArgumentsText),
                });
            }

            turns.Add(new ConversationTurn(ConversationRole.Assistant, [.. parts]));
            pendingCalls.Clear();
        }

        foreach (ParsedItem item in items)
        {
            if (item is ParsedMessage message)
            {
                if (unresolved.Count > 0)
                {
                    throw TranslationFail(
                        "invalid_function_call_history",
                        "A message appeared before all parallel tool calls were resolved.");
                }

                FlushCalls();
                turns.Add(message.Turn);
                continue;
            }

            if (item is ParsedCall call)
            {
                if (unresolved.Count > 0 && pendingCalls.Count == 0)
                {
                    throw TranslationFail(
                        "invalid_function_call_history",
                        "A new tool call appeared before the prior parallel batch was resolved.");
                }

                string key = ToolKey(call.IsCustom, call.Name, call.Namespace);
                if (!descriptors.ContainsKey(key))
                {
                    throw TranslationFail(
                        "invalid_function_call_history",
                        $"Tool call {call.Name} has no resolvable descriptor.");
                }

                unresolved[call.CallId] = call;
                pendingCalls.Add(call);
                continue;
            }

            var output = (ParsedOutput)item;
            FlushCalls();
            if (!unresolved.TryGetValue(output.CallId, out ParsedCall? matched))
            {
                throw TranslationFail(
                    "invalid_function_call_history",
                    $"Tool output {output.CallId} has no matching function call.");
            }

            if (resolved.Contains(output.CallId))
            {
                throw TranslationFail(
                    "invalid_function_call_history",
                    $"Tool output {output.CallId} was provided more than once.");
            }

            if (matched.IsCustom != output.IsCustom)
            {
                throw TranslationFail(
                    "invalid_function_call_history",
                    $"Tool output {output.CallId} does not match its call type.");
            }

            if (output.Namespace is not null && output.Namespace != matched.Namespace)
            {
                throw TranslationFail(
                    "unsupported_namespace",
                    $"Tool output {output.CallId} used a different namespace than its call.");
            }

            if (output.Name is not null && output.Name != matched.Name)
            {
                throw TranslationFail(
                    "invalid_function_call_history",
                    $"Tool output {output.CallId} used a different tool name than its call.");
            }

            turns.Add(new ConversationTurn(
                ConversationRole.User,
                [new ConversationPart.ToolResultPart(ConversationText.FromOwned(output.CallId), output.Content)]));
            unresolved.Remove(output.CallId);
            resolved.Add(output.CallId);
        }

        if (unresolved.Count > 0)
        {
            throw TranslationFail("invalid_function_call_history", "The request ended with unresolved function calls.");
        }

        FlushCalls();
        return [.. turns];
    }
}
