using Ghcp.Features.CopilotMessagesWire;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.GenerativePipeline;

/// <summary>
/// The handler-ordered Responses -> Messages bridge request path: emulator-absent store rule,
/// effort clamp, target-aware decoder, then the IR-driven Messages encoder.
/// </summary>
public static class ResponsesMessagesRequest
{
    public const string StoreMessage =
        "store defaults to true and requires the local Responses emulator; set store=false for stateless Messages translation.";

    public const string MaxOutputTokensMessage =
        "Responses request has no max_output_tokens and the model advertises no max_output_tokens.";

    public static ResponsesMessagesEncoded Encode(
        OpenAiResponsesAdapter adapter,
        RequestBufferLease lease,
        OpenAiResponsesRequestFacts facts,
        ModelProfile profile,
        ModelResolutionResult resolution,
        CopilotRequestContext clientContext,
        bool useFunctionApplyPatch, bool emulatorPrepared = false)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(resolution);
        ArgumentNullException.ThrowIfNull(clientContext);

        if (!emulatorPrepared && facts.Root.FindProperty("store") is not { Kind: JsonRewriteNodeKind.False })
        {
            throw new ProxyErrorException(new ProxyError(
                ProxyErrorKind.InvalidRequest,
                400,
                StoreMessage,
                Param: "store",
                Code: "unsupported_responses_state"));
        }

        var effects = new List<string>();
        string? effort = facts.ReasoningEffort;
        if (!string.IsNullOrEmpty(effort)
            && CopilotResponsesPatchPlan.ClampEffort(effort, profile, out string? clamped)
            && clamped is not null)
        {
            effort = clamped;
            effects.Add("responses.reasoning_effort_lowered");
        }

        OpenAiResponsesBridgeDecoded decoded;
        CopilotMessagesEncodedRequest encoded;
        try
        {
            decoded = adapter.Decode(
                lease,
                facts,
                profile,
                resolution.ResolvedModel,
                clientContext,
                useFunctionApplyPatch,
                effort,
                OpenAiResponsesTranslationTarget.Messages);
            encoded = CopilotMessagesRequestEncoder.Encode(decoded.Request, profile);
        }
        catch (ConversationTranslationException failure)
        {
            throw new ProxyErrorException(Map(failure));
        }

        effects.AddRange(decoded.Effects);
        effects.AddRange(encoded.Effects);
        return new ResponsesMessagesEncoded(encoded, decoded.Request, decoded.Context, effects);
    }

    public static ResponsesMessagesEncoded Encode(
        RequestBufferLease lease,
        OpenAiResponsesRequestFacts facts,
        ModelProfile profile,
        ModelResolutionResult resolution,
        CopilotRequestContext clientContext,
        bool useFunctionApplyPatch, bool emulatorPrepared = false) =>
        Encode(
            new OpenAiResponsesAdapter(),
            lease,
            facts,
            profile,
            resolution,
            clientContext,
            useFunctionApplyPatch,
            emulatorPrepared);

    private static ProxyError Map(ConversationTranslationException failure) =>
        failure.Feature switch
        {
            ConversationUnsupportedFeature.MaxOutputTokens => Reject(MaxOutputTokensMessage, "unsupported_max_tokens"),
            ConversationUnsupportedFeature.ToolStrict => Reject(
                "Responses function tools with strict:true cannot be forwarded through the Messages execution path.",
                "unsupported_tool_strict"),
            ConversationUnsupportedFeature.ReasoningEffort => Reject(
                "Responses reasoning effort cannot be forwarded through the Messages execution path.",
                "unsupported_reasoning_effort"),
            ConversationUnsupportedFeature.StructuredOutput => Reject(
                "Responses text.format cannot be represented on the Messages execution path.",
                "unsupported_structured_output"),
            ConversationUnsupportedFeature.InputImage => Reject(
                "Responses image input must be a base64 data URL for the Messages execution path.",
                "unsupported_input_image"),
            ConversationUnsupportedFeature.InputContent => Reject(
                "Responses system and developer content must be text for the Messages execution path.",
                "unsupported_input_content"),
            ConversationUnsupportedFeature.StopSequences => Reject(
                "Responses stop sequences cannot be forwarded through the Messages execution path.",
                "unsupported_stop_sequences"),
            ConversationUnsupportedFeature.ServiceTier => Reject(
                "service_tier has no safe Messages mapping.",
                "unsupported_service_tier"),
            _ => throw new ArgumentOutOfRangeException(nameof(failure), failure.Feature, "Unexpected unsupported IR feature."),
        };

    private static ProxyError Reject(string message, string code) =>
        new(ProxyErrorKind.TranslationFailure, 400, message, Code: code);
}
