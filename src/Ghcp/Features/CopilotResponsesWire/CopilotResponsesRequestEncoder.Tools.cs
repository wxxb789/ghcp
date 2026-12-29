using System.Text.Json;
using Ghcp.Features.ModelResolution;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsJson;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.CopilotResponsesWire;

/// <summary>Tools, tool choice, reasoning effort and the user-id split of the Responses request cell.</summary>
public static partial class CopilotResponsesRequestEncoder
{
    private static void WriteTools(Utf8JsonWriter writer, ConversationRequest request, List<string> effects)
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
                    WriteFunctionTool(writer, function, effects);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(
                        nameof(request), tool.GetType().Name, "Unexpected tool declaration.");
            }
        }

        writer.WriteEndArray();
    }

    private static void WriteFunctionTool(
        Utf8JsonWriter writer,
        ConversationToolDeclaration.FunctionTool tool,
        List<string> effects)
    {
        if (tool.Strict is not null && !tool.StrictCarried)
        {
            AddEffect(effects, "lossy_field_ignored:tools[*].strict");
        }

        writer.WriteStartObject();
        writer.WriteString("type", "function");
        WriteText(writer, "name", tool.Name);
        writer.WritePropertyName("parameters");
        WriteNormalizedSchema(writer, tool.ParametersSchema);
        if (tool.Description is { IsEmpty: false } description)
        {
            WriteText(writer, "description", description);
        }

        if (tool.Strict is { } strict && tool.StrictCarried)
        {
            writer.WriteBoolean("strict", strict);
        }

        writer.WriteEndObject();
    }

    private static void WriteNormalizedSchema(Utf8JsonWriter writer, ConversationJson schema)
    {
        if (!JsonRewriteResponsesProducers.ContainsSchemaAnnotation(schema.Span))
        {
            schema.WriteTo(writer);
            return;
        }

        JsonRewriteParseResult parsed = JsonRewriteParser.Parse(schema.Memory, rejectDuplicateKeys: false);
        if (!parsed.Success || parsed.Root is null)
        {
            schema.WriteTo(writer);
            return;
        }

        JsonRewriteSerializer.Write(writer, JsonRewriteResponsesProducers.NormalizeParameters(parsed.Root));
    }

    private static void WriteToolChoice(
        Utf8JsonWriter writer,
        ConversationToolChoice? choice,
        List<string> effects)
    {
        if (choice?.ParallelToolCalls is not null)
        {
            AddEffect(effects, "lossy_field_ignored:tool_choice.disable_parallel_tool_use");
        }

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


    private static void WriteReasoning(
        Utf8JsonWriter writer,
        ConversationRequest request,
        ModelProfile profile,
        RequestPolicyOptions policies,
        List<string> effects)
    {
        if (request.Reasoning.Mode == ConversationReasoningMode.Disabled && request.Reasoning.Effort is not null)
        {
            // Disabled reasoning wins: the effort has nowhere to go on this wire.
            AddEffect(effects, "lossy_field_ignored:output_config.effort");
        }

        string? candidate = ResolveEffortCandidate(request.Reasoning, request.ResolvedModel, policies);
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

    private static string? ResolveEffortCandidate(
        ConversationReasoning reasoning,
        string resolvedModel,
        RequestPolicyOptions policies)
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
            // ghc-proxy's Messages Responses strategy always supplies the configured resolver
            // (`strategy-registry.ts:148-153`), whose default is `high` (`config.ts:85`).
            return policies.GetModelReasoningEffort(resolvedModel);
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

}
