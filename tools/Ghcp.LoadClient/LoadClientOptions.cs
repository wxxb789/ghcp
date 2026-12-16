namespace Ghcp.LoadClient;

public sealed record LoadClientOptions(
    string Target,
    Uri Url,
    string BodyPath,
    int Concurrency,
    int Requests,
    int WarmupRequests,
    string? Bearer,
    string? OutputPath)
{
    public override string ToString() => $"LoadClientOptions({Target},{Url},{Concurrency})";
}
