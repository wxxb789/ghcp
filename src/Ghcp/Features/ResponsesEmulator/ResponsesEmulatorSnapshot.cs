namespace Ghcp.Features.ResponsesEmulator;

/// <summary>Entry counts after pruning expired records.</summary>
public sealed record ResponsesEmulatorSnapshot(
    int Responses,
    int Conversations,
    int ConversationHeads,
    int InputItems,
    int Deletions);
