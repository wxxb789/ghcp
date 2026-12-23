using Ghcp.Features.UpstreamRecovery;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.UpstreamAdmission;

public sealed class UpstreamAdmissionQueue : IDisposable
{
    private static readonly TimeSpan DefaultRecoveryBudget = TimeSpan.FromSeconds(60);

    private readonly Lock _gate = new();
    private readonly TimeProvider _timeProvider;
    private readonly long _timestampFrequency;
    private readonly long _concurrency;
    private readonly int _maxQueueDepth;
    private readonly IUpstreamAdmissionObserver? _observer;
    private readonly LinkedList<AdmissionWaiter> _waiters = new();
    private Dictionary<string, long>? _modelCooldowns;
    private long? _accountCooldown;
    private int _active;
    private ITimer? _timer;
    private long? _wakeAt;
    private long _requestSequence;
    private long _grantSequence;
    private bool _disposed;

    public UpstreamAdmissionQueue(
        TimeProvider? timeProvider = null,
        long concurrency = 10,
        int maxQueueDepth = 1000,
        IUpstreamAdmissionObserver? observer = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _timestampFrequency = _timeProvider.TimestampFrequency;
        _concurrency = Math.Max(1, concurrency);
        _maxQueueDepth = Math.Max(1, maxQueueDepth);
        _observer = observer;
    }

