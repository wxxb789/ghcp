using Ghcp.Kernel.Wire;

namespace Ghcp.Kernel.Conversation;

public interface IOutboundConversationWire
{
    UpstreamWire Wire { get; }

    string Path { get; }
}
