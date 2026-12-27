using Ghcp.Kernel.Conversation;

namespace Ghcp.Features.OpenAiChatProtocol;

/// <summary>The decoded Chat client request and the effects the decoder counted.</summary>
public sealed record OpenAiChatDecoded(ConversationRequest Request, IReadOnlyList<string> Effects);
