using System.Buffers;
using System.Text;
using System.Text.Json;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ModelResolution;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsJson;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.OpenAiResponsesProtocol;

/// <summary>The 0010a Responses -> Chat bridge request mapping over one validated Responses document.</summary>
public static partial class OpenAiResponsesRequestDecoder
{
    private static readonly HashSet<string> PayloadKeys = new(StringComparer.Ordinal)
    {
        "background", "model", "instructions", "input", "conversation", "previous_response_id",
        "tools", "tool_choice", "temperature", "top_p", "top_k", "max_output_tokens", "max_tool_calls",
        "metadata", "stream", "stream_options", "safety_identifier", "prompt_cache_key",
        "prompt_cache_options", "prompt_cache_retention", "truncation", "parallel_tool_calls", "store",
        "user", "prompt", "text", "reasoning", "context_management", "include", "service_tier",
        "client_metadata",
    };

    private static readonly HashSet<string> TextKeys = new(StringComparer.Ordinal) { "format", "verbosity" };
    private static readonly HashSet<string> JsonSchemaKeys = new(StringComparer.Ordinal)
    {
        "type", "name", "schema", "description", "strict",
    };
    private static readonly HashSet<string> ReasoningConfigKeys = new(StringComparer.Ordinal)
    {
        "effort", "generate_summary", "summary",
    };
    private static readonly HashSet<string> StreamOptionsKeys = new(StringComparer.Ordinal) { "include_obfuscation" };
    private static readonly HashSet<string> SimpleFormatKeys = new(StringComparer.Ordinal) { "type" };

    public static OpenAiResponsesBridgeDecoded Decode(
        RequestBufferLease lease,
        OpenAiResponsesRequestFacts facts,
        ModelProfile profile,
        string resolvedModel,
        CopilotRequestContext clientContext,
        bool useFunctionApplyPatch,
        string? effectiveEffort = null,
        OpenAiResponsesTranslationTarget target = OpenAiResponsesTranslationTarget.Chat)
    {
        JsonParseObserver.IrDecode();
        ArgumentNullException.ThrowIfNull(lease);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(clientContext);
        if (profile.Model is null)
        {
            throw Fail("invalid_request_error", "The selected model could not be resolved.");
        }

        JsonRewriteNode root = facts.Root;
        var effects = new List<string>();
        return DecodeCore(
            lease,
            root,
            facts,
            profile,
            resolvedModel,
            clientContext,
            useFunctionApplyPatch,
            effectiveEffort,
            effects,
            target);
    }

