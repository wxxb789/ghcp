namespace Ghcp.Features.UpstreamAdmission;

public sealed class AdmissionLease : IDisposable
{
    private UpstreamAdmissionQueue? _queue;

    internal AdmissionLease(UpstreamAdmissionQueue queue, TimeSpan waitDuration)
    {
        _queue = queue;
        WaitDuration = waitDuration;
    }

    public TimeSpan WaitDuration { get; }

    public void Release() => Interlocked.Exchange(ref _queue, null)?.Release();

    public void Dispose() => Release();
}
