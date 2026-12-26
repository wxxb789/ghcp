namespace Ghcp.Kernel.Conversation;

public sealed record ConversationRequest(string RequestedModel, string ResolvedModel)
{
    public ConversationPart[] Instructions { get; init; } = [];

    public ConversationTurn[] Turns { get; init; } = [];

    public ConversationToolDeclaration[]? Tools { get; init; }

    public ConversationToolChoice? ToolChoice { get; init; }

    public bool? ParallelToolCalls { get; init; }

    public ConversationGeneration Generation { get; init; } = new();

    public ConversationReasoning Reasoning { get; init; } = new();

    public ConversationOutputFormat? OutputFormat { get; init; }

    public ConversationStreaming Streaming { get; init; }

    public ConversationMetadata Metadata { get; init; } = new();

    public ConversationClientContext ClientContext { get; init; } = new();

    public ConversationExtensions Extensions { get; init; } = new();
}
