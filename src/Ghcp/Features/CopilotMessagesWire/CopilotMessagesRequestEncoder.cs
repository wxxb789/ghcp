using System.Buffers;
using System.Text.Json;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ModelResolution;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsJson;

namespace Ghcp.Features.CopilotMessagesWire;

/// <summary>
/// The IR -&gt; Messages wire translated request encoder: a clean Messages JSON body with the
/// initiator/context headers of the native Messages path.
/// </summary>
public static class CopilotMessagesRequestEncoder
{
    public static CopilotMessagesEncodedRequest Encode(ConversationRequest request, ModelProfile profile)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(profile);

        var effects = new List<string>(request.Extensions.Fields.Length + 4);
        foreach (ConversationExtension extension in request.Extensions.Fields)
        {
            effects.Add("lossy_field_ignored:" + extension.Path);
        }

        if (request.Metadata.ServiceTier is not null)
        {
            throw new ConversationTranslationException(ConversationUnsupportedFeature.ServiceTier);
        }

        var systemBlocks = new List<ConversationText>();
        foreach (ConversationPart part in request.Instructions)
        {
            AddSystemBlock(systemBlocks, part);
        }

        foreach (ConversationTurn turn in request.Turns)
        {
            if (turn.Role is not (ConversationRole.System or ConversationRole.Developer))
            {
                continue;
            }

            foreach (ConversationPart part in turn.Parts)
            {
                AddSystemBlock(systemBlocks, part);
            }
        }

        double maxTokens = ResolveMaxTokens(request, profile, effects);
        ValidateTools(request);
        ValidateOutputFormat(request.OutputFormat);
        ValidateReasoning(request.Reasoning);

        var output = new ArrayBufferWriter<byte>(Math.Max(512, request.Turns.Length * 256));
        using (var writer = new Utf8JsonWriter(output))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("model");
            JsJsonWriter.WriteString(writer, request.ResolvedModel);
            writer.WritePropertyName("max_tokens");
            JsJsonWriter.WriteNumber(writer, maxTokens);
            if (systemBlocks.Count > 0)
            {
                writer.WriteStartArray("system");
                foreach (ConversationText block in systemBlocks)
                {
                    writer.WriteStartObject();
                    writer.WriteString("type", "text");
                    writer.WritePropertyName("text");
                    block.WriteTo(writer);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            }

            WriteMessages(writer, request.Turns);
            WriteTools(writer, request.Tools);
            WriteToolChoice(writer, request);
            if (request.Generation.StopSequences is { Length: > 0 } stop)
            {
                writer.WriteStartArray("stop_sequences");
                foreach (ConversationText sequence in stop)
                {
                    sequence.WriteTo(writer);
                }

                writer.WriteEndArray();
            }

            WriteNumber(writer, "temperature", request.Generation.Temperature);
            WriteNumber(writer, "top_p", request.Generation.TopP);
            if (request.Streaming.Stream is { } stream)
            {
                writer.WriteBoolean("stream", stream);
            }

            if (request.Metadata.User is { } user)
            {
                writer.WriteStartObject("metadata");
                writer.WritePropertyName("user_id");
                user.WriteTo(writer);
                writer.WriteEndObject();
            }

            WriteReasoning(writer, request);
            WriteOutputConfig(writer, request);
            writer.WriteEndObject();
        }

