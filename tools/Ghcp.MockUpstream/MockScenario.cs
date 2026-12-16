namespace Ghcp.MockUpstream;

public sealed record MockScenario(string Id, byte[] Request, byte[] Response, bool Stream);
