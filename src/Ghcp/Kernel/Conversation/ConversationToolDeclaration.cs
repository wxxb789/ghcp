using Ghcp.Kernel.Wire;

namespace Ghcp.Kernel.Conversation;

public abstract record ConversationToolDeclaration
{
    private ConversationToolDeclaration() { }

    public sealed record FunctionTool(
        ConversationText Name,
        ConversationText? Description,
        ConversationJson ParametersSchema,
        bool? Strict = null) : ConversationToolDeclaration;

    public sealed record BuiltinTool(
        ConversationText WireTag, ConversationJson Raw, ClientProtocol OriginProtocol) : ConversationToolDeclaration;
}
