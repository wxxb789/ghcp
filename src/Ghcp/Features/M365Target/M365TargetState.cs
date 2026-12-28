using Ghcp.Features.ModelCatalog;

namespace Ghcp.Features.M365Target;

/// <summary>Per-target availability and the loaded model snapshot; never holds a token.</summary>
public sealed class M365TargetState
{
    private const int CauseLimit = 400;
    private readonly object _sync = new();
    private bool _ready = true;
    private string? _cause;
    private IReadOnlyList<CopilotModel>? _models;
    private string? _username;
    private string? _tenant;
    private DateTimeOffset? _tokenExpiresAt;
    private string? _servingBackend;

    public bool IsReady
    {
        get
        {
            lock (_sync)
            {
                return _ready;
            }
        }
    }

    public string? Cause
    {
        get
        {
            lock (_sync)
            {
                return _cause;
            }
        }
    }

    public IReadOnlyList<CopilotModel>? Models
    {
        get
        {
            lock (_sync)
            {
                return _models;
            }
        }
    }

    public string? Username
    {
        get
        {
            lock (_sync)
            {
                return _username;
            }
        }
    }

    public string? Tenant
    {
        get
        {
            lock (_sync)
            {
                return _tenant;
            }
        }
    }

    public DateTimeOffset? TokenExpiresAt
    {
        get
        {
            lock (_sync)
            {
                return _tokenExpiresAt;
            }
        }
    }

    public string? ServingBackend
    {
        get
        {
            lock (_sync)
            {
                return _servingBackend;
            }
        }
    }

    public IReadOnlyList<string> ModelIds
    {
        get
        {
            lock (_sync)
            {
                if (_models is null)
                {
                    return [];
                }

                var ids = new List<string>(_models.Count);
                foreach (CopilotModel model in _models)
                {
                    ids.Add(model.Id.ValueKind == System.Text.Json.JsonValueKind.String
                        ? model.Id.GetString() ?? string.Empty
                        : string.Empty);
                }

                return ids;
            }
        }
    }

    public void RecordIdentity(
        string? username,
        string? tenant,
        DateTimeOffset? tokenExpiresAt,
        string? servingBackend)
    {
        lock (_sync)
        {
            if (username is not null)
            {
                _username = username;
            }

            if (tenant is not null)
            {
                _tenant = tenant;
            }

            if (tokenExpiresAt is not null)
            {
                _tokenExpiresAt = tokenExpiresAt;
            }

            if (servingBackend is not null)
            {
                _servingBackend = servingBackend;
            }
        }
    }

    public void RecordModels(IReadOnlyList<CopilotModel>? models)
    {
        if (models is null)
        {
            return;
        }

        lock (_sync)
        {
            _models = models;
        }
    }

    public void MarkReady(IReadOnlyList<CopilotModel>? models = null)
    {
        lock (_sync)
        {
            _ready = true;
            _cause = null;
            if (models is not null)
            {
                _models = models;
            }
        }
    }

    public void MarkUnavailable(string cause)
    {
        ArgumentNullException.ThrowIfNull(cause);
        string bounded = cause.Length > CauseLimit ? cause[..CauseLimit] : cause;
        lock (_sync)
        {
            _ready = false;
            _cause = bounded;
        }
    }
}
