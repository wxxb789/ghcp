using Ghcp.Features.ModelResolution;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.GenerativePipeline;

public readonly record struct PassthroughDecision(
    PassthroughTier Tier,
    ClientProtocol ClientProtocol,
    UpstreamWire Wire)
{
    public ProxyError? Rejection { get; init; }

    public static PassthroughDecision ForForwardRaw(ClientProtocol clientProtocol, UpstreamWire wire) =>
        new(PassthroughTier.ForwardRaw, clientProtocol, wire);

    public static PassthroughDecision Decide(
        ClientProtocol clientProtocol,
        IReadOnlyList<UpstreamWire> candidates,
        RequestFacts facts,
        ModelResolutionResult? resolution) =>
        Decide(
            clientProtocol,
            candidates,
            facts,
            resolution is null ? null : new ModelProfile(resolution.Model));

    public static PassthroughDecision Decide(
        ClientProtocol clientProtocol,
        IReadOnlyList<UpstreamWire> candidates,
        RequestFacts facts,
        ModelProfile? profile)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(facts);

        if (clientProtocol == ClientProtocol.OpenAiChat)
        {
            UpstreamWire chatWire = candidates.Count > 0 ? candidates[0] : UpstreamWire.CopilotChat;
            return chatWire == UpstreamWire.CopilotChat
                ? new PassthroughDecision(PassthroughTier.PassthroughPatched, clientProtocol, chatWire)
                : new PassthroughDecision(PassthroughTier.Translated, clientProtocol, chatWire);
        }

        if (clientProtocol == ClientProtocol.AnthropicMessages)
        {
            UpstreamWire messagesWire = candidates.Count > 0 ? candidates[0] : UpstreamWire.CopilotMessages;
            if (messagesWire != UpstreamWire.CopilotMessages)
            {
                return new PassthroughDecision(PassthroughTier.Translated, clientProtocol, messagesWire);
            }

            return DecideMessages(facts, profile);
        }

        if (clientProtocol == ClientProtocol.OpenAiResponses)
        {
            UpstreamWire responsesWire = candidates.Count > 0 ? candidates[0] : UpstreamWire.CopilotResponses;
            return DecideResponses(responsesWire, profile);
        }

        UpstreamWire wire = candidates.Count > 0 ? candidates[0] : UpstreamWire.CopilotChat;
        return new PassthroughDecision(PassthroughTier.Translated, clientProtocol, wire);
    }

    public const string FormatNotSupportedMessage =
        "Anthropic output_config.format requires a model whose native Messages endpoint accepts output_config, or Responses endpoint support.";

    public const string NonNativePendingMessage =
        "Messages for this model are not supported until the Chat and Responses paths exist (Goal 0007).";

    public const string ResponsesUnknownModelMessage = "The selected model could not be resolved.";

    public const string ResponsesEndpointNotSupportedMessage =
        "The selected model does not support the responses endpoint.";

    private static PassthroughDecision DecideMessages(RequestFacts facts, ModelProfile? profile)
    {
        bool hasFormat = facts.OutputConfigFormat == OutputConfigFormatState.Present;
        bool native = profile is not null
            && profile.SupportsEndpoint("/v1/messages")
            && (!hasFormat
                || (profile.SupportsOutputConfig
                    && profile.SupportsStructuredOutputs
                    && !facts.OutputConfigFormatStrict
                    && !facts.OutputConfigFormatDescription));
        if (native)
        {
            return new PassthroughDecision(
                PassthroughTier.PassthroughPatched,
                ClientProtocol.AnthropicMessages,
                UpstreamWire.CopilotMessages);
        }

        ProxyError rejection;
        if (hasFormat && profile?.SupportsEndpoint("/responses") != true)
        {
            rejection = new ProxyError(
                ProxyErrorKind.InvalidRequest,
                400,
                FormatNotSupportedMessage,
                Param: "output_config.format",
                Code: "unsupported_output_config_format");
        }
        else
        {
            rejection = new ProxyError(
                ProxyErrorKind.InvalidRequest,
                400,
                NonNativePendingMessage,
                Param: "model");
        }

        return new PassthroughDecision(
            PassthroughTier.Translated,
            ClientProtocol.AnthropicMessages,
            UpstreamWire.CopilotChat)
        {
            Rejection = rejection,
        };
    }

    private static PassthroughDecision DecideResponses(UpstreamWire wire, ModelProfile? profile)
    {
        if (wire != UpstreamWire.CopilotResponses)
        {
            return new PassthroughDecision(
                PassthroughTier.Translated,
                ClientProtocol.OpenAiResponses,
                wire);
        }

        if (profile?.Model is null)
        {
            return new PassthroughDecision(
                PassthroughTier.Translated,
                ClientProtocol.OpenAiResponses,
                UpstreamWire.CopilotResponses)
            {
                Rejection = new ProxyError(
                    ProxyErrorKind.InvalidRequest,
                    400,
                    ResponsesUnknownModelMessage,
                    Param: "model"),
            };
        }

        if (!profile.SupportsEndpoint("/responses"))
        {
            return new PassthroughDecision(
                PassthroughTier.Translated,
                ClientProtocol.OpenAiResponses,
                UpstreamWire.CopilotResponses)
            {
                Rejection = new ProxyError(
                    ProxyErrorKind.InvalidRequest,
                    400,
                    ResponsesEndpointNotSupportedMessage,
                    Param: "model"),
            };
        }

        return new PassthroughDecision(
            PassthroughTier.PassthroughPatched,
            ClientProtocol.OpenAiResponses,
            UpstreamWire.CopilotResponses);
    }
}
