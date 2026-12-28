using Ghcp.Kernel.Decisions;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.CopilotDecisionsWire;

public sealed class CopilotDecisionsAdapter : IDecisionOutboundWire
{
    public const string WirePath = "/v1/decisions";

    public string WireName => WirePath;

    public ReadOnlyMemory<byte> BuildRequest(
        DecisionRequest request,
        string resolvedModel,
        ReadOnlyMemory<byte> rawBody)
    {
        NativeDecisionPlaceholders.Plan plan = NativeDecisionPlaceholders.Build(request);
        return NativeDecisionRequestBuilder.Build(rawBody, request, resolvedModel, plan);
    }

    public DecisionResponse? DecodeResponse(
        DecisionRequest request,
        ReadOnlyMemory<byte> upstreamBody,
        out ReadOnlyMemory<byte> rawResponse)
    {
        JsonRewriteParseResult parsed = JsonRewriteParser.Parse(upstreamBody, rejectDuplicateKeys: false);
        if (!parsed.Success)
        {
            rawResponse = default;
            throw NativeDecisionResponseValidator.Failure(NativeDecisionResponseValidator.InvalidJsonMessage);
        }

        JsonRewriteNode answers = NativeDecisionResponseValidator.Validate(parsed.Root!, request.Questions.Count);
        NativeDecisionPlaceholders.Plan plan = NativeDecisionPlaceholders.Build(request);
        rawResponse = NativeDecisionPlaceholders.Restore(parsed, answers, plan);
        return null;
    }

    public ProxyError NormalizeError(
        int status,
        string rawBody,
        string fallbackMessage,
        string? retryAfter,
        DecisionRequest request)
    {
        _ = request;
        return new ProxyError(
            ProxyErrorKind.UpstreamError,
            status,
            fallbackMessage,
            RetryAfter: retryAfter,
            UpstreamBody: System.Text.Encoding.UTF8.GetBytes(rawBody));
    }
}
