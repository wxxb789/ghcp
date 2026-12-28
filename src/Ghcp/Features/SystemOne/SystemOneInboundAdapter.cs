using Ghcp.Kernel.Decisions;

namespace Ghcp.Features.SystemOne;

public sealed class SystemOneInboundAdapter : IDecisionInboundAdapter
{
    public DecisionProtocol Protocol => DecisionProtocol.SystemOne;

    public DecisionInboundRequest DecodeRequest(ReadOnlyMemory<byte> body, string? contentType)
    {
        SystemOneRequestValidator.ValidatedRequest validated = SystemOneRequestValidator.Validate(body, contentType);
        return new DecisionInboundRequest(
            Protocol,
            null,
            validated.RawBody,
            validated.Model,
            validated.ModelValueStart,
            validated.ModelValueLength,
            validated.QuestionKeys);
    }

    public ReadOnlyMemory<byte> EncodeResponse(DecisionInboundRequest request, ReadOnlyMemory<byte> responseBody)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SystemOneResponseValidator.Validate(responseBody, request.QuestionKeys);
    }
}
