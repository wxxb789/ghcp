using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.CopilotChatWire;

public sealed class CopilotChatAdapter : IOutboundConversationWire
{
    public UpstreamWire Wire => UpstreamWire.CopilotChat;

    public string Path => "chat/completions";

    public CopilotChatPatchPlan BuildPassthrough(
        OpenAiChatRequestFacts facts,
        ModelResolutionResult resolution,
        CopilotRequestContext context) => CopilotChatPatchPlan.Build(facts, resolution, context);

    public CopilotChatEncodedRequest Encode(ConversationRequest request) => CopilotChatRequestEncoder.Encode(request);
}
