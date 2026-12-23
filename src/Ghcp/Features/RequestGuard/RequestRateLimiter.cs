using Ghcp.Kernel.ProxyErrors;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ghcp.Features.RequestGuard;

public sealed partial class RequestRateLimiter
{
    private const long MaximumTimerMilliseconds = uint.MaxValue - 1;

    private readonly Lock _sync = new();
    private readonly Int128 _interval;
    private readonly bool _wait;
    private readonly int _maxPending;
    private readonly TimeProvider _timeProvider;
    private readonly long _frequency;
    private readonly ILogger<RequestRateLimiter> _logger;
    private Int128 _nextSlot;
    private int _pendingWaiters;

    public RequestRateLimiter(
        long intervalSeconds,
        bool wait,
        TimeProvider? timeProvider = null,
        ILogger<RequestRateLimiter>? logger = null,
        int maxPending = 1000)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(intervalSeconds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPending);
        _wait = wait;
        _maxPending = maxPending;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _frequency = _timeProvider.TimestampFrequency;
        _interval = (Int128)intervalSeconds * _frequency;
        _nextSlot = _timeProvider.GetTimestamp();
        _logger = logger ?? NullLogger<RequestRateLimiter>.Instance;
    }

    public ValueTask AcquireAsync(CancellationToken cancellationToken)
    {
        if (_interval == 0)
        {
            return ValueTask.CompletedTask;
        }

        cancellationToken.ThrowIfCancellationRequested();
        Int128 slot;
        Int128 remaining;
        bool full;
        lock (_sync)
        {
            long now = _timeProvider.GetTimestamp();
            if (now >= _nextSlot)
            {
                _nextSlot = now + _interval;
                return ValueTask.CompletedTask;
            }

            slot = _nextSlot;
            remaining = slot - now;
            full = false;
            if (_wait)
            {
                // Bound the waiter queue. A refused request does not advance the schedule, so the
                // requests already queued keep their slots.
                full = _pendingWaiters >= _maxPending;
                if (!full)
                {
                    _pendingWaiters++;
                    _nextSlot += _interval;
                }
            }
        }

        if (full)
        {
            throw new ProxyErrorException(new ProxyError(ProxyErrorKind.QueueFull, 503, "Rate limit queue full"));
        }

        long seconds = long.CreateSaturating((remaining - 1) / _frequency + 1);
        if (!_wait)
        {
            WarnRateLimitExceeded(_logger, seconds);
            throw new ProxyErrorException(new ProxyError(ProxyErrorKind.RateLimited, 429, "Rate limit exceeded"));
        }

        WarnRateLimitWait(_logger, seconds);
        return WaitForSlotAsync(slot, cancellationToken);
    }

    /// <summary>Waiters queued on their reserved slot; the queue bound reads the same counter.</summary>
    internal int PendingWaiters
    {
        get
        {
            lock (_sync)
            {
                return _pendingWaiters;
            }
        }
    }

    private async ValueTask WaitForSlotAsync(Int128 slot, CancellationToken cancellationToken)
    {
        try
        {
            // A valid interval can exceed the platform timer limit. Always measure against the reserved slot.
            Int128 maximumTimerTicks = (Int128)MaximumTimerMilliseconds * _frequency / 1000;
            Int128 remaining;
            while ((remaining = slot - _timeProvider.GetTimestamp()) > 0)
            {
                long milliseconds = remaining > maximumTimerTicks
                    ? MaximumTimerMilliseconds
                    : (long)((remaining * 1000 - 1) / _frequency + 1);
                await Task.Delay(TimeSpan.FromMilliseconds(milliseconds), _timeProvider, cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            DebugRateLimitWaitCompleted(_logger);
        }
        finally
        {
            // The reservation is taken under _sync, so the release must be taken there too: an
            // atomic decrement racing a read-modify-write increment loses the release and the
            // queue stays permanently smaller.
            lock (_sync)
            {
                _pendingWaiters--;
            }
        }
    }
}
