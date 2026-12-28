namespace Ghcp.Kernel.Decisions;

/// <summary>The validated request envelope shared by the two decision inbound adapters.</summary>
public sealed class DecisionInboundRequest
{
    public DecisionInboundRequest(
        DecisionProtocol protocol,
        DecisionRequest? request,
        ReadOnlyMemory<byte> rawBody,
        string model,
        int modelValueStart,
        int modelValueLength,
        IReadOnlyList<string> questionKeys)
    {
        Protocol = protocol;
        Request = request;
        RawBody = rawBody;
        Model = model;
        ModelValueStart = modelValueStart;
        ModelValueLength = modelValueLength;
        QuestionKeys = questionKeys;
    }

    public DecisionProtocol Protocol { get; }

    public DecisionRequest? Request { get; }

    /// <summary>The validated request bytes without a UTF-8 BOM, borrowed from the request lease.</summary>
    public ReadOnlyMemory<byte> RawBody { get; }

    public string Model { get; }

    public int ModelValueStart { get; }

    public int ModelValueLength { get; }

    public IReadOnlyList<string> QuestionKeys { get; }
}