        Dictionary<string, string> headers = InitiatorResolution.BuildMessagesHeaders(request.ClientContext, null);
        return new CopilotMessagesEncodedRequest(output.WrittenMemory, headers, effects);
    }

    private static void AddSystemBlock(List<ConversationText> blocks, ConversationPart part)
    {
        if (part is not ConversationPart.TextPart text)
        {
            throw new ConversationTranslationException(ConversationUnsupportedFeature.InputContent);
        }

        blocks.Add(text.Text);
    }

    private static double ResolveMaxTokens(ConversationRequest request, ModelProfile profile, List<string> effects)
    {
        double? requested = request.Generation.MaxOutputTokens;
        if (requested is null)
        {
            if (profile.MaxOutputTokens is not { } catalog || catalog <= 0)
            {
                throw new ConversationTranslationException(ConversationUnsupportedFeature.MaxOutputTokens);
            }

            requested = catalog;
        }

        double value = requested.Value;
        if (profile.MaxOutputTokens is { } limit && limit > 0 && value > limit)
        {
            value = limit;
            effects.Add("messages.output_tokens_lowered");
        }

        return value;
    }

    private static void ValidateTools(ConversationRequest request)
    {
        if (request.Tools is not { } tools)
        {
            return;
        }

        foreach (ConversationToolDeclaration tool in tools)
        {
            if (tool is ConversationToolDeclaration.BuiltinTool builtin)
            {
                throw new ConversationTranslationException(
                    ConversationUnsupportedFeature.BuiltinTool,
                    builtin.WireTag.Decode());
            }

            if (tool is ConversationToolDeclaration.FunctionTool { Strict: true })
            {
                throw new ConversationTranslationException(ConversationUnsupportedFeature.ToolStrict);
            }
        }
    }

    private static void ValidateOutputFormat(ConversationOutputFormat? format)
    {
        switch (format)
        {
            case null:
            case ConversationOutputFormat.TextFormat:
                return;
            case ConversationOutputFormat.JsonObjectFormat:
                throw new ConversationTranslationException(ConversationUnsupportedFeature.StructuredOutput);
            case ConversationOutputFormat.JsonSchemaFormat schema:
                if (schema.Description is not null || schema.Strict is not null)
                {
                    throw new ConversationTranslationException(ConversationUnsupportedFeature.StructuredOutput);
                }

                return;
            default:
                throw new ConversationTranslationException(ConversationUnsupportedFeature.StructuredOutput);
        }
    }

    private static void ValidateReasoning(ConversationReasoning reasoning)
    {
        if (reasoning.Effort is { } effort)
        {
            string value = effort.Decode();
            if (value is not ("low" or "medium" or "high" or "xhigh" or "max"))
            {
                throw new ConversationTranslationException(ConversationUnsupportedFeature.ReasoningEffort);
            }
        }
    }

    private static void WriteMessages(Utf8JsonWriter writer, ConversationTurn[] turns)
    {
        writer.WriteStartArray("messages");
        int index = 0;
        while (index < turns.Length)
        {
            ConversationTurn turn = turns[index];
            if (turn.Role is ConversationRole.System or ConversationRole.Developer)
            {
                index++;
                continue;
            }

            if (IsToolResultCarrier(turn))
            {
                var results = new List<ConversationPart.ToolResultPart>();
                while (index < turns.Length && IsToolResultCarrier(turns[index]))
                {
                    foreach (ConversationPart part in turns[index].Parts)
                    {
                        if (part is ConversationPart.ToolResultPart result)
                        {
                            results.Add(result);
                        }
                    }

                    index++;
                }

                writer.WriteStartObject();
                writer.WriteString("role", "user");
                writer.WriteStartArray("content");
                foreach (ConversationPart.ToolResultPart result in results)
                {
                    WriteToolResultBlock(writer, result);
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
                continue;
            }

            if (turn.Role == ConversationRole.User)
            {
                if (turn.Parts.Length > 0)
                {
                    writer.WriteStartObject();
                    writer.WriteString("role", "user");
                    writer.WriteStartArray("content");
                    foreach (ConversationPart part in turn.Parts)
                    {
                        WriteContentBlock(writer, part);
                    }

                    writer.WriteEndArray();
                    writer.WriteEndObject();
                }

                index++;
                continue;
            }

            if (turn.Role == ConversationRole.Assistant)
            {
                if (turn.Parts.Length > 0)
                {
                    writer.WriteStartObject();
                    writer.WriteString("role", "assistant");
                    writer.WriteStartArray("content");
                    foreach (ConversationPart part in turn.Parts)
                    {
                        WriteContentBlock(writer, part);
                    }

                    writer.WriteEndArray();
                    writer.WriteEndObject();
                }

                index++;
                continue;
            }

            throw new ConversationTranslationException(ConversationUnsupportedFeature.InputContent);
        }

        writer.WriteEndArray();
    }

    private static bool IsToolResultCarrier(ConversationTurn turn) =>
        turn.Role == ConversationRole.Tool
        || (turn.Role == ConversationRole.User
            && turn.Parts.Length > 0
            && Array.TrueForAll(turn.Parts, static part => part is ConversationPart.ToolResultPart));

    private static void WriteContentBlock(Utf8JsonWriter writer, ConversationPart part)
    {
        switch (part)
        {
            case ConversationPart.TextPart text:
                writer.WriteStartObject();
                writer.WriteString("type", "text");
                writer.WritePropertyName("text");
                text.Text.WriteTo(writer);
                writer.WriteEndObject();
                break;
            case ConversationPart.ImagePart image:
                WriteImageBlock(writer, image);
                break;
            case ConversationPart.ToolCallPart call:
                WriteToolUseBlock(writer, call);
                break;
            case ConversationPart.ToolResultPart result:
                WriteToolResultBlock(writer, result);
                break;
            default:
                throw new ConversationTranslationException(ConversationUnsupportedFeature.InputContent);
        }
    }

    private static void WriteImageBlock(Utf8JsonWriter writer, ConversationPart.ImagePart image)
    {
        string? mediaType = null;
        string? data = null;
        if (image.Base64 is { } base64 && image.MediaType is { } media)
        {
            mediaType = media.Decode();
            data = base64.Decode();
        }
        else if (image.Url is { } url && TryParseDataUrl(url.Decode(), out string parsedMedia, out string parsedData))
        {
            mediaType = parsedMedia;
            data = parsedData;
        }

        if (mediaType is null || data is null)
        {
            throw new ConversationTranslationException(ConversationUnsupportedFeature.InputImage);
        }

        writer.WriteStartObject();
        writer.WriteString("type", "image");
        writer.WriteStartObject("source");
        writer.WriteString("type", "base64");
        writer.WriteString("media_type", mediaType);
        writer.WriteString("data", data);
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    private static bool TryParseDataUrl(string url, out string mediaType, out string data)
    {
        mediaType = string.Empty;
        data = string.Empty;
        if (!url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int comma = url.IndexOf(',');
        if (comma <= "data:".Length)
        {
            return false;
        }

        string meta = url["data:".Length..comma];
        const string base64Suffix = ";base64";
        if (!meta.EndsWith(base64Suffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        mediaType = meta[..^base64Suffix.Length];
        if (mediaType.Length == 0)
        {
            return false;
        }

        data = url[(comma + 1)..];
        return true;
    }

    private static void WriteToolUseBlock(Utf8JsonWriter writer, ConversationPart.ToolCallPart call)
    {
        writer.WriteStartObject();
        writer.WriteString("type", "tool_use");
        writer.WritePropertyName("id");
        call.CallId.WriteTo(writer);
        writer.WritePropertyName("name");
        call.Name.WriteTo(writer);
        writer.WritePropertyName("input");
        if (call.ArgumentsJson.IsEmpty)
        {
            writer.WriteStartObject();
            writer.WriteEndObject();
        }
        else
        {
            call.ArgumentsJson.WriteTo(writer);
        }

        writer.WriteEndObject();
    }

    private static void WriteToolResultBlock(Utf8JsonWriter writer, ConversationPart.ToolResultPart result)
    {
        writer.WriteStartObject();
        writer.WriteString("type", "tool_result");
        writer.WritePropertyName("tool_use_id");
        result.CallId.WriteTo(writer);
        writer.WriteStartArray("content");
        if (result.Parts.Length == 0 && result.ContentText is { } text)
        {
            writer.WriteStartObject();
            writer.WriteString("type", "text");
            writer.WritePropertyName("text");
            text.WriteTo(writer);
            writer.WriteEndObject();
        }
        else
        {
            foreach (ConversationPart part in result.Parts)
            {
                switch (part)
                {
                    case ConversationPart.TextPart content:
                        writer.WriteStartObject();
                        writer.WriteString("type", "text");
                        writer.WritePropertyName("text");
                        content.Text.WriteTo(writer);
                        writer.WriteEndObject();
                        break;
                    case ConversationPart.ImagePart image:
                        WriteImageBlock(writer, image);
                        break;
                    default:
                        throw new ConversationTranslationException(ConversationUnsupportedFeature.InputContent);
                }
            }
        }

        writer.WriteEndArray();
        if (result.IsError is { } isError)
        {
            writer.WriteBoolean("is_error", isError);
        }

        writer.WriteEndObject();
    }

    private static void WriteTools(Utf8JsonWriter writer, ConversationToolDeclaration[]? tools)
    {
        if (tools is not { Length: > 0 })
        {
            return;
        }

        writer.WriteStartArray("tools");
        foreach (ConversationToolDeclaration tool in tools)
        {
            if (tool is not ConversationToolDeclaration.FunctionTool function)
            {
                throw new ConversationTranslationException(ConversationUnsupportedFeature.BuiltinTool);
            }

            writer.WriteStartObject();
            writer.WritePropertyName("name");
            function.Name.WriteTo(writer);
            if (function.Description is { IsEmpty: false } description)
            {
                writer.WritePropertyName("description");
                description.WriteTo(writer);
            }

            writer.WritePropertyName("input_schema");
            function.ParametersSchema.WriteTo(writer);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteToolChoice(Utf8JsonWriter writer, ConversationRequest request)
    {
        ConversationToolChoice? choice = request.ToolChoice;
        bool disableParallel = request.ParallelToolCalls == false || choice?.ParallelToolCalls == false;
        if (choice is null && !disableParallel)
        {
            return;
        }

        writer.WriteStartObject("tool_choice");
        switch (choice)
        {
            case null:
            case { Kind: ConversationToolChoiceKind.Auto }:
                writer.WriteString("type", "auto");
                break;
            case { Kind: ConversationToolChoiceKind.None }:
                writer.WriteString("type", "none");
                break;
            case { Kind: ConversationToolChoiceKind.Required }:
                writer.WriteString("type", "any");
                break;
            case { Kind: ConversationToolChoiceKind.Named }:
                writer.WriteString("type", "tool");
                writer.WritePropertyName("name");
                (choice.Name ?? default).WriteTo(writer);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(request), choice, "Unexpected tool choice.");
        }

        if (disableParallel)
        {
            writer.WriteBoolean("disable_parallel_tool_use", true);
        }

        writer.WriteEndObject();
    }

    private static void WriteReasoning(Utf8JsonWriter writer, ConversationRequest request)
    {
        ConversationReasoning reasoning = request.Reasoning;
        if (reasoning.Mode == ConversationReasoningMode.Enabled
            && reasoning.BudgetTokens is { } budget
            && budget > 0)
        {
            writer.WriteStartObject("thinking");
            writer.WriteString("type", "enabled");
            writer.WritePropertyName("budget_tokens");
            JsJsonWriter.WriteNumber(writer, budget);
            writer.WriteEndObject();
        }
    }

    private static void WriteOutputConfig(Utf8JsonWriter writer, ConversationRequest request)
    {
        ConversationText? effort = request.Reasoning.Effort;
        ConversationOutputFormat.JsonSchemaFormat? schema = request.OutputFormat as ConversationOutputFormat.JsonSchemaFormat;
        if (effort is null && schema is null)
        {
            return;
        }

        writer.WriteStartObject("output_config");
        if (effort is { } effortText)
        {
            writer.WritePropertyName("effort");
            effortText.WriteTo(writer);
        }

        if (schema is not null)
        {
            writer.WriteStartObject("format");
            writer.WriteString("type", "json_schema");
            writer.WritePropertyName("schema");
            schema.Schema.WriteTo(writer);
            writer.WriteEndObject();
        }

        writer.WriteEndObject();
    }

    private static void WriteNumber(Utf8JsonWriter writer, string name, double? value)
    {
        if (value is { } number)
        {
            writer.WritePropertyName(name);
            JsJsonWriter.WriteNumber(writer, number);
        }
    }
}
