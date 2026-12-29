namespace Ghcp.LoadClient;

public sealed record LoadClientOptions(
    string Target,
    Uri Url,
    string BodyPath,
    int Concurrency,
    int Requests,
    int WarmupRequests,
    string? Bearer,
    double DurationSeconds = 0,
    double WarmupSeconds = 0)
{
    public override string ToString() => $"LoadClientOptions({Target},{Url},{Concurrency})";
}
