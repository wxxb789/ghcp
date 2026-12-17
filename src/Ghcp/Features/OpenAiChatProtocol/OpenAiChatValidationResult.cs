using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.OpenAiChatProtocol;

public sealed class OpenAiChatValidationResult
{
    private OpenAiChatValidationResult(OpenAiChatRequestFacts? facts, ProxyError? error)
    {
        Facts = facts;
        Error = error;
    }

    public OpenAiChatRequestFacts? Facts { get; }

    public ProxyError? Error { get; }

    public static OpenAiChatValidationResult Success(OpenAiChatRequestFacts facts) => new(facts, null);

    public static OpenAiChatValidationResult Failure(ProxyError error) => new(null, error);
}
