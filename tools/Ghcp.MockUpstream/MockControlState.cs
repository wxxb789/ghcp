namespace Ghcp.MockUpstream;

public sealed class MockControlState
{
    private int _errorStatus;
    private bool _hasErrorStatus;

    public MockControlState(int? errorStatus)
    {
        SetErrorStatus(errorStatus);
    }

    public int? ErrorStatus
    {
        get
        {
            lock (this)
            {
                return _hasErrorStatus ? _errorStatus : null;
            }
        }
    }

    public void SetErrorStatus(int? errorStatus)
    {
        lock (this)
        {
            _hasErrorStatus = errorStatus.HasValue;
            _errorStatus = errorStatus ?? 0;
        }
    }
}
