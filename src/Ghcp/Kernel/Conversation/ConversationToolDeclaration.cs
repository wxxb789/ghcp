using Ghcp.Kernel.Wire;

namespace Ghcp.Kernel.Conversation;

public abstract record ConversationToolDeclaration
{
    private ConversationToolDeclaration() { }

    public sealed record FunctionTool(
        ConversationText Name,
        ConversationText? Description,
        ConversationJson ParametersSchema,
        bool? Strict = null) : ConversationToolDeclaration
    {
        /// <summary>
        /// True only when a Chat/Responses inbound decoder carried the caller's strict flag verbatim.
        /// The 0007a Anthropic decoder leaves it false so its strict handling stays lossy-counted.
        /// </summary>
        public bool StrictCarried { get; init; }
    }

    public sealed record BuiltinTool(
        ConversationText WireTag, ConversationJson Raw, ClientProtocol OriginProtocol) : ConversationToolDeclaration;
}
