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
    double WarmupSeconds = 0,
    // A response that never ends would hold its phase open forever: the closed loop only re-checks
    // the window deadline between requests, so one hung stream keeps a duration window alive until
    // the process is killed (`bench profile` c=32 on S6 hung >20 min in the Goal 0023 pass). The
    // bound is a safety net, not a measurement change; a firing timeout is counted as an error.
    double RequestTimeoutSeconds = 60)
{
    public override string ToString() => $"LoadClientOptions({Target},{Url},{Concurrency})";
}
