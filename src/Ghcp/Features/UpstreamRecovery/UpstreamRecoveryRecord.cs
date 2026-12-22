namespace Ghcp.Features.UpstreamRecovery;

public sealed class UpstreamRecoveryRecord
{
    private readonly List<string>? _effects;
    private Guid? _requestId;
    private bool _deadlineExhausted;

    internal UpstreamRecoveryRecord(string? sourceModel, int retryLimit, List<string>? effects)
    {
        SourceModel = sourceModel;
        RetryLimit = retryLimit;
        _effects = effects;
    }

    public int RetryCount { get; internal set; }

    public int RetryLimit { get; set; }

    public long? StartedAt { get; private set; }

    public long? Deadline { get; private set; }

    public (CooldownScope Scope, long Deadline, string? Model)? Cooldown { get; private set; }

    public (int Status, string? RetryAfter)? PublicError { get; internal set; }

    public string? SourceModel { get; internal set; }

    public bool FallbackFetchStarted { get; internal set; }

    public Guid RequestId => _requestId ??= Guid.NewGuid();

    internal void Start(long timestamp, long deadline)
    {
        if (StartedAt is null)
        {
            StartedAt = timestamp;
            Deadline = deadline;
        }
    }

    internal void SetCooldown(CooldownScope scope, long deadline, string? model)
    {
        if (Cooldown is null || deadline >= Cooldown.Value.Deadline)
        {
            Cooldown = (scope, deadline, model);
        }
    }

    internal void AddEffect(string effect) => _effects?.Add(effect);

    internal void RecordDeadlineExhausted()
    {
        if (!_deadlineExhausted)
        {
            _deadlineExhausted = true;
            AddEffect("recovery.budget_exhausted");
        }
    }
}
