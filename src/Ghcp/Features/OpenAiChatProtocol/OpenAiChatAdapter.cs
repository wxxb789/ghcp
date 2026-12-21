using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.OpenAiChatProtocol;

public sealed class OpenAiChatAdapter : IInboundConversationAdapter
{
    public ClientProtocol Protocol => ClientProtocol.OpenAiChat;

    public OpenAiChatValidationResult Validate(ReadOnlyMemory<byte> body, string? contentType) =>
        OpenAiChatRequestValidator.Validate(body, contentType);
}
