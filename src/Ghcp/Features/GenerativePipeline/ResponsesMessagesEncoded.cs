using Ghcp.Features.CopilotMessagesWire;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Kernel.Conversation;

namespace Ghcp.Features.GenerativePipeline;

/// <summary>The encoded Responses -> Messages bridge request, response context and counted effects.</summary>
public sealed class ResponsesMessagesEncoded(
    CopilotMessagesEncodedRequest encoded,
    ConversationRequest request,
    OpenAiResponsesBridgeContext context,
    IReadOnlyList<string> effects)
{
    public CopilotMessagesEncodedRequest Encoded { get; } = encoded;

    public ConversationRequest Request { get; } = request;

    public OpenAiResponsesBridgeContext Context { get; } = context;

    public IReadOnlyList<string> Effects { get; } = effects;
}
