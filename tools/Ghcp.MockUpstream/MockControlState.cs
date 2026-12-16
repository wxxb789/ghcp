namespace Ghcp.MockUpstream;

public sealed class MockControlState
{
    private readonly object _gate = new();
    private readonly HashSet<string> _activeCopilotTokens = new(StringComparer.Ordinal);
    private readonly string[] _deviceScript;
    private int _devicePollIndex;
    private int _copilotTokenSequence;
    private int? _errorStatus;
    private int? _tokenStatus;
    private int? _userStatus;
    private int _tokenExchangeCount;
    private int _chatRequestCount;

    public MockControlState(
        int? errorStatus,
        int? tokenStatus = null,
        int? userStatus = null,
        string? deviceScript = null)
    {
        SetErrorStatus(errorStatus);
        _tokenStatus = tokenStatus;
        _userStatus = userStatus;
        _deviceScript = string.IsNullOrWhiteSpace(deviceScript)
            ? ["token"]
            : deviceScript.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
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

    public int? TokenStatus
    {
        get
        {
            lock (_gate)
            {
                return _tokenStatus;
            }
        }
    }

    public int? UserStatus
    {
        get
        {
            lock (_gate)
            {
                return _userStatus;
            }
        }
    }

    public int TokenExchangeCount
    {
        get
        {
            lock (_gate)
            {
                return _tokenExchangeCount;
            }
        }
    }

    public int ChatRequestCount
    {
        get
        {
            lock (_gate)
            {
                return _chatRequestCount;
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

    public void SetTokenStatus(int? tokenStatus)
    {
        lock (_gate)
        {
            _tokenStatus = tokenStatus;
        }
    }

    public void SetUserStatus(int? userStatus)
    {
        lock (_gate)
        {
            _userStatus = userStatus;
        }
    }

    public void RecordTokenExchange()
    {
        lock (_gate)
        {
            _tokenExchangeCount++;
        }
    }

    public void RecordChatRequest()
    {
        lock (_gate)
        {
            _chatRequestCount++;
        }
    }

    public string IssueCopilotToken()
    {
        lock (_gate)
        {
            _copilotTokenSequence++;
            string token = MockCredentials.FormatCopilotBearer(_copilotTokenSequence);
            _activeCopilotTokens.Add(token);
            return token;
        }
    }

    public void RevokeAllCopilotTokens()
    {
        lock (_gate)
        {
            _activeCopilotTokens.Clear();
        }
    }

    public bool IsCopilotTokenActive(string token)
    {
        lock (_gate)
        {
            if (_copilotTokenSequence == 0)
            {
                return string.Equals(token, MockCredentials.CopilotBearer, StringComparison.Ordinal);
            }

            return _activeCopilotTokens.Contains(token);
        }
    }

    public string NextDeviceScriptStep()
    {
        lock (_gate)
        {
            if (_deviceScript.Length == 0)
            {
                return "token";
            }

            int index = Math.Min(_devicePollIndex, _deviceScript.Length - 1);
            _devicePollIndex++;
            return _deviceScript[index];
        }
    }
}
