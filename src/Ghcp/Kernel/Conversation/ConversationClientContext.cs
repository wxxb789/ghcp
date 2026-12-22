namespace Ghcp.Kernel.Conversation;

public sealed record ConversationClientContext
{
    public string? ClientSessionId { get; init; }

    public string? InteractionType { get; init; }

    public string? InteractionId { get; init; }

    public string? AgentTaskId { get; init; }

    public string? ParentAgentTaskId { get; init; }

    public string? ClientMachineId { get; init; }

    public string? Initiator { get; init; }

    public bool IsSubagent { get; init; }
}
