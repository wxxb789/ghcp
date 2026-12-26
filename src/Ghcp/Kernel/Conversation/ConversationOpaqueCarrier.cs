namespace Ghcp.Kernel.Conversation;

/// <summary>
/// The replay state of one reasoning block: its Messages `signature` text, the Responses
/// item kind it round-trips to, and the decoded halves the outbound item carries.
/// </summary>
public sealed record ConversationOpaqueCarrier(
    ConversationText Signature,
    ConversationCarrierKind Kind,
    ConversationText? EncryptedContent = null,
    ConversationText? ItemId = null);
