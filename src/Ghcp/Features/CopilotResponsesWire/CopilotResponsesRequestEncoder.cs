using System.Buffers;
using System.Text.Json;
using Ghcp.Features.ModelResolution;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsJson;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.CopilotResponsesWire;

/// <summary>
/// The Messages -&gt; Responses request cell: ghc-proxy `translateAnthropicToResponsesPayload`
/// (`anthropic-to-responses.ts:60-103`) with the translator's own tool normalization and reasoning
/// effort clamp. The shaping every Responses dispatch receives is not duplicated here; it lives in
/// <see cref="CopilotResponsesPatchPlan.BuildTranslated"/>.
/// </summary>
public static class CopilotResponsesRequestEncoder
{
    /// <summary>The reference's placeholder thinking text (`response-items.ts:39`).</summary>
    public const string ThinkingText = "Thinking...";

    private const string DocumentOmitted = "[document attachment omitted]";

    private const string DefaultOutputName = "anthropic_output";

    private const string EncryptedReasoningInclude = "reasoning.encrypted_content";

    public static CopilotResponsesEncodedRequest Encode(ConversationRequest request, ModelProfile profile)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(profile);

        var effects = new List<string>(request.Extensions.Fields.Length + 4);
        AddIgnoredExtensions(request, effects);
        if (request.Metadata.ContextManagement is not null)
        {
            AddEffect(effects, "lossy_field_ignored:context_management");
        }

        if (request.Reasoning.BudgetTokens is not null)
        {
            AddEffect(effects, "lossy_field_ignored:thinking.budget_tokens");
        }

        Reject(request);

        var output = new ArrayBufferWriter<byte>(Math.Max(1024, request.Turns.Length * 256));
        var scan = new InputScan();
        using (var writer = new Utf8JsonWriter(output))
        {
            writer.WriteStartObject();
            writer.WriteString("model", request.ResolvedModel);
            writer.WriteStartArray("input");
            foreach (ConversationTurn turn in request.Turns)
            {
                WriteTurn(writer, turn, effects, scan);
            }

            writer.WriteEndArray();
            WriteInstructions(writer, request);
            WriteNumberOrNull(writer, "temperature", request.Generation.Temperature);
            WriteNumberOrNull(writer, "top_p", request.Generation.TopP);
            if (request.Generation.TopK is { } topK)
            {
                writer.WritePropertyName("top_k");
                JsJsonWriter.WriteNumber(writer, topK);
            }

            WriteNumberOrNull(writer, "max_output_tokens", request.Generation.MaxOutputTokens);
            WriteTools(writer, request);
            WriteToolChoice(writer, request.ToolChoice);
            writer.WritePropertyName("metadata");
            if (request.Metadata.Raw is { } rawMetadata)
            {
                rawMetadata.WriteTo(writer);
            }
            else
            {
                writer.WriteNullValue();
            }

            (string? safetyIdentifier, string? promptCacheKey) = ParseUserId(request.Metadata.User?.Decode());
            WriteNullableString(writer, "safety_identifier", safetyIdentifier);
            WriteNullableString(writer, "prompt_cache_key", promptCacheKey);
            writer.WritePropertyName("stream");
            if (request.Streaming.Stream is { } stream)
            {
                writer.WriteBooleanValue(stream);
            }
            else
            {
                writer.WriteNullValue();
            }

            writer.WriteBoolean("store", false);
            writer.WriteBoolean("parallel_tool_calls", true);
            WriteTextFormat(writer, request.OutputFormat);
            WriteReasoning(writer, request, profile);
            writer.WriteEndObject();
        }

