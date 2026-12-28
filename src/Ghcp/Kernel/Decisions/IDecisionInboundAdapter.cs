namespace Ghcp.Kernel.Decisions;

/// <summary>Client-protocol entry point for one decision protocol: strict request decode and public response encode.</summary>
public interface IDecisionInboundAdapter
{
    DecisionProtocol Protocol { get; }

    DecisionInboundRequest DecodeRequest(ReadOnlyMemory<byte> body, string? contentType);

    ReadOnlyMemory<byte> EncodeResponse(DecisionInboundRequest request, ReadOnlyMemory<byte> responseBody);
}
