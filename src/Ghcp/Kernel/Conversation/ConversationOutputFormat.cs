namespace Ghcp.Kernel.Conversation;

public abstract record ConversationOutputFormat
{
    private ConversationOutputFormat() { }

    public sealed record TextFormat : ConversationOutputFormat;

    public sealed record JsonObjectFormat : ConversationOutputFormat;

    public sealed record JsonSchemaFormat(
        ConversationJson Schema,
        ConversationText? Name = null,
        ConversationText? Description = null,
        bool? Strict = null) : ConversationOutputFormat;
}
