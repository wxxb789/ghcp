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
