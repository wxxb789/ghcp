namespace Ghcp.Kernel.Conversation;

public sealed record ConversationGeneration
{
    public double? MaxOutputTokens { get; init; }

    public double? Temperature { get; init; }

    public double? TopP { get; init; }

    public double? TopK { get; init; }

    public ConversationText[]? StopSequences { get; init; }
}
