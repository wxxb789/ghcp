using Ghcp.Features.Messages;

namespace Ghcp.Features.ChatCompletions;

public sealed class ChatCompletionsHandler
{
    public static string Decode() => AnthropicMessagesRequestDecoder.Name;
}