    public ValueTask<AdmissionLease> AcquireAsync(AdmissionRequest request, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            if (request.RecoveryDeadline is null && TryGrantImmediateLocked())
            {
                return ValueTask.FromResult(new AdmissionLease(this, TimeSpan.Zero));
            }

            long sequence = _observer is null ? 0 : ++_requestSequence;
            long now = _timeProvider.GetTimestamp();
            CooldownWindow? cooldown = ActiveCooldown(request.EffectiveModel, now);
            long? deadline = request.RecoveryDeadline;
            if (cooldown is { } blocked)
            {
                deadline ??= TimestampAfter(now, request.RecoveryBudget ?? DefaultRecoveryBudget);
                AdmissionRecoveryDecision decision = (request.FallbackAttempt, request.OfferLocalModelCooldown, blocked.Scope) switch
                {
                    (true, _, _) => AdmissionRecoveryDecision.FallbackCooldown,
                    (_, true, CooldownScope.Model) => AdmissionRecoveryDecision.OfferModelCooldown,
                    _ when blocked.Deadline > deadline => AdmissionRecoveryDecision.CooldownBeyondBudget,
                    _ => AdmissionRecoveryDecision.Wait,
                };
                AdmissionRecovery recovery = Recovery(decision, blocked, deadline.Value, now);
                if (decision != AdmissionRecoveryDecision.Wait)
                {
                    Observe(AdmissionEventKind.Rejected, now, sequence, request.EffectiveModel, blocked.Scope);
                    throw RecoveryError(request, recovery);
                }

                _ = request.OnRecovery?.Invoke(recovery);
            }

            if (deadline is long cutoff && now >= cutoff)
            {
                Observe(AdmissionEventKind.Rejected, now, sequence, request.EffectiveModel, cooldown?.Scope);
                throw RecoveryError(request, Recovery(AdmissionRecoveryDecision.DeadlineExpired, cooldown, cutoff, now));
            }

            if ((_active < _concurrency && (cooldown is null || _wakeAt <= now)) || _waiters.Count >= _maxQueueDepth)
            {
                Drain(now);
            }

            if (cooldown is null && _active < _concurrency)
            {
                return ValueTask.FromResult(Grant(now, sequence, request.EffectiveModel, TimeSpan.Zero));
            }

            if (_waiters.Count >= _maxQueueDepth)
            {
                Observe(AdmissionEventKind.Rejected, now, sequence, request.EffectiveModel);
                throw new ProxyErrorException(new ProxyError(ProxyErrorKind.QueueFull, 503, "Upstream queue full"));
            }

            var waiter = new AdmissionWaiter(this, request, sequence, now, deadline, cooldown, cancellationToken);
            waiter.Node = _waiters.AddLast(waiter);
            Observe(AdmissionEventKind.Queued, now, sequence, request.EffectiveModel);
            if (cancellationToken.CanBeCanceled)
            {
                waiter.Registration = cancellationToken.UnsafeRegister(static state =>
                {
                    var pending = (AdmissionWaiter)state!;
                    pending.Queue.Cancel(pending);
                }, waiter);
                if (waiter.Node is null)
                {
                    // UnsafeRegister ran the cancellation inline, before Registration was assigned.
                    waiter.Registration.Unregister();
                }
            }

            if (waiter.Node is not null)
            {
                waiter.WakeAt = Earliest(cooldown?.Deadline, deadline);
                SetWake(Earliest(_wakeAt, waiter.WakeAt));
            }

            return new ValueTask<AdmissionLease>(waiter.Completion.Task);
        }
    }

    /// <summary>Grants a slot without constructing a recovery callback when the queue is uncontended.</summary>
    internal AdmissionLease? TryAcquireImmediate(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            return TryGrantImmediateLocked() ? new AdmissionLease(this, TimeSpan.Zero) : null;
        }
    }

    private bool TryGrantImmediateLocked()
    {
        if (_observer is not null || _modelCooldowns is not null || _waiters.Count != 0 || _active >= _concurrency)
        {
            return false;
        }

        if (_accountCooldown is long account)
        {
            if (account > _timeProvider.GetTimestamp())
            {
                return false;
            }

            _accountCooldown = null;
        }

        _active++;
        return true;
    }

    public long InstallCooldown(CooldownScope scope, string? model, TimeSpan delay)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            long now = _timeProvider.GetTimestamp();
            long deadline = TimestampAfter(now, delay);
            switch (scope)
            {
                case CooldownScope.Account:
                    deadline = Math.Max(_accountCooldown ?? deadline, deadline);
                    _accountCooldown = deadline;
                    break;
                case CooldownScope.Model when !string.IsNullOrEmpty(model):
                    _modelCooldowns ??= new Dictionary<string, long>(StringComparer.Ordinal);
                    if (_modelCooldowns.TryGetValue(model, out long previous))
                    {
                        deadline = Math.Max(previous, deadline);
                    }

                    _modelCooldowns[model] = deadline;
                    break;
            }

            Observe(AdmissionEventKind.Cooldown, now, model: model, scope: scope);
            Drain(now);
            return deadline;
        }
    }

    public UpstreamAdmissionSnapshot Snapshot()
    {
        lock (_gate)
        {
            long now = _timeProvider.GetTimestamp();
            ClearExpiredModels(now);
            return new UpstreamAdmissionSnapshot(
                _active, _concurrency, _waiters.Count, _maxQueueDepth, _accountCooldown > now, _modelCooldowns?.Count ?? 0);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _timer?.Dispose();
            _timer = null;
            _wakeAt = null;
            long now = _timeProvider.GetTimestamp();
            while (_waiters.First is { Value: var waiter })
            {
                Remove(waiter);
                Observe(AdmissionEventKind.Rejected, now, waiter.Sequence, waiter.Request.EffectiveModel);
                waiter.Completion.SetException(new ObjectDisposedException(nameof(UpstreamAdmissionQueue)));
            }
        }
    }

    internal void Release()
    {
        lock (_gate)
        {
            _active--;
            if (!_disposed && (_waiters.Count != 0 || _modelCooldowns is not null))
            {
                Drain(_timeProvider.GetTimestamp());
            }
        }
    }

    private void Drain(long now)
    {
        ClearExpiredModels(now);
        long? wakeAt = null;
        for (LinkedListNode<AdmissionWaiter>? node = _waiters.First; node is not null;)
        {
            AdmissionWaiter waiter = node.Value;
            node = node.Next;
            if (waiter.CancellationToken.IsCancellationRequested)
            {
                CompleteCancellation(waiter, now);
                continue;
            }

            CooldownWindow? cooldown = ActiveCooldown(waiter.Request.EffectiveModel, now);
            if (waiter.Request.FallbackAttempt && cooldown is { } blocked)
            {
                long cutoff = waiter.Deadline ?? TimestampAfter(now, waiter.Request.RecoveryBudget ?? DefaultRecoveryBudget);
                Reject(waiter, Recovery(AdmissionRecoveryDecision.FallbackCooldown, blocked, cutoff, now));
            }
            else if (waiter.Deadline is long deadline && now >= deadline)
            {
                Reject(waiter, Recovery(AdmissionRecoveryDecision.DeadlineExpired, waiter.InitialCooldown, deadline, now));
            }
            else if (_active < _concurrency && cooldown is null)
            {
                Remove(waiter);
                waiter.Completion.SetResult(Grant(
                    now, waiter.Sequence, waiter.Request.EffectiveModel, _timeProvider.GetElapsedTime(waiter.EnqueuedAt, now)));
            }
            else
            {
                // Only initial admission starts recovery or offers a source fallback. New cooldowns
                // still change scheduling for already-queued requests.
                waiter.WakeAt = Earliest(cooldown?.Deadline, waiter.Deadline);
                wakeAt = Earliest(wakeAt, waiter.WakeAt);
            }
        }

        SetWake(wakeAt);
    }

    private AdmissionLease Grant(long now, long sequence, string? model, TimeSpan waitDuration)
    {
        _active++;
        Observe(AdmissionEventKind.Granted, now, sequence, model);
        return new AdmissionLease(this, waitDuration);
    }

    private void Reject(AdmissionWaiter waiter, AdmissionRecovery recovery)
    {
        Remove(waiter);
        Observe(AdmissionEventKind.Rejected, recovery.Timestamp, waiter.Sequence, waiter.Request.EffectiveModel, recovery.Scope);
        TimeSpan? initialRemaining = recovery.Decision == AdmissionRecoveryDecision.DeadlineExpired
            && waiter.InitialCooldown is { } initial ? Remaining(waiter.EnqueuedAt, initial.Deadline) : null;
        waiter.Completion.SetException(RecoveryError(waiter.Request, recovery, initialRemaining));
    }

    private void Cancel(AdmissionWaiter waiter)
    {
        lock (_gate)
        {
            if (waiter.Node is null)
            {
                return;
            }

            CompleteCancellation(waiter, _timeProvider.GetTimestamp());
            if (waiter.WakeAt is long wakeAt && wakeAt == _wakeAt)
            {
                long? next = null;
                foreach (AdmissionWaiter pending in _waiters)
                {
                    next = Earliest(next, pending.WakeAt);
                }

                SetWake(next);
            }
        }
    }

    private void CompleteCancellation(AdmissionWaiter waiter, long now)
    {
        Remove(waiter);
        Observe(AdmissionEventKind.Rejected, now, waiter.Sequence, waiter.Request.EffectiveModel);
        waiter.Completion.SetCanceled(waiter.CancellationToken);
    }

    private void Remove(AdmissionWaiter waiter)
    {
        _waiters.Remove(waiter.Node!);
        waiter.Node = null;
        // Dispose could wait for a cancellation callback competing for the same lock.
        waiter.Registration.Unregister();
    }

    private CooldownWindow? ActiveCooldown(string? model, long now)
    {
        if (_accountCooldown is long account && account > now)
        {
            return new CooldownWindow(CooldownScope.Account, account);
        }

        return !string.IsNullOrEmpty(model) && _modelCooldowns is not null
            && _modelCooldowns.TryGetValue(model, out long deadline) && deadline > now
            ? new CooldownWindow(CooldownScope.Model, deadline)
            : null;
    }

    private void ClearExpiredModels(long now)
    {
        if (_modelCooldowns is null)
        {
            return;
        }

        foreach ((string model, long deadline) in _modelCooldowns)
        {
            if (deadline <= now)
            {
                _modelCooldowns.Remove(model);
            }
        }

        if (_modelCooldowns.Count == 0)
        {
            _modelCooldowns = null;
        }
    }

    private void SetWake(long? wakeAt)
    {
        if (wakeAt == _wakeAt)
        {
            return;
        }

        _wakeAt = wakeAt;
        if (wakeAt is long deadline)
        {
            _timer ??= _timeProvider.CreateTimer(static state => ((UpstreamAdmissionQueue)state!).Wake(), this,
                Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            Int128 remaining = Int128.Max(0, (Int128)deadline - _timeProvider.GetTimestamp());
            Int128 milliseconds = (remaining * 1000 + _timestampFrequency - 1) / _timestampFrequency;
            _timer.Change(TimeSpan.FromMilliseconds((int)Int128.Min(int.MaxValue, milliseconds)), Timeout.InfiniteTimeSpan);
        }
        else
        {
            _timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    private void Wake()
    {
        lock (_gate)
        {
            if (_wakeAt is null)
            {
                return;
            }

            _wakeAt = null;
            long now = _timeProvider.GetTimestamp();
            Observe(AdmissionEventKind.Woke, now);
            Drain(now);
        }
    }

    private long TimestampAfter(long now, TimeSpan duration)
    {
        Int128 increment = ((Int128)Math.Max(0, duration.Ticks) * _timestampFrequency + TimeSpan.TicksPerSecond - 1)
            / TimeSpan.TicksPerSecond;
        return (long)Int128.Min(long.MaxValue, now + increment);
    }

    private TimeSpan Remaining(long now, long deadline)
    {
        Int128 delta = Int128.Max(0, (Int128)deadline - now);
        Int128 ticks = (delta * TimeSpan.TicksPerSecond + _timestampFrequency - 1) / _timestampFrequency;
        return TimeSpan.FromTicks((long)Int128.Min(long.MaxValue, ticks));
    }

    private AdmissionRecovery Recovery(AdmissionRecoveryDecision decision, CooldownWindow? cooldown, long deadline, long now) =>
        new(decision, cooldown?.Scope, cooldown?.Deadline, deadline,
            cooldown is { } blocked ? Remaining(now, blocked.Deadline) : TimeSpan.Zero, now);

    private static Exception RecoveryError(AdmissionRequest request, AdmissionRecovery recovery, TimeSpan? initialRemaining = null)
    {
        if (request.OnRecovery?.Invoke(recovery) is { } error)
        {
            return error;
        }

        if (recovery.Scope is not { } scope)
        {
            return UpstreamRecoveryErrors.LocalCapacity(504);
        }

        long ticks = (initialRemaining ?? recovery.RemainingCooldown).Ticks;
        long ms = ticks / TimeSpan.TicksPerMillisecond + Math.Sign(ticks % TimeSpan.TicksPerMillisecond);
        return UpstreamRecoveryErrors.LocalCapacity(scope == CooldownScope.Account ? 429 : 529, RetryAfterValue.Format(ms));
    }

    private static long? Earliest(long? first, long? second) =>
        first is long a && second is long b ? Math.Min(a, b) : first ?? second;

    private void Observe(AdmissionEventKind kind, long now, long sequence = 0, string? model = null, CooldownScope? scope = null)
    {
        if (_observer is not null)
        {
            if (kind == AdmissionEventKind.Granted)
            {
                _grantSequence++;
            }

            _observer.OnEvent(new AdmissionEvent(kind, _grantSequence, sequence, model, _active, _waiters.Count, scope, now));
        }
    }

    private readonly record struct CooldownWindow(CooldownScope Scope, long Deadline);

    private sealed class AdmissionWaiter(
        UpstreamAdmissionQueue queue,
        AdmissionRequest request,
        long sequence,
        long enqueuedAt,
        long? deadline,
        CooldownWindow? initialCooldown,
        CancellationToken cancellationToken)
    {
        public UpstreamAdmissionQueue Queue { get; } = queue;
        public AdmissionRequest Request { get; } = request;
        public long Sequence { get; } = sequence;
        public long EnqueuedAt { get; } = enqueuedAt;
        public long? Deadline { get; } = deadline;
        public CooldownWindow? InitialCooldown { get; } = initialCooldown;
        public CancellationToken CancellationToken { get; } = cancellationToken;
        public TaskCompletionSource<AdmissionLease> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public LinkedListNode<AdmissionWaiter>? Node { get; set; }
        public CancellationTokenRegistration Registration { get; set; }
        public long? WakeAt { get; set; }
    }
}
