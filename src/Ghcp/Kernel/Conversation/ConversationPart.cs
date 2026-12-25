namespace Ghcp.Kernel.Conversation;

public abstract record ConversationPart
{
    private ConversationPart() { }

    public ConversationJson? CacheHint { get; init; }

    public sealed record TextPart(ConversationText Text) : ConversationPart
    {
        public ConversationJson? Citations { get; init; }
    }

    public sealed record ImagePart(
        ConversationText? Url,
        ConversationText? Base64,
        ConversationText? MediaType,
        ConversationText? Detail = null) : ConversationPart;

    public sealed record DocumentPart(
        ConversationText SourceType,
        ConversationText? Title = null,
        ConversationText? Text = null,
        ConversationText? Url = null,
        ConversationText? FileId = null,
        ConversationText? Data = null,
        ConversationText? MediaType = null) : ConversationPart;

    public sealed record SearchResultPart(
        ConversationText Source, ConversationText Title, ConversationText[] Content) : ConversationPart;

    public sealed record ToolCallPart(
        ConversationText CallId,
        ConversationText Name,
        ConversationJson ArgumentsJson,
        ConversationToolCallKind Kind = ConversationToolCallKind.Function) : ConversationPart;

    public sealed record ToolResultPart(
        ConversationText CallId,
        ConversationPart[] Parts,
        bool? IsError = null,
        ConversationJson? ContentJson = null) : ConversationPart;

    public sealed record ReasoningPart(ConversationText? SummaryText = null) : ConversationPart
    {
        public ConversationOpaqueCarrier? Carrier { get; init; }
    }

    public sealed record ToolAdditionPart(
        ConversationText Name, ConversationText? ServerName = null, ConversationJson? Definition = null) : ConversationPart;

    public sealed record ToolRemovalPart(ConversationText Name, ConversationText? ServerName = null) : ConversationPart;

    public sealed record ToolReferencePart(ConversationText Name) : ConversationPart;
}
