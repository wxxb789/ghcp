using Ghcp.Kernel.Wire;

namespace Ghcp.Kernel.Conversation;

public interface IInboundConversationAdapter
{
    ClientProtocol Protocol { get; }
}
