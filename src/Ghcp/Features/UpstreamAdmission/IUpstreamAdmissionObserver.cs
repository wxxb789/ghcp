namespace Ghcp.Features.UpstreamAdmission;

public interface IUpstreamAdmissionObserver
{
    // Called under the queue lock. Observers must not block, throw, or re-enter the queue.
    void OnEvent(AdmissionEvent admissionEvent);
}
