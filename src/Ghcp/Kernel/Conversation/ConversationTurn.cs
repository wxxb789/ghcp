namespace Ghcp.Kernel.Conversation;

public sealed record ConversationTurn(ConversationRole Role, ConversationPart[] Parts)
{
    /// <summary>
    /// True when the client sent this message's content as one JSON string rather than an array of
    /// blocks. A wire that forwards the string itself needs the distinction: Responses writes
    /// `content` as a string there and as an array of content items otherwise.
    /// </summary>
    public bool ContentIsString { get; init; }
}
