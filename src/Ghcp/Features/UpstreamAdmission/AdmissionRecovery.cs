using Ghcp.Features.UpstreamRecovery;

namespace Ghcp.Features.UpstreamAdmission;

/// <summary>All timestamps are in the queue's monotonic clock units.</summary>
public readonly record struct AdmissionRecovery(
    AdmissionRecoveryDecision Decision,
    CooldownScope? Scope,
    long? CooldownDeadline,
    long RecoveryDeadline,
    TimeSpan RemainingCooldown,
    long Timestamp);
