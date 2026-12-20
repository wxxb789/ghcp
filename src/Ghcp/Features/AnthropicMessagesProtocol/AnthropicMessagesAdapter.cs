using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.AnthropicMessagesProtocol;

public sealed class AnthropicMessagesAdapter : IInboundConversationAdapter
{
    public ClientProtocol Protocol => ClientProtocol.AnthropicMessages;

    public AnthropicMessagesValidationResult Validate(
        ReadOnlyMemory<byte> body,
        string? contentType,
        Func<string, RequestFacts, bool> acceptToolReference) =>
        AnthropicMessagesRequestValidator.ValidateForRouting(body, contentType, acceptToolReference);

    public ConversationRequest Decode(
        RequestBufferLease lease,
        AnthropicMessagesRequestFacts facts,
        string resolvedModel,
        CopilotRequestContext context) =>
        AnthropicMessagesRequestDecoder.Decode(lease, facts, resolvedModel, context);
}
