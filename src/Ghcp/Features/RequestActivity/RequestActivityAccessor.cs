namespace Ghcp.Features.RequestActivity;

/// <summary>Per-request activity binding (AsyncLocal, never global static request state).</summary>
public sealed class RequestActivityAccessor
{
    private readonly AsyncLocal<RequestActivityRecorder?> _current = new();

    public RequestActivityRecorder? Current => _current.Value;

    public IDisposable Bind(RequestActivityStore store, string requestId, string? callerRequestId, string? accountName)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(requestId);
        RequestActivityRecorder? previous = _current.Value;
        var recorder = new RequestActivityRecorder(store, requestId, callerRequestId, accountName);
        _current.Value = recorder;
        return new ActivityRecorderScope(_current, previous);
    }

    private sealed class ActivityRecorderScope(AsyncLocal<RequestActivityRecorder?> current, RequestActivityRecorder? previous) : IDisposable
    {
        public void Dispose() => current.Value = previous;
    }
}
