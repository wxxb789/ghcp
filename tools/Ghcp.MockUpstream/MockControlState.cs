namespace Ghcp.MockUpstream;

public sealed class MockControlState
{
    private readonly object _gate = new();
    private int? _errorStatus;

    public MockControlState(int? errorStatus)
    {
        SetErrorStatus(errorStatus);
    }

    public int? ErrorStatus
    {
        get
        {
            lock (_gate)
            {
                return _errorStatus;
            }
        }
    }

    public void SetErrorStatus(int? errorStatus)
    {
        lock (_gate)
        {
            _errorStatus = errorStatus;
        }
    }
}
