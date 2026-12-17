namespace Ghcp.MockUpstream;

/// <summary>Holds /models after the request is recorded until the control endpoint releases it.</summary>
public sealed class MockModelsGate
{
    private readonly object _gate = new();
    private TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile bool _held;

    public bool Held => _held;

    public Task Released
    {
        get
        {
            lock (_gate)
            {
                return _released.Task;
            }
        }
    }

    public void Hold()
    {
        lock (_gate)
        {
            if (!_held)
            {
                _released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            _held = true;
        }
    }

    public void Release()
    {
        lock (_gate)
        {
            _held = false;
            _released.TrySetResult();
        }
    }
}
