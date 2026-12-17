namespace Ghcp.TestEgress;

/// <summary>
/// One non-loopback attempt made by a test process. <see cref="Test"/> is the TUnit display name captured
/// when the activity started, or <see cref="TestEgressDetector.NoTestContext"/>.
/// </summary>
public sealed record EgressViolation(
    string Test,
    EgressKind Kind,
    string? Transport,
    string? Address,
    int Port,
    string? Name,
    string? Error,
    double ElapsedMs
)
{
    /// <summary>
    /// The line the hooks report, and the only thing that can fail a canary test:
    /// <c>EGRESS Namespace.Class.Method(args) -> tcp 192.0.2.1:9</c>.
    /// </summary>
    public string Describe()
    {
        var target = Kind switch
        {
            EgressKind.Pending => "pending unknown, never completed",
            EgressKind.Dns => "dns " + (Name ?? "unknown"),
            _ => (Transport ?? "unknown") + " " + (Address ?? "unknown") + ":" + Port,
        };

        return Error is null
            ? "EGRESS " + Test + " -> " + target
            : "EGRESS " + Test + " -> " + target + " (" + Error + ")";
    }
}
