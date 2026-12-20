using Ghcp.Kernel.Wire;

namespace Ghcp.Kernel.Conversation;

public readonly record struct ConversationExtension(ClientProtocol OriginProtocol, string Path, ConversationJson Raw);
