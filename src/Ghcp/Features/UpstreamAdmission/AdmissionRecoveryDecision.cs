namespace Ghcp.Features.UpstreamAdmission;

public enum AdmissionRecoveryDecision
{
    Wait,
    CooldownBeyondBudget,
    DeadlineExpired,
    OfferModelCooldown,
    FallbackCooldown,
}
