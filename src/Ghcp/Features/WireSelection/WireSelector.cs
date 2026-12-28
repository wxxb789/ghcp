using Ghcp.Features.ModelResolution;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.WireSelection;

public static class WireSelector
{
    private const string ImageOnlyMessage =
        "This model only supports Images. Use /v1/images/generations or /v1/images/edits.";

    public static WireSelection Select(ClientProtocol clientProtocol, RequestFacts facts, ModelProfile profile) =>
        Select(clientProtocol, facts, profile, default);

    public static WireSelection Select(
        ClientProtocol clientProtocol,
        RequestFacts facts,
        ModelProfile profile,
        WireSelectionOptions options)
    {
        if (clientProtocol == ClientProtocol.OpenAiResponses)
        {
            return SelectResponses(profile, options);
        }

        if (profile.IsImageOnly)
        {
            return new WireSelection(default, new ProxyError(ProxyErrorKind.InvalidRequest, 400, ImageOnlyMessage, "model"));
        }

        if (clientProtocol == ClientProtocol.OpenAiChat)
        {
            if (!options.DisableCrossWireReach && profile.Model is not null)
            {
                if (!profile.SupportsEndpoint("/chat/completions") && profile.SupportsEndpoint("/responses"))
                {
                    return new WireSelection(new PassthroughDecision(
                        PassthroughTier.Translated, clientProtocol, UpstreamWire.CopilotResponses));
                }

                if (!profile.SupportsEndpoint("/chat/completions") && profile.SupportsEndpoint("/v1/messages"))
                {
                    return new WireSelection(new PassthroughDecision(
                        PassthroughTier.Translated, clientProtocol, UpstreamWire.CopilotMessages));
                }
            }

            return new WireSelection(new PassthroughDecision(PassthroughTier.PassthroughPatched, clientProtocol, UpstreamWire.CopilotChat));
        }

        if (clientProtocol != ClientProtocol.AnthropicMessages)
        {
            throw new ArgumentOutOfRangeException(nameof(clientProtocol));
        }

        bool hasFormat = facts.OutputConfigFormat == OutputConfigFormatState.Present;
        if (CopilotFidelityTable.CanServeNativeMessages(facts, profile, hasFormat))
        {
            return new WireSelection(new PassthroughDecision(PassthroughTier.PassthroughPatched, clientProtocol, UpstreamWire.CopilotMessages));
        }

        // ghc-proxy selects before family mapping. Keep the pinned native exception, but never
        // infer a Responses candidate from a family default (2026-12-19, Goal 0007 probe r3).
        if (profile.ResolutionReason != ModelResolutionReason.Family && profile.SupportsEndpoint("/responses"))
        {
            return new WireSelection(
                new PassthroughDecision(PassthroughTier.Translated, clientProtocol, UpstreamWire.CopilotResponses));
        }

        return new WireSelection(
            new PassthroughDecision(PassthroughTier.Translated, clientProtocol, UpstreamWire.CopilotChat),
            hasFormat ? SemanticFieldList.OutputFormatError : null);
    }

    private static WireSelection SelectResponses(ModelProfile profile, WireSelectionOptions options)
    {
        if (profile.Model is null)
        {
            return Rejected("The selected model could not be resolved.");
        }

        if (profile.SupportsEndpoint("/responses"))
        {
            return new WireSelection(new PassthroughDecision(
                options.ResponsesEmulator ? PassthroughTier.Translated : PassthroughTier.PassthroughPatched,
                ClientProtocol.OpenAiResponses,
                UpstreamWire.CopilotResponses));
        }

        if (options.ResponsesChatCompletionsFallback && profile.SupportsEndpoint("/chat/completions"))
        {
            return new WireSelection(new PassthroughDecision(
                PassthroughTier.Translated, ClientProtocol.OpenAiResponses, UpstreamWire.CopilotChat));
        }

        if (!options.DisableCrossWireReach && profile.SupportsEndpoint("/v1/messages"))
        {
            return new WireSelection(new PassthroughDecision(
                PassthroughTier.Translated, ClientProtocol.OpenAiResponses, UpstreamWire.CopilotMessages));
        }

        return Rejected("The selected model does not support the responses endpoint.");
    }

    private static WireSelection Rejected(string message) =>
        new(
            new PassthroughDecision(PassthroughTier.Translated, ClientProtocol.OpenAiResponses, UpstreamWire.CopilotResponses),
            new ProxyError(ProxyErrorKind.InvalidRequest, 400, message, "model"));
}
