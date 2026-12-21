using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.OpenAiResponsesProtocol;

public sealed class OpenAiResponsesValidationResult
{
    private OpenAiResponsesValidationResult(OpenAiResponsesRequestFacts? facts, ProxyError? error)
    {
        Facts = facts;
        Error = error;
    }

    public OpenAiResponsesRequestFacts? Facts { get; }

    public ProxyError? Error { get; }

    public static OpenAiResponsesValidationResult Success(OpenAiResponsesRequestFacts facts) => new(facts, null);

    public static OpenAiResponsesValidationResult Failure(ProxyError error) => new(null, error);
}
