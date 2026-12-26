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
        ConversationToolCallKind Kind = ConversationToolCallKind.Function) : ConversationPart
    {
        /// <summary>The original Responses namespace when the call came from a namespaced tool.</summary>
        public ConversationText? Namespace { get; init; }

        /// <summary>The exact source argument string when the wire carried one (Responses/Chat); wins over re-serialization.</summary>
        public ConversationText? ArgumentsText { get; init; }
    }

    public sealed record ToolResultPart(
        ConversationText CallId,
        ConversationPart[] Parts,
        bool? IsError = null,
        ConversationJson? ContentJson = null) : ConversationPart
    {
        /// <summary>
        /// The result content when the client sent it as one JSON string rather than content
        /// blocks: a wire that forwards the string itself needs the distinction (Responses
        /// `function_call_output.output` is a string there and an array of blocks otherwise).
        /// </summary>
        public ConversationText? ContentText { get; init; }
    }

    public sealed record ReasoningPart(ConversationText? SummaryText = null) : ConversationPart
    {
        public ConversationOpaqueCarrier? Carrier { get; init; }
    }

    public sealed record ToolAdditionPart(
        ConversationText Name, ConversationText? ServerName = null, ConversationJson? Definition = null) : ConversationPart;

    public sealed record ToolRemovalPart(ConversationText Name, ConversationText? ServerName = null) : ConversationPart;

    public sealed record ToolReferencePart(ConversationText Name) : ConversationPart;

    /// <summary>A Responses refusal content part. Only the bridge Chat decode entry produces it.</summary>
    public sealed record RefusalPart(ConversationText Text) : ConversationPart;
}
