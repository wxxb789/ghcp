using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.AnthropicMessagesProtocol;

public sealed class AnthropicMessagesValidationResult
{
    private AnthropicMessagesValidationResult(AnthropicMessagesRequestFacts? facts, ProxyError? error)
    {
        Facts = facts;
        Error = error;
    }

    public AnthropicMessagesRequestFacts? Facts { get; }

    public ProxyError? Error { get; }

    public static AnthropicMessagesValidationResult Success(AnthropicMessagesRequestFacts facts) => new(facts, null);

    public static AnthropicMessagesValidationResult Failure(ProxyError error) => new(null, error);
}
