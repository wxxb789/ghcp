namespace Ghcp.MockUpstream;

public sealed record MockScriptStep(
    int Status = StatusCodes.Status200OK,
    IReadOnlyDictionary<string, string>? Headers = null,
    string? Body = null,
    string? Gate = null,
    string? AfterBodyGate = null,
    bool Refuse = false);
