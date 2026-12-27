using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.CopilotResponsesWire;

/// <summary>
/// The Copilot Responses outbound wire: the passthrough patch plan, the `/input_tokens` plan and
/// the translated cell's request encoder. Named after the slice's adapter convention
/// (<c>CopilotChatAdapter</c>); a type named <c>CopilotResponsesWire</c> would shadow the enclosing
/// namespace and yield CS0118 from <c>Ghcp.Features.GenerativePipeline</c>.
/// </summary>
public sealed class CopilotResponsesAdapter : IOutboundConversationWire
{
    public UpstreamWire Wire => UpstreamWire.CopilotResponses;

    public string Path => "responses";

    public CopilotResponsesPatchPlan BuildPassthrough(
        OpenAiResponsesRequestFacts facts,
        ModelResolutionResult resolution,
        ModelProfile profile,
        CopilotRequestContext context,
        RequestPolicyOptions? policies = null) =>
        CopilotResponsesPatchPlan.Build(facts, resolution, profile, context, policies);

    public CopilotResponsesPatchPlan BuildInputTokens(OpenAiResponsesRequestFacts facts) =>
        CopilotResponsesPatchPlan.BuildInputTokens(facts);

    /// <summary>The translated Messages -&gt; Responses cell: the encoder plus the ops 8-11 plan.</summary>
    public CopilotResponsesEncodedRequest Encode(
        ConversationRequest request,
        ModelProfile profile,
        RequestPolicyOptions? policies = null) =>
        CopilotResponsesRequestEncoder.Encode(request, profile, policies);

    public CopilotResponsesPatchPlan BuildTranslated(
        CopilotResponsesTranslatedFacts facts,
        ModelProfile profile,
        CopilotRequestContext clientContext,
        RequestPolicyOptions? policies = null) =>
        CopilotResponsesPatchPlan.BuildTranslated(facts, profile, clientContext, policies);
}
