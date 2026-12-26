using Ghcp.Kernel.Conversation;

namespace Ghcp.Features.OpenAiResponsesProtocol;

/// <summary>The decoded bridge request, its response context and the counted bridge effects.</summary>
public sealed class OpenAiResponsesBridgeDecoded(
    ConversationRequest request,
    OpenAiResponsesBridgeContext context,
    IReadOnlyList<string> effects)
{
    public ConversationRequest Request { get; } = request;

    public OpenAiResponsesBridgeContext Context { get; } = context;

    public IReadOnlyList<string> Effects { get; } = effects;
}
