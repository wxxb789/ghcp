using System.Buffers;
using System.Text.Json;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsJson;

namespace Ghcp.Features.CopilotChatWire;

/// <summary>Projects a borrowed conversation into an owned Chat request and upstream context.</summary>
public static partial class CopilotChatRequestEncoder
{
    public static CopilotChatEncodedRequest Encode(
        ConversationRequest request,
        CopilotChatEncoderMode mode = CopilotChatEncoderMode.Normal)
    {
        RequireEncodable(request);
        bool shaped = mode == CopilotChatEncoderMode.Normal;

        var effects = new List<string>(request.Extensions.Fields.Length);
        foreach (ConversationExtension extension in request.Extensions.Fields)
        {
            effects.Add("lossy_field_ignored:" + extension.Path);
        }

        AddPartLosses(request.Instructions, "system[*]", effects);
        foreach (ConversationTurn turn in request.Turns)
        {
            AddPartLosses(turn.Parts, "messages[*].content[*]", effects);
        }

        if (request.Metadata.ContextManagement is not null)
        {
            effects.Add("lossy_field_ignored:context_management");
        }

        List<ChatProjectedMessage> messages = ProjectMessages(
            request, effects, out int? firstSystem, out int? lastNonUser, out bool hasAssistantOrTool);
        CopilotChatRequestShaping.ChatCacheCheckpoints checkpoints = CopilotChatRequestShaping.CacheCheckpoints(
            firstSystem, request.Tools is { Length: > 0 } tools ? tools.Length - 1 : null, lastNonUser);

        var output = new ArrayBufferWriter<byte>();
        // A tool schema may reach the validator's 1024-level limit. The wrapper can
        // add a level; raw values are already validated and need no second parse.
        using var writer = new Utf8JsonWriter(output);
        writer.WriteStartObject();
        writer.WritePropertyName("model");
        JsJsonWriter.WriteString(writer, request.ResolvedModel);
        writer.WriteStartArray("messages");
        bool hasImage = false;
        for (int index = 0; index < messages.Count; index++)
        {
            hasImage |= WriteMessage(writer, messages[index], shaped && checkpoints.OnMessage(index), effects);
        }

        writer.WriteEndArray();
        WriteNumber(writer, "max_completion_tokens", request.Generation.MaxOutputTokens);
        if (request.Generation.StopSequences is { } stop)
        {
            writer.WriteStartArray("stop");
            foreach (ConversationText reason in stop)
            {
                reason.WriteTo(writer);
            }

            writer.WriteEndArray();
        }

        if (request.Streaming.Stream is { } stream)
        {
            writer.WriteBoolean("stream", stream);
        }

        WriteNumber(writer, "temperature", request.Generation.Temperature);
        WriteNumber(writer, "top_p", request.Generation.TopP);
        WriteNumber(writer, "top_k", request.Generation.TopK);
        WriteOptionalText(writer, "user", request.Metadata.User);
        if (request.Tools is { } declarations)
        {
            WriteTools(writer, declarations, checkpoints, shaped, effects);
        }

        if (request.ToolChoice is { } choice)
        {
            WriteToolChoice(writer, choice, effects);
        }

        if (request.ParallelToolCalls is { } parallelToolCalls)
        {
            writer.WriteBoolean("parallel_tool_calls", parallelToolCalls);
        }

        WriteOutputFormat(writer, request.OutputFormat);
        WriteReasoning(writer, request, effects);
        if (shaped && CopilotChatRequestShaping.StreamOptions(request.Streaming.Stream) is { } streamOptions)
        {
            WriteShapingValue(writer, CopilotChatRequestShaping.StreamOptionsKey, streamOptions);
        }

        writer.WriteEndObject();
        writer.Flush();
        return new CopilotChatEncodedRequest(
            output.WrittenMemory,
            CopilotChatRequestShaping.Headers(request.ClientContext, hasAssistantOrTool, hasImage),
            effects);
    }

