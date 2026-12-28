using Ghcp.Kernel.Decisions;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.CopilotSystemOneWire;

public sealed class CopilotSystemOneAdapter : IDecisionOutboundWire
{
    public const string WirePath = "/v1/systemone";

    public string WireName => WirePath;

    public ReadOnlyMemory<byte> BuildRequest(
        DecisionRequest request,
        string resolvedModel,
        ReadOnlyMemory<byte> rawBody)
    {
        _ = rawBody;
        DecisionRequestPolicy.AssertSupported(request);
        return DecisionRequestMap.Build(request, resolvedModel).UpstreamRequest;
    }

    public DecisionResponse? DecodeResponse(
        DecisionRequest request,
        ReadOnlyMemory<byte> upstreamBody,
        out ReadOnlyMemory<byte> rawResponse)
    {
        rawResponse = default;
        DecisionRequestMap.TranslationResult translation = DecisionRequestMap.Build(request, request.Model);
        return DecisionResponseMap.Translate(translation, upstreamBody);
    }

    public ProxyError NormalizeError(
        int status,
        string rawBody,
        string fallbackMessage,
        string? retryAfter,
        DecisionRequest request)
    {
        DecisionRequestMap.TranslationResult translation = DecisionRequestMap.Build(request, request.Model);
        return DecisionErrorNormalizer.NormalizeDecisions(
            status, rawBody, fallbackMessage, retryAfter, translation.Questions);
    }
}
