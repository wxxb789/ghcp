namespace Ghcp.Features.ChatCompletions;

public sealed class ChatCompletionsHandler
{
    // Resolves through the enclosing Ghcp.Features namespace; no `Ghcp.Features.` text appears here.
    public static string Decode() => Messages.AnthropicMessagesRequestDecoder.Name;
}
