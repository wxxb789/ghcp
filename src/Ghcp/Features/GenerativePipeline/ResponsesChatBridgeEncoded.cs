using Ghcp.Features.CopilotChatWire;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Kernel.Conversation;

namespace Ghcp.Features.GenerativePipeline;

/// <summary>The encoded bridge request, its response context and the counted effects.</summary>
public sealed class ResponsesChatBridgeEncoded(
    CopilotChatEncodedRequest encoded,
    ConversationRequest request,
    OpenAiResponsesBridgeContext context,
    IReadOnlyList<string> effects)
{
    public CopilotChatEncodedRequest Encoded { get; } = encoded;

    public ConversationRequest Request { get; } = request;

    public OpenAiResponsesBridgeContext Context { get; } = context;

    public IReadOnlyList<string> Effects { get; } = effects;
}