        var facts = new CopilotResponsesTranslatedFacts
        {
            PhaseCount = scan.PhaseCount,
            MaxOutputTokens = request.Generation.MaxOutputTokens,
            StreamNull = request.Streaming.Stream is null,
            StreamTrue = request.Streaming.Stream == true,
            // The encoder always writes both keys; op 9 filters on key presence, like the reference.
            TemperaturePresent = true,
            TopPPresent = true,
            HasAgentInitiator = scan.HasAgentInitiator,
            Vision = scan.Vision,
        };
        return new CopilotResponsesEncodedRequest(output.WrittenMemory, effects, facts);
    }

    private static void Reject(ConversationRequest request)
    {
        if (request.Generation.StopSequences is { Length: > 0 })
        {
            throw new ConversationTranslationException(ConversationUnsupportedFeature.StopSequences);
        }

        if (request.Metadata.ServiceTier is not null)
        {
            throw new ConversationTranslationException(ConversationUnsupportedFeature.ServiceTier);
        }
    }

    private static void AddIgnoredExtensions(ConversationRequest request, List<string> effects)
    {
        foreach (ConversationExtension extension in request.Extensions.Fields)
        {
            // metadata.* is copied whole into the payload, so counting it would count a forwarded field.
            if (extension.Path.StartsWith("metadata.", StringComparison.Ordinal))
            {
                continue;
            }

            AddEffect(effects, "lossy_field_ignored:" + extension.Path);
        }
    }

    private static void AddEffect(List<string> effects, string effect)
    {
        if (!effects.Contains(effect))
        {
            effects.Add(effect);
        }
    }

    private static void WriteTurn(
        Utf8JsonWriter writer,
        ConversationTurn turn,
        List<string> effects,
        InputScan scan)
    {
        switch (turn.Role)
        {
            case ConversationRole.System:
                WriteSystemTurn(writer, turn, effects, scan);
                return;
            case ConversationRole.Assistant:
                WriteAssistantTurn(writer, turn, effects, scan);
                return;
            case ConversationRole.User:
            case ConversationRole.Tool:
                WriteUserTurn(writer, turn, effects, scan);
                return;
            default:
                throw new ArgumentOutOfRangeException(nameof(turn), turn.Role, "Unexpected conversation role.");
        }
    }

    private static void WriteSystemTurn(
        Utf8JsonWriter writer,
        ConversationTurn turn,
        List<string> effects,
        InputScan scan)
    {
        if (turn.ContentIsString)
        {
            if (turn.Parts is [ConversationPart.TextPart { Text.IsEmpty: false } text])
            {
                WriteStringMessage(writer, "system", null, text.Text, scan);
            }

            return;
        }

        foreach (ConversationPart part in turn.Parts)
        {
            if (part is ConversationPart.ToolAdditionPart { Definition: null })
            {
                // The referenced tool is already declared, so the block contributes no content.
                AddEffect(effects, "lossy_field_ignored:messages[*].content[*]");
            }
            else if (part is ConversationPart.ToolRemovalPart)
            {
                AddEffect(effects, "lossy_system_tool_removal_flattened");
            }
        }

        if (!HasSystemItem(turn.Parts))
        {
            return;
        }

        WriteMessageStart(writer, "system");
        writer.WriteStartArray("content");
        foreach (ConversationPart part in turn.Parts)
        {
            switch (part)
            {
                case ConversationPart.TextPart text:
                    WriteInputText(writer, text.Text);
                    break;
                case ConversationPart.ToolAdditionPart { Definition: not null }:
                    throw new ConversationTranslationException(ConversationUnsupportedFeature.InlineToolDefinition);
                case ConversationPart.ToolAdditionPart:
                    break;
                case ConversationPart.ToolRemovalPart removal:
                    WriteInputText(writer, ConversationText.FromOwned(ConversationFlattening.ToolRemoval(removal)));
                    break;
                default:
                    throw new NotSupportedException(
                        $"The conversation part '{part.GetType().Name}' has no Responses system representation.");
            }
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
        scan.NoteMessage("system");
    }

    private static bool HasSystemItem(ConversationPart[] parts)
    {
        foreach (ConversationPart part in parts)
        {
            if (part is not (ConversationPart.TextPart or ConversationPart.ToolRemovalPart or ConversationPart.ToolAdditionPart))
            {
                throw new NotSupportedException(
                    $"The conversation part '{part.GetType().Name}' has no Responses system representation.");
            }

            if (part is ConversationPart.TextPart { Text.IsEmpty: true })
            {
                continue;
            }

            if (part is ConversationPart.ToolAdditionPart { Definition: not null })
            {
                throw new ConversationTranslationException(ConversationUnsupportedFeature.InlineToolDefinition);
            }

            if (part is not ConversationPart.ToolAdditionPart)
            {
                return true;
            }
        }

        return false;
    }

    private static void WriteUserTurn(
        Utf8JsonWriter writer,
        ConversationTurn turn,
        List<string> effects,
        InputScan scan)
    {
        if (turn.ContentIsString)
        {
            if (turn.Parts is [ConversationPart.TextPart { Text.IsEmpty: false } text])
            {
                WriteStringMessage(writer, "user", null, text.Text, scan);
            }

            return;
        }

        ConversationPart[] parts = turn.Parts;
        int index = 0;
        while (index < parts.Length)
        {
            if (parts[index] is ConversationPart.ToolResultPart result)
            {
                WriteFunctionCallOutput(writer, result, effects);
                scan.NoteRoleless();
                index++;
                continue;
            }

            int start = index;
            while (index < parts.Length && parts[index] is not ConversationPart.ToolResultPart)
            {
                index++;
            }

            WriteContentMessage(writer, "user", null, parts.AsSpan(start, index - start), effects, scan);
        }
    }

    private static void WriteAssistantTurn(
        Utf8JsonWriter writer,
        ConversationTurn turn,
        List<string> effects,
        InputScan scan)
    {
        if (turn.ContentIsString)
        {
            if (turn.Parts is [ConversationPart.TextPart { Text.IsEmpty: false } text])
            {
                WriteStringMessage(writer, "assistant", "final_answer", text.Text, scan);
            }

            return;
        }

        string? phase = ResolveAssistantPhase(turn);
        ConversationPart[] parts = turn.Parts;
        int index = 0;
        while (index < parts.Length)
        {
            switch (parts[index])
            {
                case ConversationPart.ToolCallPart call:
                    WriteFunctionCall(writer, call);
                    scan.NoteRoleless();
                    index++;
                    continue;
                case ConversationPart.ToolResultPart result:
                    WriteFunctionCallOutput(writer, result, effects);
                    scan.NoteRoleless();
                    index++;
                    continue;
                case ConversationPart.ReasoningPart reasoning:
                    if (WriteReasoningItem(writer, reasoning, effects))
                    {
                        scan.NoteRoleless();
                    }

                    index++;
                    continue;
                default:
                    if (parts[index] is not ConversationPart.TextPart)
                    {
                        throw new NotSupportedException(
                            $"The conversation part '{parts[index].GetType().Name}' has no Responses assistant representation.");
                    }

                    int start = index;
                    while (index < parts.Length && parts[index] is ConversationPart.TextPart)
                    {
                        index++;
                    }

                    WriteContentMessage(
                        writer, "assistant", phase, parts.AsSpan(start, index - start), effects, scan);
                    continue;
            }
        }
    }

    private static string? ResolveAssistantPhase(ConversationTurn turn)
    {
        bool hasText = false;
        bool hasToolUse = false;
        foreach (ConversationPart part in turn.Parts)
        {
            if (part is ConversationPart.TextPart)
            {
                hasText = true;
            }
            else if (part is ConversationPart.ToolCallPart)
            {
                hasToolUse = true;
            }
        }

        if (!hasText)
        {
            return null;
        }

        return hasToolUse ? "commentary" : "final_answer";
    }

    private static void WriteStringMessage(
        Utf8JsonWriter writer,
        string role,
        string? phase,
        ConversationText text,
        InputScan scan)
    {
        WriteMessageStart(writer, role);
        writer.WritePropertyName("content");
        text.WriteTo(writer);
        if (phase is not null)
        {
            writer.WriteString("phase", phase);
            scan.NotePhase();
        }

        writer.WriteEndObject();
        scan.NoteMessage(role);
    }

    private static void WriteContentMessage(
        Utf8JsonWriter writer,
        string role,
        string? phase,
        ReadOnlySpan<ConversationPart> content,
        List<string> effects,
        InputScan scan)
    {
        if (content.Length == 0)
        {
            return;
        }

        WriteMessageStart(writer, role);
        writer.WriteStartArray("content");
        foreach (ConversationPart part in content)
        {
            WriteContentItem(writer, part, effects, scan);
        }

        writer.WriteEndArray();
        if (phase is not null)
        {
            writer.WriteString("phase", phase);
            scan.NotePhase();
        }

        writer.WriteEndObject();
        scan.NoteMessage(role);
    }

    private static void WriteMessageStart(Utf8JsonWriter writer, string role)
    {
        writer.WriteStartObject();
        writer.WriteString("type", "message");
        writer.WriteString("role", role);
    }

    private static void WriteContentItem(
        Utf8JsonWriter writer,
        ConversationPart part,
        List<string> effects,
        InputScan scan)
    {
        switch (part)
        {
            case ConversationPart.TextPart text:
                WriteInputText(writer, text.Text);
                break;
            case ConversationPart.ImagePart image:
                WriteInputImage(writer, image);
                scan.NoteVision();
                break;
            case ConversationPart.SearchResultPart search:
                AddEffect(effects, "lossy_search_result_flattened");
                WriteInputText(writer, ConversationText.FromOwned(ConversationFlattening.FormatSearchResult(search)));
                break;
            case ConversationPart.DocumentPart document:
                WriteDocumentContent(writer, document, effects);
                break;
            case ConversationPart.ToolReferencePart reference:
                AddEffect(effects, "lossy_tool_reference_flattened");
                WriteInputText(writer, ConversationText.FromOwned(ConversationFlattening.ToolReference(reference)));
                break;
            default:
                throw new NotSupportedException(
                    $"The conversation part '{part.GetType().Name}' has no Responses content representation.");
        }
    }

    private static void WriteDocumentContent(
        Utf8JsonWriter writer,
        ConversationPart.DocumentPart document,
        List<string> effects)
    {
        if (document.Title is not null)
        {
            AddEffect(effects, "lossy_field_ignored:messages[*].content[*].title");
        }

        string sourceType = document.SourceType.Decode();
        switch (sourceType)
        {
            case "file" when document.FileId is { } fileId:
                writer.WriteStartObject();
                writer.WriteString("type", "input_file");
                WriteText(writer, "file_id", fileId);
                writer.WriteEndObject();
                return;
            case "url" when document.Url is { } url:
                writer.WriteStartObject();
                writer.WriteString("type", "input_file");
                WriteText(writer, "file_url", url);
                writer.WriteEndObject();
                return;
            case "base64" when document.MediaType is { } mediaType && document.Data is { } data:
                writer.WriteStartObject();
                writer.WriteString("type", "input_file");
                writer.WritePropertyName("file_data");
                JsJsonWriter.WriteString(writer, $"data:{mediaType.Decode()};base64,{data.Decode()}");
                writer.WriteEndObject();
                return;
            case "text" when document.Text is { } text:
                WriteInputText(writer, text);
                return;
            default:
                WriteInputText(writer, ConversationText.FromOwned(DocumentOmitted));
                return;
        }
    }

    private static void WriteInputText(Utf8JsonWriter writer, ConversationText text)
    {
        writer.WriteStartObject();
        writer.WriteString("type", "input_text");
        WriteText(writer, "text", text);
        writer.WriteEndObject();
    }

    private static void WriteInputImage(Utf8JsonWriter writer, ConversationPart.ImagePart image)
    {
        writer.WriteStartObject();
        writer.WriteString("type", "input_image");
        writer.WritePropertyName("image_url");
        JsJsonWriter.WriteString(
            writer,
            $"data:{image.MediaType?.Decode() ?? string.Empty};base64,{image.Base64?.Decode() ?? string.Empty}");
        writer.WriteString("detail", "auto");
        writer.WriteEndObject();
    }

    private static void WriteFunctionCall(Utf8JsonWriter writer, ConversationPart.ToolCallPart call)
    {
        writer.WriteStartObject();
        writer.WriteString("type", "function_call");
        WriteText(writer, "call_id", call.CallId);
        WriteText(writer, "name", call.Name);
        writer.WritePropertyName("arguments");
        JsJsonWriter.WriteString(
            writer,
            call.ArgumentsJson.IsEmpty ? "{}" : JsJsonWriter.Stringify(call.ArgumentsJson.Span));
        writer.WriteString("status", "completed");
        writer.WriteEndObject();
    }

    private static void WriteFunctionCallOutput(
        Utf8JsonWriter writer,
        ConversationPart.ToolResultPart result,
        List<string> effects)
    {
        writer.WriteStartObject();
        writer.WriteString("type", "function_call_output");
        WriteText(writer, "call_id", result.CallId);
        writer.WritePropertyName("output");
        if (result.ContentText is { } text)
        {
            text.WriteTo(writer);
        }
        else if (result.ContentJson is { } json)
        {
            JsJsonWriter.WriteString(writer, JsJsonWriter.Stringify(json.Span));
        }
        else
        {
            writer.WriteStartArray();
            foreach (ConversationPart part in result.Parts)
            {
                switch (part)
                {
                    case ConversationPart.TextPart content:
                        WriteInputText(writer, content.Text);
                        break;
                    case ConversationPart.ImagePart image:
                        WriteInputImage(writer, image);
                        break;
                    case ConversationPart.SearchResultPart search:
                        AddEffect(effects, "lossy_search_result_flattened");
                        WriteInputText(
                            writer, ConversationText.FromOwned(ConversationFlattening.FormatSearchResult(search)));
                        break;
                    case ConversationPart.DocumentPart document:
                        WriteDocumentInToolResult(writer, document, effects);
                        break;
                    case ConversationPart.ToolReferencePart reference:
                        AddEffect(effects, "lossy_tool_reference_flattened");
                        WriteInputText(
                            writer, ConversationText.FromOwned(ConversationFlattening.ToolReference(reference)));
                        break;
                    default:
                        throw new NotSupportedException(
                            $"The conversation part '{part.GetType().Name}' has no Responses tool-result representation.");
                }
            }

            writer.WriteEndArray();
        }

        writer.WriteString("status", result.IsError == true ? "incomplete" : "completed");
        writer.WriteEndObject();
    }

    private static void WriteDocumentInToolResult(
        Utf8JsonWriter writer,
        ConversationPart.DocumentPart document,
        List<string> effects)
    {
        // file/url/base64 documents carry a real attachment the Responses format represents as
        // input_file; text and content sources have no attachment, so they flatten to text.
        if (document.SourceType.Decode() is "file" or "url" or "base64")
        {
            WriteDocumentContent(writer, document, effects);
            return;
        }

        AddEffect(effects, "lossy_document_flattened");
        WriteInputText(
            writer,
            ConversationText.FromOwned(ConversationFlattening.FormatDocument(document, inToolResult: true)));
    }

    /// <summary>Writes one reasoning/compaction item; false when the block never replays.</summary>
    private static bool WriteReasoningItem(
        Utf8JsonWriter writer,
        ConversationPart.ReasoningPart reasoning,
        List<string> effects)
    {
        if (reasoning.Carrier is not { } carrier)
        {
            AddEffect(effects, "lossy_thinking_omitted_from_prompt");
            return false;
        }

        bool hasId = carrier.ItemId is { IsEmpty: false };
        switch (carrier.Kind)
        {
            case ConversationCarrierKind.Redacted:
                writer.WriteStartObject();
                writer.WriteString("type", "reasoning");
                writer.WriteStartArray("summary");
                writer.WriteEndArray();
                writer.WritePropertyName("encrypted_content");
                (carrier.EncryptedContent ?? carrier.Signature).WriteTo(writer);
                writer.WriteEndObject();
                return true;
            case ConversationCarrierKind.Compaction when hasId && carrier.EncryptedContent is not null:
                writer.WriteStartObject();
                WriteText(writer, "id", carrier.ItemId!.Value);
                writer.WriteString("type", "compaction");
                WriteText(writer, "encrypted_content", carrier.EncryptedContent!.Value);
                writer.WriteEndObject();
                return true;
            case ConversationCarrierKind.Compaction:
                AddEffect(effects, "lossy_thinking_omitted_from_prompt");
                return false;
            case ConversationCarrierKind.Reasoning when hasId:
                writer.WriteStartObject();
                WriteText(writer, "id", carrier.ItemId!.Value);
                writer.WriteString("type", "reasoning");
                WriteSummary(writer, reasoning.SummaryText);
                writer.WritePropertyName("encrypted_content");
                JsJsonWriter.WriteString(writer, carrier.EncryptedContent?.Decode() ?? string.Empty);
                writer.WriteEndObject();
                return true;
            case ConversationCarrierKind.Reasoning:
                AddEffect(effects, "lossy_thinking_omitted_from_prompt");
                return false;
            default:
                throw new ArgumentOutOfRangeException(nameof(reasoning), carrier.Kind, "Unexpected carrier kind.");
        }
    }

    private static void WriteSummary(Utf8JsonWriter writer, ConversationText? summary)
    {
        string? text = summary?.Decode();
        writer.WriteStartArray("summary");
        if (!string.IsNullOrEmpty(text) && !string.Equals(text, ThinkingText, StringComparison.Ordinal))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "summary_text");
            writer.WritePropertyName("text");
            JsJsonWriter.WriteString(writer, text);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteInstructions(Utf8JsonWriter writer, ConversationRequest request)
    {
        string? instructions = JoinInstructions(request);
        writer.WritePropertyName("instructions");
        if (instructions is null)
        {
            writer.WriteNullValue();
            return;
        }

        JsJsonWriter.WriteString(writer, instructions);
    }

    private static string? JoinInstructions(ConversationRequest request)
    {
        if (request.Instructions.Length == 0)
        {
            return null;
        }

        var text = new System.Text.StringBuilder();
        foreach (ConversationPart part in request.Instructions)
        {
            if (part is not ConversationPart.TextPart block)
            {
                continue;
            }

            if (text.Length > 0)
            {
                text.Append(' ');
            }

            text.Append(block.Text.Decode());
        }

        return text.Length > 0 ? text.ToString() : null;
    }

    private static void WriteTools(Utf8JsonWriter writer, ConversationRequest request)
    {
        ConversationToolDeclaration[]? tools = request.Tools;
        if (tools is null || tools.Length == 0)
        {
            writer.WriteNull("tools");
            return;
        }

        writer.WriteStartArray("tools");
        foreach (ConversationToolDeclaration tool in tools)
        {
            switch (tool)
            {
                case ConversationToolDeclaration.BuiltinTool builtin:
                    throw new ConversationTranslationException(
                        ConversationUnsupportedFeature.BuiltinTool,
                        builtin.WireTag.Decode());
                case ConversationToolDeclaration.FunctionTool function:
                    WriteFunctionTool(writer, function);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(
                        nameof(request), tool.GetType().Name, "Unexpected tool declaration.");
            }
        }

        writer.WriteEndArray();
    }

    private static void WriteFunctionTool(Utf8JsonWriter writer, ConversationToolDeclaration.FunctionTool tool)
    {
        writer.WriteStartObject();
        writer.WriteString("type", "function");
        WriteText(writer, "name", tool.Name);
        writer.WritePropertyName("parameters");
        WriteNormalizedSchema(writer, tool.ParametersSchema);
        if (tool.Description is { IsEmpty: false } description)
        {
            WriteText(writer, "description", description);
        }

        writer.WriteEndObject();
    }

    private static void WriteNormalizedSchema(Utf8JsonWriter writer, ConversationJson schema)
    {
        JsonRewriteParseResult parsed = JsonRewriteParser.Parse(schema.Memory, rejectDuplicateKeys: false);
        if (!parsed.Success || parsed.Root is null)
        {
            schema.WriteTo(writer);
            return;
        }

        JsonRewriteSerializer.Write(writer, JsonRewriteResponsesProducers.NormalizeParameters(parsed.Root));
    }

    private static void WriteToolChoice(Utf8JsonWriter writer, ConversationToolChoice? choice)
    {
        writer.WritePropertyName("tool_choice");
        switch (choice)
        {
            case null:
            case { Kind: ConversationToolChoiceKind.Auto }:
                writer.WriteStringValue("auto");
                return;
            case { Kind: ConversationToolChoiceKind.None }:
                writer.WriteStringValue("none");
                return;
            case { Kind: ConversationToolChoiceKind.Required }:
                writer.WriteStringValue("required");
                return;
            case { Kind: ConversationToolChoiceKind.Named }:
                writer.WriteStartObject();
                writer.WriteString("type", "function");
                WriteText(writer, "name", choice.Name ?? default);
                writer.WriteEndObject();
                return;
            default:
                throw new ArgumentOutOfRangeException(nameof(choice), choice, "Unexpected tool choice.");
        }
    }

    private static void WriteTextFormat(Utf8JsonWriter writer, ConversationOutputFormat? format)
    {
        if (format is not ConversationOutputFormat.JsonSchemaFormat schema)
        {
            return;
        }

        writer.WriteStartObject("text");
        writer.WriteStartObject("format");
        writer.WriteString("type", "json_schema");
        if (schema.Name is { } name)
        {
            WriteText(writer, "name", name);
        }
        else
        {
            writer.WriteString("name", DefaultOutputName);
        }

        writer.WritePropertyName("schema");
        schema.Schema.WriteTo(writer);
        if (schema.Description is { } description)
        {
            WriteText(writer, "description", description);
        }

        if (schema.Strict is { } strict)
        {
            writer.WriteBoolean("strict", strict);
        }

        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    private static void WriteReasoning(Utf8JsonWriter writer, ConversationRequest request, ModelProfile profile)
    {
        string? candidate = ResolveEffortCandidate(request.Reasoning);
        if (candidate is null)
        {
            return;
        }

        string effort = CopilotResponsesPatchPlan.ClampEffort(candidate, profile, out string? clamped)
            ? clamped!
            : candidate;
        writer.WriteStartObject("reasoning");
        writer.WriteString("effort", effort);
        // Decided from the caller's value, not the clamped one: a caller who asked for `none` never
        // starts receiving summaries because the effort moved onto the ladder.
        if (string.Equals(candidate, "none", StringComparison.Ordinal))
        {
            writer.WriteNull("summary");
        }
        else
        {
            writer.WriteString("summary", "detailed");
        }

        writer.WriteEndObject();
        writer.WriteStartArray("include");
        writer.WriteStringValue(EncryptedReasoningInclude);
        writer.WriteEndArray();
    }

    private static string? ResolveEffortCandidate(ConversationReasoning reasoning)
    {
        if (reasoning.Mode == ConversationReasoningMode.Disabled)
        {
            return "none";
        }

        if (reasoning.Effort is { IsEmpty: false } effort)
        {
            return effort.Decode();
        }

        if (reasoning.Mode == ConversationReasoningMode.Adaptive)
        {
            return "medium";
        }

        if (reasoning.Mode == ConversationReasoningMode.Enabled)
        {
            // The route always supplies a reasoning-effort resolver whose configured default is
            // `high` (`config-store.ts:63-65`, `config.ts:85`), so the translator's `?? 'medium'` is
            // dead there; ghcp has no per-model overrides until 0011 and answers `high` too.
            return "high";
        }

        return null;
    }

    private static (string? SafetyIdentifier, string? PromptCacheKey) ParseUserId(string? userId)
    {
        if (string.IsNullOrEmpty(userId))
        {
            return (null, null);
        }

        return (ParseAccountId(userId), ParseSessionId(userId));
    }

    private static string? ParseAccountId(string userId)
    {
        // /user_([^_]+)_account/
        int start = userId.IndexOf("user_", StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        int valueStart = start + "user_".Length;
        int valueEnd = userId.IndexOf('_', valueStart);
        if (valueEnd <= valueStart
            || !userId.AsSpan(valueEnd).StartsWith("_account", StringComparison.Ordinal))
        {
            return null;
        }

        return userId[valueStart..valueEnd];
    }

    private static string? ParseSessionId(string userId)
    {
        // /_session_(.+)$/
        int start = userId.IndexOf("_session_", StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        int valueStart = start + "_session_".Length;
        return userId.Length > valueStart ? userId[valueStart..] : null;
    }

    private static void WriteNullableString(Utf8JsonWriter writer, string field, string? value)
    {
        writer.WritePropertyName(field);
        if (value is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            JsJsonWriter.WriteString(writer, value);
        }
    }

    private static void WriteNumberOrNull(Utf8JsonWriter writer, string field, double? value)
    {
        writer.WritePropertyName(field);
        if (value is { } number)
        {
            JsJsonWriter.WriteNumber(writer, number);
        }
        else
        {
            writer.WriteNullValue();
        }
    }

    private static void WriteText(Utf8JsonWriter writer, string field, ConversationText text)
    {
        writer.WritePropertyName(field);
        text.WriteTo(writer);
    }

    /// <summary>The facts the written item list determines, mirroring ghc-proxy's payload scan.</summary>
    private sealed class InputScan
    {
        public int PhaseCount { get; private set; }

        public bool HasAgentInitiator { get; private set; }

        public bool Vision { get; private set; }

        public void NotePhase() => PhaseCount++;

        public void NoteVision() => Vision = true;

        /// <summary>
        /// The reference reads the last input item: no `role` or `role:"assistant"` starts an agent
        /// turn, any other role starts a user turn.
        /// </summary>
        public void NoteRoleless() => HasAgentInitiator = true;

        public void NoteMessage(string role) =>
            HasAgentInitiator = string.Equals(role, "assistant", StringComparison.Ordinal);
    }
}
