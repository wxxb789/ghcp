namespace Ghcp.Features.AnthropicMessagesProtocol;

/// <summary>
/// Which schema variant the Messages validator applies. `CountTokens` is the `/v1/messages/count_tokens`
/// schema: the Messages base with `max_tokens` optional and its own issue `param`
/// (`ingest/validation/anthropic-messages.ts:320-335`). Every other rule is identical.
/// </summary>
public enum AnthropicMessagesValidationMode
{
    Normal,
    CountTokens,
}
