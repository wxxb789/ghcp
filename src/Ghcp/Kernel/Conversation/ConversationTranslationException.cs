namespace Ghcp.Kernel.Conversation;

/// <summary>Raised by an outbound wire when the IR carries a feature that wire cannot express.</summary>
public sealed class ConversationTranslationException(
    ConversationUnsupportedFeature feature,
    string? detail = null)
    : Exception(detail is null ? $"{feature} is not supported on this wire." : $"{feature} is not supported on this wire: {detail}")
{
    public ConversationUnsupportedFeature Feature { get; } = feature;

    public string? Detail { get; } = detail;
}
