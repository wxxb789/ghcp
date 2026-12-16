namespace Ghcp.MockUpstream;

/// <summary>
/// Holds an SSE response after its first frame until a test releases it, which proves the proxy forwards
/// frames instead of buffering the whole upstream body.
/// </summary>
public sealed class MockStreamGate
{
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Released => _released.Task;

    public void Release() => _released.TrySetResult();
}
