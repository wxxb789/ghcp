using Ghcp.Features.ModelResolution;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.WireSelection;

public static class WireSelector
{
    private const string ImageOnlyMessage =
        "This model only supports Images. Use /v1/images/generations or /v1/images/edits.";

    private const string ResponsesPendingMessage =
        "Messages for this model are not supported until the Responses path exists (Goal 0009).";

    public static WireSelection Select(ClientProtocol clientProtocol, RequestFacts facts, ModelProfile profile)
    {
        if (clientProtocol == ClientProtocol.OpenAiResponses)
        {
            return SelectResponses(profile);
        }

        if (profile.IsImageOnly)
        {
            return new WireSelection(default, new ProxyError(ProxyErrorKind.InvalidRequest, 400, ImageOnlyMessage, "model"));
        }

        if (clientProtocol == ClientProtocol.OpenAiChat)
        {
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
                new PassthroughDecision(PassthroughTier.Translated, clientProtocol, UpstreamWire.CopilotResponses),
                new ProxyError(ProxyErrorKind.InvalidRequest, 400, ResponsesPendingMessage, "model"));
        }

        return new WireSelection(
            new PassthroughDecision(PassthroughTier.Translated, clientProtocol, UpstreamWire.CopilotChat),
            hasFormat ? SemanticFieldList.OutputFormatError : null);
    }

    private static WireSelection SelectResponses(ModelProfile profile)
    {
        string? rejection = profile.Model switch
        {
            null => "The selected model could not be resolved.",
            _ when !profile.SupportsEndpoint("/responses") => "The selected model does not support the responses endpoint.",
            _ => null,
        };
        return new WireSelection(
            new PassthroughDecision(
                rejection is null ? PassthroughTier.PassthroughPatched : PassthroughTier.Translated,
                ClientProtocol.OpenAiResponses,
                UpstreamWire.CopilotResponses),
            rejection is null ? null : new ProxyError(ProxyErrorKind.InvalidRequest, 400, rejection, "model"));
    }
}