    private static OpenAiResponsesBridgeDecoded DecodeCore(
        RequestBufferLease lease,
        JsonRewriteNode root,
        OpenAiResponsesRequestFacts facts,
        ModelProfile profile,
        string resolvedModel,
        CopilotRequestContext clientContext,
        bool useFunctionApplyPatch,
        string? effectiveEffort,
        List<string> effects,
        OpenAiResponsesTranslationTarget target)
    {
        _ = lease;
        SubagentMarkerPayload? marker = null;
        string? instructions = StripInstructions(root, ref marker);
        PreparedInput input = PrepareInput(root, ref marker);
        string? modelId = resolvedModel;

        ValidatePayloadIntent(root, effects, target);

        ParsedTools parsedTools = ParseToolDeclarations(root, profile, modelId, useFunctionApplyPatch, effects, target);
        List<ParsedItem> items = ParseInputItems(input, facts, ref marker, effects, target);
        AddHistoricalDescriptors(items, parsedTools.ByKey);
        if (target != OpenAiResponsesTranslationTarget.Messages)
        {
            ValidateModelCapabilities(root, profile, modelId, parsedTools, items);
        }

        AliasRegistry aliases = CreateAliasRegistry(parsedTools.ByKey);
        ToolChoiceResult toolChoice = TranslateToolChoice(
            root.FindProperty("tool_choice"), parsedTools.ByKey, aliases, useFunctionApplyPatch, target);
        ConversationTurn[] turns = BuildTurns(instructions, items, aliases, parsedTools.ByKey);

        string? effort = effectiveEffort;
        if (!string.IsNullOrEmpty(effort))
        {
            IReadOnlyList<string>? advertised = profile.AdvertisedReasoningEffort;
            if (advertised is null || !advertised.Contains(effort, StringComparer.Ordinal))
            {
                throw TranslationFail(
                    "unsupported_reasoning_effort",
                    $"reasoning.effort={effort} is not advertised by model {modelId}.");
            }
        }

        ConversationOutputFormat? outputFormat = ResponseFormatFor(root, profile, modelId, target);

        double? maxOutputTokens = ResolveMaxOutputTokens(root, profile);
        bool? stream = root.FindProperty("stream") is { Kind: JsonRewriteNodeKind.True } ? true
            : root.FindProperty("stream") is { Kind: JsonRewriteNodeKind.False } ? false
            : null;
        double? temperature = ReadOptionalNumber(root.FindProperty("temperature"));
        double? topP = ReadOptionalNumber(root.FindProperty("top_p"));
        bool? parallelToolCalls = root.FindProperty("parallel_tool_calls") is { Kind: JsonRewriteNodeKind.True } ? true
            : root.FindProperty("parallel_tool_calls") is { Kind: JsonRewriteNodeKind.False } ? false
            : null;
        string? user = OptionalStringIfScalar(root.FindProperty("user"));

        ConversationToolDeclaration[] tools = BuildConversationTools(parsedTools.Ordered, aliases, toolChoice.AllowedKeys);
        ConversationRequest request = new(facts.Model, resolvedModel)
        {
            Instructions = [],
            Turns = turns,
            Tools = tools,
            ToolChoice = toolChoice.Choice,
            ParallelToolCalls = parallelToolCalls,
            Generation = new ConversationGeneration
            {
                MaxOutputTokens = maxOutputTokens,
                Temperature = temperature,
                TopP = topP,
            },
            Streaming = new ConversationStreaming(stream),
            Reasoning = new ConversationReasoning(
                ConversationReasoningMode.Unspecified,
                null,
                string.IsNullOrEmpty(effort) ? null : ConversationText.FromOwned(effort)),
            OutputFormat = outputFormat,
            Metadata = new ConversationMetadata { User = user is null ? null : ConversationText.FromOwned(user) },
            ClientContext = BuildClientContext(clientContext, marker),
            Extensions = new ConversationExtensions { Fields = [] },
        };

        Dictionary<string, OpenAiResponsesBridgeTool> toolMap = BuildToolMap(parsedTools.Ordered, aliases, toolChoice.AllowedKeys);
        ToolChoiceContext choiceContext = DescribeToolChoice(root.FindProperty("tool_choice"));
        var context = new OpenAiResponsesBridgeContext
        {
            RequestModel = facts.Model,
            Echo = BuildEcho(root, instructions),
            ToolMap = toolMap,
            ParallelToolCalls = parallelToolCalls,
            ToolChoiceRequired = choiceContext.Required,
            ToolChoiceNone = choiceContext.None,
            AllowedTools = choiceContext.Allowed,
            EffectiveMaxOutputTokens = maxOutputTokens,
        };
        return new OpenAiResponsesBridgeDecoded(request, context, effects);
    }

    private static ConversationClientContext BuildClientContext(CopilotRequestContext context, SubagentMarkerPayload? marker)
    {
        CopilotRequestContext normalized = SubagentMarker.Apply(context, marker);
        return new ConversationClientContext
        {
            InteractionType = normalized.InteractionType,
            InteractionId = normalized.InteractionId,
            AgentTaskId = normalized.AgentTaskId,
            ParentAgentTaskId = normalized.ParentAgentTaskId,
            ClientSessionId = normalized.ClientSessionId,
            ClientMachineId = normalized.ClientMachineId,
            IsSubagent = marker is not null,
        };
    }

    private static OpenAiResponsesEcho BuildEcho(JsonRewriteNode root, string? instructions) =>
        new()
        {
            Instructions = instructions is null ? null : ConversationText.FromOwned(instructions),
            PreviousResponseId = CompactRawValue(root.FindProperty("previous_response_id")),
            Conversation = CompactRawValue(root.FindProperty("conversation")),
            Metadata = CompactRawValue(root.FindProperty("metadata")),
            ToolChoice = CompactRawValue(root.FindProperty("tool_choice")),
            Tools = CompactRawValue(root.FindProperty("tools")),
            TopP = CompactRawValue(root.FindProperty("top_p")),
            Temperature = CompactRawValue(root.FindProperty("temperature")),
            Truncation = CompactRawValue(root.FindProperty("truncation")),
            Store = CompactRawValue(root.FindProperty("store")),
            User = CompactRawValue(root.FindProperty("user")),
            ServiceTier = CompactRawValue(root.FindProperty("service_tier")),
            ParallelToolCalls = root.FindProperty("parallel_tool_calls") is { Kind: JsonRewriteNodeKind.True } ? true
                : root.FindProperty("parallel_tool_calls") is { Kind: JsonRewriteNodeKind.False } ? false
                : null,
        };

