using Ghcp.Features.UpstreamRecovery;

namespace Ghcp.Features.UpstreamAdmission;

public readonly record struct AdmissionEvent(
    AdmissionEventKind Kind,
    long GrantSequence,
    long RequestSequence,
    string? EffectiveModel,
    int Active,
    int Pending,
    CooldownScope? Scope,
    long Timestamp);
