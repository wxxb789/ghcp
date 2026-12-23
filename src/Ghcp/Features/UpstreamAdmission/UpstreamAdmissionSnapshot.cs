namespace Ghcp.Features.UpstreamAdmission;

public readonly record struct UpstreamAdmissionSnapshot(
    int Active,
    long Concurrency,
    int Pending,
    int MaxPending,
    bool AccountCooldown,
    int ModelCooldowns);
