using System.Collections.Concurrent;

namespace Ghcp.MockUpstream;

public sealed class MockControlState
{
    private readonly object _gate = new();
    private readonly HashSet<string> _activeCopilotTokens = new(StringComparer.Ordinal);
    private readonly string[] _deviceScript;
    private readonly ConcurrentDictionary<string, int> _pathCounts = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(string Account, string Path), int> _accountPathCounts = new();
    private readonly Dictionary<string, Queue<MockScriptStep>> _scripts = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Account, string Path), Queue<MockScriptStep>> _accountScripts = new();
    private readonly ConcurrentDictionary<string, MockScriptGate> _scriptGates = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MockAccount> _accountsByName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MockAccount> _accountsByCopilotToken = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MockAccount> _accountsByGitHubToken = new(StringComparer.Ordinal);
    private int _devicePollIndex;
    private int _copilotTokenSequence;
    private int _errorStatusCode;
    private int _hasScripts;
    private volatile string[]? _activeCopilotTokensSnapshot;
    private int? _tokenStatus;
    private int? _userStatus;
    private int? _modelsStatus;
    private string? _modelsBody;
    private int? _usageStatus;
    private string? _usageBody;
    private int? _editorVersionStatus;

    public MockControlState(
        int? errorStatus,
        int? tokenStatus = null,
        int? userStatus = null,
        string? deviceScript = null,
        IReadOnlyList<MockAccount>? accounts = null)
    {
        SetErrorStatus(errorStatus);
        _tokenStatus = tokenStatus;
        _userStatus = userStatus;
        _deviceScript = string.IsNullOrWhiteSpace(deviceScript)
            ? ["token"]
            : deviceScript.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (accounts is not null)
        {
            foreach (MockAccount account in accounts)
            {
                _accountsByName[account.Name] = account;
                _accountsByCopilotToken[account.CopilotToken] = account;
                _accountsByGitHubToken[account.GitHubToken] = account;
                _activeCopilotTokens.Add(account.CopilotToken);
                if (account.Script is not null)
                {
                    foreach ((string path, MockScriptStep[] steps) in account.Script)
                    {
                        SetAccountScriptLocked(account.Name, path, steps);
                    }
                }
            }

            if (_accountsByName.Count > 0)
            {
                _activeCopilotTokensSnapshot = _activeCopilotTokens.ToArray();
            }
        }
    }

    public int? ErrorStatus
    {
        get
        {
            int status = Volatile.Read(ref _errorStatusCode);
            return status == 0 ? null : status;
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

    public int? ModelsStatus
    {
        get
        {
            lock (_gate)
            {
                return _modelsStatus;
            }
        }
    }

    public string? ModelsBody
    {
        get
        {
            lock (_gate)
            {
                return _modelsBody;
            }
        }
    }

    public int? UsageStatus
    {
        get
        {
            lock (_gate)
            {
                return _usageStatus;
            }
        }
    }

    public string? UsageBody
    {
        get
        {
            lock (_gate)
            {
                return _usageBody;
            }
        }
    }

    public int? EditorVersionStatus
    {
        get
        {
            lock (_gate)
            {
                return _editorVersionStatus;
            }
        }
    }

    public void SetErrorStatus(int? errorStatus)
    {
        Volatile.Write(ref _errorStatusCode, errorStatus ?? 0);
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

    public void SetModelsStatus(int? modelsStatus)
    {
        lock (_gate)
        {
            _modelsStatus = modelsStatus;
        }
    }

    public void SetModelsBody(string? modelsBody)
    {
        lock (_gate)
        {
            _modelsBody = modelsBody;
        }
    }

    public void SetUsageStatus(int? usageStatus)
    {
        lock (_gate)
        {
            _usageStatus = usageStatus;
        }
    }

    public void SetUsageBody(string? usageBody)
    {
        lock (_gate)
        {
            _usageBody = usageBody;
        }
    }

    public void SetEditorVersionStatus(int? status)
    {
        lock (_gate)
        {
            _editorVersionStatus = status;
        }
    }

    public void IncrementPath(string path) => _pathCounts.AddOrUpdate(path, 1, static (_, count) => count + 1);

    public int GetPathCount(string path) => _pathCounts.TryGetValue(path, out int count) ? count : 0;

    public bool HasAccounts => _accountsByName.Count > 0;

    public MockAccount? FindAccountByGitHubToken(string authorization)
    {
        foreach (MockAccount account in _accountsByGitHubToken.Values)
        {
            if (string.Equals(authorization, "token " + account.GitHubToken, StringComparison.Ordinal))
            {
                return account;
            }
        }

        return null;
    }

    public MockAccount? FindAccountByBearer(string? authorization)
    {
        if (authorization is null || !authorization.StartsWith("Bearer ", StringComparison.Ordinal))
        {
            return null;
        }

        return FindAccountByCopilotToken(authorization["Bearer ".Length..]);
    }

    public MockAccount? FindAccountByCopilotToken(string? token) =>
        token is not null && _accountsByCopilotToken.TryGetValue(token, out MockAccount? account) ? account : null;

    public void IncrementAccountPath(string accountName, string path) =>
        _accountPathCounts.AddOrUpdate((accountName, path), 1, static (_, count) => count + 1);

    public int GetAccountPathCount(string accountName, string path) =>
        _accountPathCounts.TryGetValue((accountName, path), out int count) ? count : 0;

    public void ResetPathCounts() => _pathCounts.Clear();

    internal void SetAccountScripts(IReadOnlyDictionary<string, IReadOnlyDictionary<string, MockScriptStep[]>> scripts)
    {
        lock (_gate)
        {
            foreach ((string accountName, IReadOnlyDictionary<string, MockScriptStep[]> paths) in scripts)
            {
                foreach ((string path, MockScriptStep[] steps) in paths)
                {
                    SetAccountScriptLocked(accountName, path, steps);
                }
            }
        }
    }

    internal MockScriptStep? TakeAccountScriptStep(string accountName, string path)
    {
        lock (_gate)
        {
            if (_accountScripts.TryGetValue((accountName, path), out Queue<MockScriptStep>? queue))
            {
                MockScriptStep step = queue.Dequeue();
                if (queue.Count == 0)
                {
                    _accountScripts.Remove((accountName, path));
                }

                return step;
            }

            return null;
        }
    }

    private void SetAccountScriptLocked(string accountName, string path, MockScriptStep[] steps)
    {
        if (steps.Length == 0)
        {
            _accountScripts.Remove((accountName, path));
        }
        else
        {
            _accountScripts[(accountName, path)] = new Queue<MockScriptStep>(steps);
        }
    }

    public void SetScript(string path, params MockScriptStep[] steps)
    {
        lock (_gate)
        {
            SetScriptLocked(path, steps);
        }
    }

    internal void SetScripts(IReadOnlyDictionary<string, MockScriptStep[]> scripts)
    {
        lock (_gate)
        {
            foreach ((string path, MockScriptStep[] steps) in scripts)
            {
                SetScriptLocked(path, steps);
            }
        }
    }

    private void SetScriptLocked(string path, MockScriptStep[] steps)
    {
        if (steps.Length == 0)
        {
            _scripts.Remove(path);
        }
        else
        {
            _scripts[path] = new Queue<MockScriptStep>(steps);
        }

        Volatile.Write(ref _hasScripts, _scripts.Count == 0 ? 0 : 1);
    }

    public MockScriptGate ScriptGate(string name) => _scriptGates.GetOrAdd(name, static _ => new MockScriptGate());

    /// <summary>Consumes a refused connection before an in-process request reaches the mock HTTP server.</summary>
    public bool TryRefuseScriptStep(string path)
    {
        if (Volatile.Read(ref _hasScripts) == 0)
        {
            return false;
        }

        lock (_gate)
        {
            if (!_scripts.TryGetValue(path, out Queue<MockScriptStep>? queue)
                || queue.Peek() is not { Refuse: true, Gate: null, AfterBodyGate: null })
            {
                return false;
            }

            TakeScriptStepLocked(path, queue);
            return true;
        }
    }

    internal MockScriptStep? TakeScriptStep(string path)
    {
        if (Volatile.Read(ref _hasScripts) == 0)
        {
            return null;
        }

        lock (_gate)
        {
            return _scripts.TryGetValue(path, out Queue<MockScriptStep>? queue)
                ? TakeScriptStepLocked(path, queue)
                : null;
        }
    }

    private MockScriptStep TakeScriptStepLocked(string path, Queue<MockScriptStep> steps)
    {
        MockScriptStep step = steps.Dequeue();
        if (steps.Count == 0)
        {
            _scripts.Remove(path);
            if (_scripts.Count == 0)
            {
                Volatile.Write(ref _hasScripts, 0);
            }
        }

        return step;
    }

    public string IssueCopilotToken()
    {
        lock (_gate)
        {
            _copilotTokenSequence++;
            string token = MockCredentials.FormatCopilotBearer(_copilotTokenSequence);
            _activeCopilotTokens.Add(token);
            _activeCopilotTokensSnapshot = _activeCopilotTokens.ToArray();
            return token;
        }
    }

    public void RevokeAllCopilotTokens()
    {
        lock (_gate)
        {
            _activeCopilotTokens.Clear();
            _activeCopilotTokensSnapshot = _copilotTokenSequence == 0 && !HasAccounts ? null : [];
        }
    }

    public string IssueAccountCopilotToken(MockAccount account)
    {
        lock (_gate)
        {
            _activeCopilotTokens.Add(account.CopilotToken);
            _activeCopilotTokensSnapshot = _activeCopilotTokens.ToArray();
            return account.CopilotToken;
        }
    }

    public bool IsCopilotTokenActive(string token)
    {
        string[]? active = _activeCopilotTokensSnapshot;
        if (active is null)
        {
            return string.Equals(token, MockCredentials.CopilotBearer, StringComparison.Ordinal);
        }

        return Array.IndexOf(active, token) >= 0;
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
