namespace Ghcp.Features.UpstreamAdmission;

public enum AdmissionEventKind
{
    Queued,
    Granted,
    Rejected,
    Cooldown,
    Woke,
}
