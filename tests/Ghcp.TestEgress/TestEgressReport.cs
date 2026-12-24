namespace Ghcp.TestEgress;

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
