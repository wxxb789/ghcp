using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ModelResolution;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.CopilotMessagesWire;

public sealed class CopilotMessagesAdapter : IOutboundConversationWire
{
    public UpstreamWire Wire => UpstreamWire.CopilotMessages;

    public string Path => "v1/messages";

    public CopilotMessagesPatchPlan BuildPassthrough(
        AnthropicMessagesRequestFacts facts,
        ModelResolutionResult resolution,
        ModelProfile profile,
        CopilotRequestContext context,
        string? betaHeader) =>
        CopilotMessagesPatchPlan.Build(facts, resolution, profile, context, betaHeader);
}