    private static void WriteTools(
        Utf8JsonWriter writer,
        ConversationToolDeclaration[] declarations,
        CopilotChatRequestShaping.ChatCacheCheckpoints checkpoints,
        bool shaped,
        List<string> effects)
    {
        writer.WriteStartArray("tools");
        for (int index = 0; index < declarations.Length; index++)
        {
            var tool = (ConversationToolDeclaration.FunctionTool)declarations[index];
            if (tool.Strict is not null && !tool.StrictCarried)
            {
                effects.Add("lossy_field_ignored:tools[*].strict");
            }

            writer.WriteStartObject();
            writer.WriteString("type", "function");
            writer.WriteStartObject("function");
            WriteText(writer, "name", tool.Name);
            WriteOptionalText(writer, "description", tool.Description);
            writer.WritePropertyName("parameters");
            tool.ParametersSchema.WriteTo(writer);
            if (tool.Strict is { } strict && tool.StrictCarried)
            {
                writer.WriteBoolean("strict", strict);
            }

            writer.WriteEndObject();
            if (shaped && checkpoints.OnTool(index))
            {
                WriteShapingValue(writer, CopilotChatRequestShaping.CacheControlKey, CopilotChatRequestShaping.CacheControl);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteToolChoice(Utf8JsonWriter writer, ConversationToolChoice choice, List<string> effects)
    {
        if (choice.ParallelToolCalls is not null)
        {
            effects.Add("lossy_field_ignored:tool_choice.disable_parallel_tool_use");
        }

        if (choice.Kind == ConversationToolChoiceKind.Named)
        {
            writer.WriteStartObject("tool_choice");
            writer.WriteString("type", "function");
            writer.WriteStartObject("function");
            WriteText(writer, "name", choice.Name!.Value);
            writer.WriteEndObject();
            writer.WriteEndObject();
            return;
        }

        writer.WriteString("tool_choice", choice.Kind switch
        {
            ConversationToolChoiceKind.Auto => "auto",
            ConversationToolChoiceKind.None => "none",
            ConversationToolChoiceKind.Required => "required",
            _ => throw new ArgumentOutOfRangeException(nameof(choice)),
        });
    }

    private static void WriteReasoning(Utf8JsonWriter writer, ConversationRequest request, List<string> effects)
    {
        ConversationReasoning reasoning = request.Reasoning;
        if (reasoning.Mode == ConversationReasoningMode.Disabled)
        {
            if (reasoning.Effort is not null)
            {
                effects.Add("lossy_field_ignored:output_config.effort");
            }

            return;
        }

        double? budget = reasoning.BudgetTokens;
        if (reasoning.Mode == ConversationReasoningMode.Adaptive)
        {
            effects.Add("lossy_adaptive_budget_synthesized");
            budget = 24000;
        }

        (string? effort, double? wireBudget) = CopilotChatRequestShaping.ThinkingProfile(
            request.ResolvedModel, budget, reasoning.Effort?.Decode());
        if (effort is not null)
        {
            writer.WriteString(CopilotChatRequestShaping.ReasoningEffortKey, effort);
        }

        if (reasoning.BudgetTokens is not null && wireBudget is null)
        {
            effects.Add("lossy_field_ignored:thinking.budget_tokens");
        }

        WriteNumber(writer, CopilotChatRequestShaping.ThinkingBudgetKey, wireBudget);
    }

    /// <summary>
    /// The IR features Chat cannot carry. The translated request path raises them here; the count route
    /// strips what it can count first and calls this itself, so both share one precedence list.
    /// </summary>
    internal static void RequireExpressible(ConversationRequest request)
    {
        if (request.OutputFormat is not null)
        {
            throw new ConversationTranslationException(ConversationUnsupportedFeature.OutputFormat);
        }

        RequireEncodable(request);
    }

    /// <summary>The Encode path: everything RequireExpressible rejects except OutputFormat, which the Chat wire can now write.</summary>
    internal static void RequireEncodable(ConversationRequest request)
    {
        if (request.Metadata.ServiceTier is not null)
        {
            throw new ConversationTranslationException(ConversationUnsupportedFeature.ServiceTier);
        }

        if (request.Tools is { } tools)
        {
            foreach (ConversationToolDeclaration tool in tools)
            {
                if (tool is ConversationToolDeclaration.BuiltinTool builtin)
                {
                    throw new ConversationTranslationException(
                        ConversationUnsupportedFeature.BuiltinTool,
                        builtin.WireTag.Decode());
                }
            }
        }

        foreach (ConversationTurn turn in request.Turns)
        {
            foreach (ConversationPart part in turn.Parts)
            {
                if (part is ConversationPart.ToolAdditionPart { Definition: not null })
                {
                    throw new ConversationTranslationException(ConversationUnsupportedFeature.InlineToolDefinition);
                }
            }
        }
    }

    private static void WriteOutputFormat(Utf8JsonWriter writer, ConversationOutputFormat? format)
    {
        switch (format)
        {
            case ConversationOutputFormat.JsonObjectFormat:
                writer.WriteStartObject("response_format");
                writer.WriteString("type", "json_object");
                writer.WriteEndObject();
                break;
            case ConversationOutputFormat.JsonSchemaFormat schema:
                writer.WriteStartObject("response_format");
                writer.WriteString("type", "json_schema");
                writer.WriteStartObject("json_schema");
                if (schema.Name is { } name)
                {
                    WriteText(writer, "name", name);
                }

                writer.WritePropertyName("schema");
                schema.Schema.WriteTo(writer);
                WriteOptionalText(writer, "description", schema.Description);
                if (schema.Strict is { } strict)
                {
                    writer.WriteBoolean("strict", strict);
                }

                writer.WriteEndObject();
                writer.WriteEndObject();
                break;
            default:
                break;
        }
    }

    private static void AddPartLosses(ReadOnlySpan<ConversationPart> parts, string path, List<string> effects)
    {
        foreach (ConversationPart part in parts)
        {
            if (part.CacheHint is not null)
            {
                effects.Add("lossy_field_ignored:" + path + ".cache_control");
            }

            if (part is ConversationPart.TextPart { Citations: not null })
            {
                effects.Add("lossy_field_ignored:" + path + ".citations");
            }

            if (part is ConversationPart.DocumentPart { Title: not null })
            {
                effects.Add("lossy_field_ignored:" + path + ".title");
            }

            if (part is ConversationPart.ToolResultPart result)
            {
                AddPartLosses(result.Parts, path + ".content[*]", effects);
            }
        }
    }

    private static void WriteNumber(Utf8JsonWriter writer, string property, double? value)
    {
        if (value is { } number)
        {
            writer.WritePropertyName(property);
            JsJsonWriter.WriteNumber(writer, number);
        }
    }

    private static void WriteText(Utf8JsonWriter writer, string property, ConversationText text)
    {
        writer.WritePropertyName(property);
        text.WriteTo(writer);
    }

    private static void WriteOptionalText(Utf8JsonWriter writer, string property, ConversationText? text)
    {
        if (text is { } value)
        {
            WriteText(writer, property, value);
        }
    }

    private static void WriteShapingValue(Utf8JsonWriter writer, string property, Kernel.JsonRewrite.JsonRewriteValue value)
    {
        writer.WritePropertyName(property);
        writer.WriteRawValue(value.Encoded, skipInputValidation: true);
    }
}
