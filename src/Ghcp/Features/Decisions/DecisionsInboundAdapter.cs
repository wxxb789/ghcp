using Ghcp.Kernel.Decisions;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.Decisions;

public sealed class DecisionsInboundAdapter : IDecisionInboundAdapter
{
    public DecisionProtocol Protocol => DecisionProtocol.OpenAiDecisions;

    public DecisionInboundRequest DecodeRequest(ReadOnlyMemory<byte> body, string? contentType)
    {
        JsonRewriteParseResult? parsed = DecisionsRequestValidator.ParseSyntax(body, contentType);
        DecisionRequest request = DecisionsRequestValidator.Validate(body, contentType, parsed);
        JsonRewriteNode root = parsed!.Root!;
        JsonRewriteNode modelNode = root.FindProperty("model")!;
        return new DecisionInboundRequest(
            Protocol,
            request,
            parsed.Source,
            request.Model,
            modelNode.Start,
            modelNode.End - modelNode.Start,
            request.Questions.Keys);
    }

    public ReadOnlyMemory<byte> EncodeResponse(DecisionInboundRequest request, ReadOnlyMemory<byte> responseBody)
    {
        ArgumentNullException.ThrowIfNull(request);
        return responseBody;
    }
}