    private static byte[]? CompactRawValue(JsonRewriteNode? node)
    {
        if (node is null || node.Kind == JsonRewriteNodeKind.Null)
        {
            return null;
        }

        ReadOnlyMemory<byte> raw = node.RawSpan();
        using JsonDocument document = JsonDocument.Parse(raw);
        var buffer = new ArrayBufferWriter<byte>(raw.Length);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            document.RootElement.WriteTo(writer);
        }

        return buffer.WrittenSpan.ToArray();
    }

    private static void ValidatePayloadIntent(
        JsonRewriteNode root,
        List<string> effects,
        OpenAiResponsesTranslationTarget target)
    {
        AssertKnownKeys(root, PayloadKeys, "payload", target);
        if (root.FindProperty("background") is { Kind: JsonRewriteNodeKind.True })
        {
            throw TranslationFail(
                "unsupported_background",
                target == OpenAiResponsesTranslationTarget.Messages
                    ? "background=true is not supported by the Messages bridge."
                    : "background=true is not supported by the Chat bridge.");
        }

        if (IsTruthy(root.FindProperty("conversation")) || IsTruthy(root.FindProperty("previous_response_id")))
        {
            throw TranslationFail(
                "unsupported_responses_state",
                "conversation and previous_response_id must be resolved by the local emulator before Chat translation.");
        }

        if (IsTruthy(root.FindProperty("prompt")))
        {
            throw TranslationFail(
                "unsupported_prompt",
                target == OpenAiResponsesTranslationTarget.Messages
                    ? "Server-side prompt templates are not resolved by the Messages bridge."
                    : "Server-side prompt templates are not resolved by the Chat bridge.");
        }

        RejectNonNull(root, "max_tool_calls", "unsupported_max_tool_calls", "max_tool_calls has no Chat Completions equivalent.");
        RejectNonNull(root, "safety_identifier", "unsupported_safety_identifier", "safety_identifier has no safe Chat Completions equivalent.");
        RejectNonNull(root, "prompt_cache_options", "unsupported_prompt_cache_options",
            "prompt_cache_options cannot be guaranteed through Chat Completions.");
        RejectNonNull(root, "prompt_cache_retention", "unsupported_prompt_cache_retention",
            "prompt_cache_retention cannot be guaranteed through Chat Completions.");

        if (StringValue(root.FindProperty("truncation")) == "auto")
        {
            throw TranslationFail("unsupported_truncation", "truncation=auto cannot be represented through Chat Completions.");
        }

        if (root.FindProperty("context_management") is { Kind: JsonRewriteNodeKind.Array, Elements.Count: > 0 })
        {
            throw TranslationFail(
                "unsupported_responses_compaction",
                "context_management cannot be represented through Chat Completions.");
        }

        RejectNonNull(root, "service_tier", "unsupported_service_tier", "service_tier has no safe Chat Completions mapping.");

        if (IsNonNull(root.FindProperty("client_metadata")))
        {
            effects.Add("lossy_client_metadata_omitted");
        }

        if (IsNonNull(root.FindProperty("prompt_cache_key")))
        {
            effects.Add("lossy_prompt_cache_key");
        }

        if (root.FindProperty("stream_options") is { } streamOptions && streamOptions.Kind != JsonRewriteNodeKind.Null)
        {
            AssertKnownKeys(streamOptions, StreamOptionsKeys, "stream_options");
            if (IsNonNull(streamOptions.FindProperty("include_obfuscation")))
            {
                effects.Add("lossy_stream_obfuscation");
            }
        }

        if (root.FindProperty("reasoning") is { } reasoning && reasoning.Kind != JsonRewriteNodeKind.Null)
        {
            AssertKnownKeys(reasoning, ReasoningConfigKeys, "reasoning");
            bool hasSummary = reasoning.FindProperty("summary") is { Kind: not JsonRewriteNodeKind.Null };
            bool hasGenerateSummary = reasoning.FindProperty("generate_summary") is { Kind: not JsonRewriteNodeKind.Null };
            if (hasGenerateSummary)
            {
                effects.Add("deprecated_field_upgraded:reasoning.generate_summary");
            }

            if (hasSummary || hasGenerateSummary)
            {
                effects.Add("lossy_reasoning_summary");
            }
        }

        if (root.FindProperty("include") is { } include && include.Kind != JsonRewriteNodeKind.Null)
        {
            if (include.Kind == JsonRewriteNodeKind.Array)
            {
                foreach (JsonRewriteNode entry in include.Elements!)
                {
                    string value = StringValue(entry) ?? JsValueText(entry);
                    if (value == "reasoning.encrypted_content")
                    {
                        effects.Add("lossy_reasoning_include");
                    }
                    else
                    {
                        throw TranslationFail(
                            "unsupported_include",
                            $"include={value} cannot be represented through Chat Completions.");
                    }
                }
            }
        }

        if (root.FindProperty("text") is { } text && text.Kind != JsonRewriteNodeKind.Null)
        {
            if (text.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                throw TranslationFail("unsupported_responses_field", "text must be an object when provided.");
            }

            AssertKnownKeys(text, TextKeys, "text", target);
            if (IsNonNull(text.FindProperty("verbosity")))
            {
                effects.Add("lossy_text_verbosity");
            }
        }
    }

    private static void RejectNonNull(JsonRewriteNode root, string property, string kind, string message)
    {
        JsonRewriteNode? node = root.FindProperty(property);
        if (node is not null && node.Kind != JsonRewriteNodeKind.Null)
        {
            throw TranslationFail(kind, message);
        }
    }

    private static ConversationOutputFormat? ResponseFormatFor(
        JsonRewriteNode root,
        ModelProfile model,
        string modelId,
        OpenAiResponsesTranslationTarget target)
    {
        JsonRewriteNode? text = root.FindProperty("text");
        if (text is not { Kind: JsonRewriteNodeKind.ObjectValue })
        {
            return null;
        }

        JsonRewriteNode? format = text.FindProperty("format");
        if (format is null || format.Kind == JsonRewriteNodeKind.Null)
        {
            return null;
        }

        if (format.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            throw TranslationFail("unsupported_structured_output", "text.format must be an object when provided.");
        }

        string type = RequiredString(format.FindProperty("type"), "text.format.type");
        AssertKnownKeys(format, type == "json_schema" ? JsonSchemaKeys : SimpleFormatKeys, "text.format", target);
        if (type == "text")
        {
            return new ConversationOutputFormat.TextFormat();
        }

        if (type == "json_object")
        {
            return new ConversationOutputFormat.JsonObjectFormat();
        }

        if (type != "json_schema")
        {
            throw TranslationFail(
                "unsupported_structured_output",
                target == OpenAiResponsesTranslationTarget.Messages
                    ? $"text.format.type={type} is not supported by Messages."
                    : $"text.format.type={type} is not supported by Chat.");
        }

        if (target != OpenAiResponsesTranslationTarget.Messages && model.AdvertisesStructuredOutputs != true)
        {
            throw TranslationFail(
                "unsupported_structured_output",
                $"JSON Schema output is not advertised by model {modelId}.");
        }

        string name = RequiredString(format.FindProperty("name"), "text.format.name");
        JsonRewriteNode? schema = format.FindProperty("schema");
        if (schema is not { Kind: JsonRewriteNodeKind.ObjectValue })
        {
            throw TranslationFail("unsupported_structured_output", "text.format.schema must be a JSON object.");
        }

        ConversationText? description = null;
        JsonRewriteNode? descriptionNode = format.FindProperty("description");
        if (descriptionNode is not null && descriptionNode.Kind != JsonRewriteNodeKind.Null)
        {
            description = ConversationText.FromOwned(RequiredText(descriptionNode, "text.format.description"));
        }

        bool? strict = null;
        JsonRewriteNode? strictNode = format.FindProperty("strict");
        if (strictNode is not null && strictNode.Kind != JsonRewriteNodeKind.Null)
        {
            if (strictNode.Kind is not (JsonRewriteNodeKind.True or JsonRewriteNodeKind.False))
            {
                throw TranslationFail("unsupported_structured_output", "text.format.strict must be boolean when provided.");
            }

            strict = strictNode.Kind == JsonRewriteNodeKind.True;
        }

        return new ConversationOutputFormat.JsonSchemaFormat(
            ConversationJson.FromOwned(schema.RawSpan().ToArray()),
            ConversationText.FromOwned(name),
            description,
            strict);
    }

    private static double? ResolveMaxOutputTokens(JsonRewriteNode root, ModelProfile model)
    {
        JsonRewriteNode? node = root.FindProperty("max_output_tokens");
        if (node is not null)
        {
            return node.Kind == JsonRewriteNodeKind.Number && node.TryGetNumber(out double value) ? value : null;
        }

        return model.MaxOutputTokens;
    }

    private static double? ReadOptionalNumber(JsonRewriteNode? node) =>
        node is { Kind: JsonRewriteNodeKind.Number } && node.TryGetNumber(out double value) ? value : null;

    private static string? OptionalStringIfScalar(JsonRewriteNode? node) =>
        node is { Kind: JsonRewriteNodeKind.StringValue } && node.TryGetString(out string? value) ? value : null;

    private static ToolChoiceContext DescribeToolChoice(JsonRewriteNode? node)
    {
        if (node is null || node.Kind == JsonRewriteNodeKind.Null)
        {
            return default;
        }

        if (node.Kind == JsonRewriteNodeKind.StringValue)
        {
            string? value = StringValue(node);
            return new ToolChoiceContext(value == "required", value == "none", null);
        }

        if (node.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return default;
        }

        string? type = StringValue(node.FindProperty("type"));
        if (type is "function" or "custom")
        {
            string name = StringValue(node.FindProperty("name")) ?? string.Empty;
            string? ns = StringValue(node.FindProperty("namespace"));
            return new ToolChoiceContext(true, false, [new OpenAiResponsesBridgeToolReference(type, name, ns)]);
        }

        if (type == "apply_patch")
        {
            return new ToolChoiceContext(true, false, [new OpenAiResponsesBridgeToolReference("custom", "apply_patch", null)]);
        }

        if (type == "allowed_tools")
        {
            bool required = StringValue(node.FindProperty("mode")) == "required";
            var references = new List<OpenAiResponsesBridgeToolReference>();
            if (node.FindProperty("tools") is { Kind: JsonRewriteNodeKind.Array } tools)
            {
                foreach (JsonRewriteNode entry in tools.Elements!)
                {
                    if (entry.Kind != JsonRewriteNodeKind.ObjectValue)
                    {
                        continue;
                    }

                    references.Add(new OpenAiResponsesBridgeToolReference(
                        StringValue(entry.FindProperty("type")) ?? string.Empty,
                        StringValue(entry.FindProperty("name")) ?? string.Empty,
                        StringValue(entry.FindProperty("namespace"))));
                }
            }

            return new ToolChoiceContext(required, false, [.. references]);
        }

        return default;
    }

    private readonly record struct ToolChoiceContext(
        bool Required,
        bool None,
        OpenAiResponsesBridgeToolReference[]? Allowed);

    internal static ProxyErrorException TranslationFail(string kind, string message) =>
        new(new ProxyError(ProxyErrorKind.TranslationFailure, 400, message, Code: kind));

    internal static ProxyErrorException Fail(string kind, string message) =>
        kind == "invalid_request_error"
            ? throw new ProxyErrorException(ProxyError.InvalidRequest(400, message))
            : throw TranslationFail(kind, message);

    internal static bool IsRecord(JsonRewriteNode? node) => node is { Kind: JsonRewriteNodeKind.ObjectValue };

    internal static bool IsNonNull(JsonRewriteNode? node) => node is not null && node.Kind != JsonRewriteNodeKind.Null;

    internal static bool IsTruthy(JsonRewriteNode? node) => node is not null && node.IsTruthy();

    internal static string? StringValue(JsonRewriteNode? node) =>
        node is { Kind: JsonRewriteNodeKind.StringValue } && node.TryGetString(out string? text) ? text : null;

    internal static string JsValueText(JsonRewriteNode? node)
    {
        if (node is null)
        {
            return "undefined";
        }

        return node.Kind switch
        {
            JsonRewriteNodeKind.Null => "null",
            JsonRewriteNodeKind.True => "true",
            JsonRewriteNodeKind.False => "false",
            JsonRewriteNodeKind.StringValue => StringValue(node) ?? string.Empty,
            JsonRewriteNodeKind.Number => node.TryGetNumber(out double number) ? JsNumber(number) : "NaN",
            JsonRewriteNodeKind.Array => string.Join(',', node.Elements!.Select(static element =>
                element.Kind == JsonRewriteNodeKind.Null ? string.Empty : JsValueText(element))),
            _ => "[object Object]",
        };
    }

    private static string JsNumber(double value)
    {
        Span<byte> buffer = stackalloc byte[JsNumberText.MaximumLength];
        return Encoding.UTF8.GetString(buffer[..JsNumberText.WriteFinite(value, buffer)]);
    }

    internal static string RequiredString(JsonRewriteNode? node, string path)
    {
        if (node is null || node.Kind == JsonRewriteNodeKind.Null)
        {
            throw TranslationFail("invalid_responses_field", $"{path} is required.");
        }

        return OptionalString(node, path)!;
    }

    internal static string? OptionalString(JsonRewriteNode? node, string path)
    {
        if (node is null || node.Kind == JsonRewriteNodeKind.Null)
        {
            return null;
        }

        if (node.Kind != JsonRewriteNodeKind.StringValue || !node.TryGetString(out string? value) || value!.Length == 0)
        {
            throw TranslationFail("invalid_responses_field", $"{path} must be a non-empty string when provided.");
        }

        return value;
    }

    internal static string RequiredText(JsonRewriteNode? node, string path)
    {
        if (node is null || node.Kind == JsonRewriteNodeKind.Null || node.Kind != JsonRewriteNodeKind.StringValue)
        {
            throw TranslationFail("invalid_responses_field", $"{path} must be a string.");
        }

        return node.TryGetString(out string? value) ? value ?? string.Empty : string.Empty;
    }

    internal static void AssertKnownKeys(
        JsonRewriteNode value,
        HashSet<string> keys,
        string path,
        OpenAiResponsesTranslationTarget target = OpenAiResponsesTranslationTarget.Chat)
    {
        if (value.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            throw TranslationFail("unsupported_responses_field", $"{path} must be an object.");
        }

        foreach (JsonRewriteProperty property in value.Properties!)
        {
            if (!keys.Contains(property.Name) && property.Value.Kind != JsonRewriteNodeKind.Null)
            {
                throw TranslationFail(
                    "unsupported_responses_field",
                    target == OpenAiResponsesTranslationTarget.Messages
                        ? $"{path}.{property.Name} is not supported by the Responses-to-Messages bridge."
                        : $"{path}.{property.Name} is not supported by the Responses-to-Chat bridge.");
            }
        }
    }

    internal static void ValidateModelCapabilities(
        JsonRewriteNode root,
        ModelProfile model,
        string modelId,
        ParsedTools tools,
        List<ParsedItem> items)
    {
        if (model.AdvertisesToolCalls != true
            && (tools.Ordered.Count > 0 || items.Any(static item => item is ParsedCall or ParsedOutput)))
        {
            throw TranslationFail("unsupported_tool_calls", $"Model {modelId} does not advertise Chat tool calls.");
        }

        bool parallelTrue = root.FindProperty("parallel_tool_calls") is { Kind: JsonRewriteNodeKind.True };
        if (model.AdvertisesParallelToolCalls != true && (parallelTrue || HasParallelBatch(items)))
        {
            throw TranslationFail(
                "unsupported_parallel_tool_calls",
                $"Model {modelId} does not advertise parallel tool calls.");
        }

        bool streamTrue = root.FindProperty("stream") is { Kind: JsonRewriteNodeKind.True };
        if (streamTrue && model.AdvertisesStreaming == false)
        {
            throw TranslationFail("unsupported_streaming", $"Model {modelId} does not advertise streaming.");
        }

        if (model.AdvertisesVision != true && ContainsImage(items))
        {
            throw TranslationFail("unsupported_vision", $"Model {modelId} does not advertise vision input.");
        }
    }
}
