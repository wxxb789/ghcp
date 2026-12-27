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

    public CopilotMessagesEncodedRequest Encode(ConversationRequest request, ModelProfile profile) =>
        CopilotMessagesRequestEncoder.Encode(request, profile);

    public ConversationResponse DecodeResponse(ReadOnlyMemory<byte> body, List<string> effects) =>
        CopilotMessagesResponseDecoder.Decode(body, effects);

    public CopilotMessagesSseDecoder CreateStreamDecoder(Action<ConversationStreamEvent> emit) =>
        new(emit);
}
