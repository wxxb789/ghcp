namespace Ghcp.Features.UpstreamAdmission;

/// <summary>OnRecovery runs under the queue lock. It records a wait or returns the failure to propagate;
/// it must not block, throw, or re-enter the queue.</summary>
public readonly record struct AdmissionRequest(
    string? EffectiveModel = null,
    TimeSpan? RecoveryBudget = null,
    long? RecoveryDeadline = null,
    bool FallbackAttempt = false,
    bool OfferLocalModelCooldown = false,
    Func<AdmissionRecovery, Exception?>? OnRecovery = null);
