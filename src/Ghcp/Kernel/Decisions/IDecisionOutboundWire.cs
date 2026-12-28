using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Kernel.Decisions;

/// <summary>Upstream wire entry point for one decision wire: request build, response decode and error normalization.</summary>
public interface IDecisionOutboundWire
{
    string WireName { get; }

    ReadOnlyMemory<byte> BuildRequest(DecisionRequest request, string resolvedModel, ReadOnlyMemory<byte> rawBody);

    DecisionResponse? DecodeResponse(
        DecisionRequest request,
        ReadOnlyMemory<byte> upstreamBody,
        out ReadOnlyMemory<byte> rawResponse);

    ProxyError NormalizeError(
        int status,
        string rawBody,
        string fallbackMessage,
        string? retryAfter,
        DecisionRequest request);
}
