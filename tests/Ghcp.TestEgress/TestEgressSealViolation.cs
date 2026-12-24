namespace Ghcp.TestEgress;

/// <summary>One non-loopback activity that was observed after the session report was sealed.</summary>
public sealed record TestEgressSealViolation(string Test, string Address, bool Completed);
