namespace Ghcp.TestEgress;

/// <summary>One non-loopback activity that was observed after the session report was sealed.</summary>
public sealed record TestEgressSealViolation(string Test, string Address, bool Completed);

/// <summary>One report per test process, written before the session hook can fail the run.</summary>
public sealed record TestEgressReport(
    string Assembly,
    string Detector,
    string SelfCheck,
    bool Blind,
    int ConnectsTotal,
    int LoopbackConnects,
    int DnsLookups,
    int PendingConnects,
    IReadOnlyList<EgressViolation> Violations,
    IReadOnlyList<TestEgressSealViolation> SealViolations,
    IReadOnlyList<string> Printed
);
