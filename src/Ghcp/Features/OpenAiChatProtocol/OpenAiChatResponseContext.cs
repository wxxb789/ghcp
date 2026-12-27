namespace Ghcp.Features.OpenAiChatProtocol;

/// <summary>Everything the Chat client response/stream encoders need from the original request.</summary>
public sealed record OpenAiChatResponseContext(bool IncludeUsage);
