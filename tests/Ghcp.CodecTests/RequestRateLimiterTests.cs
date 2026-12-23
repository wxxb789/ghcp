using System.Text.Json;
using Ghcp.Features.RequestGuard;
using Ghcp.Kernel.ProxyErrors;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.CodecTests;

public sealed class RequestRateLimiterTests
{
    [Test, Timeout(10_000)]
    [Arguments("first")]
    [Arguments("immediate-denial")]
    [Arguments("one-millisecond-before")]
    [Arguments("exact-boundary")]
    [Arguments("after-boundary")]
    [Arguments("round-warning-up")]
    [Arguments("refusal-does-not-renew")]
    [Arguments("zero-no-wait")]
    [Arguments("zero-wait")]
    [Arguments("wait-claims-consecutive-slots")]
    [Arguments("wait-accounts-for-elapsed-time")]
    [Arguments("wait-after-idle-gap")]
    public async Task ScheduleMatchesReference(string id, CancellationToken ct)
    {
        using JsonDocument oracle = await RequestGuardOracle.OpenAsync("rate-limiter", ct);
        JsonElement row = oracle.RootElement.GetProperty("schedules").EnumerateArray()
            .Single(candidate => candidate.GetProperty("id").GetString() == id);
        var clock = new RateLimitClock(oracle.RootElement.GetProperty("meta").GetProperty("startTime").GetDateTimeOffset());
        var logger = new RequestGuardTestLogger<RequestRateLimiter>();
        int interval = row.GetProperty("interval").GetInt32();
        bool wait = row.GetProperty("wait").GetBoolean();
        var limiter = new RequestRateLimiter(interval, wait, clock, logger);

        var operations = new List<Task<ProxyError?>>();
        int previous = 0;
        foreach (JsonElement timestamp in row.GetProperty("timestamps").EnumerateArray())
        {
            int now = timestamp.GetInt32();
            clock.Advance(TimeSpan.FromMilliseconds(now - previous));
            previous = now;
            operations.Add(RequestGuardOracle.OutcomeAsync(() => limiter.AcquireAsync(ct)));
        }

        clock.Advance(TimeSpan.FromSeconds(interval * operations.Count));
        ProxyError?[] results = await Task.WhenAll(operations).WaitAsync(ct);
        JsonElement statuses = row.GetProperty("statuses");
        for (int i = 0; i < results.Length; i++)
        {
            await RequestGuardOracle.AssertOutcomeAsync(results[i], statuses[i]);
        }

        long[] waits = [.. row.GetProperty("waits").EnumerateArray().Select(static item => item.GetInt64())];
        await Assert.That(clock.Waits.SequenceEqual(waits)).IsTrue();
        string eventName = wait ? "WarnRateLimitWait" : "WarnRateLimitExceeded";
        RequestGuardTestLogger<RequestRateLimiter>.Warning[] warnings = [.. logger.Warnings];
        JsonElement expectedMessages = row.GetProperty("warnings");
        JsonElement expectedSeconds = row.GetProperty("warningSeconds");
        await Assert.That(warnings.Length).IsEqualTo(expectedMessages.GetArrayLength());
        for (int i = 0; i < warnings.Length; i++)
        {
            await Assert.That(warnings[i].EventName).IsEqualTo(eventName);
            await Assert.That(warnings[i].Seconds).IsEqualTo(expectedSeconds[i].GetInt64());
            await Assert.That(warnings[i].Message).IsEqualTo(expectedMessages[i].GetString());
        }
    }

    [Test, Timeout(10_000)]
    public async Task ClientAbortDoesNotReturnItsReservedSlot(CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        var limiter = new RequestRateLimiter(10, wait: true, clock);
        using var abandoned = new CancellationTokenSource();
        await limiter.AcquireAsync(ct);
        Task cancelled = limiter.AcquireAsync(abandoned.Token).AsTask();
        abandoned.Cancel();
        var cancellation = await Assert.ThrowsAsync<OperationCanceledException>(() => cancelled.WaitAsync(ct));
        await Assert.That(cancellation!.CancellationToken).IsEqualTo(abandoned.Token);

        Task next = limiter.AcquireAsync(ct).AsTask();
        clock.Advance(TimeSpan.FromMilliseconds(19_999));
        await Assert.That(next.IsCompleted).IsFalse();
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await next.WaitAsync(ct);
    }

    [Test, Timeout(10_000)]
    public async Task FullWaitQueueRejectsWithoutAdvancingTheSchedule(CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        var limiter = new RequestRateLimiter(10, wait: true, clock, maxPending: 1);
        await limiter.AcquireAsync(ct);

        Task queued = limiter.AcquireAsync(ct).AsTask();
        var failure = await Assert.ThrowsAsync<ProxyErrorException>(() => limiter.AcquireAsync(ct).AsTask());

        await Assert.That(failure!.Error.Kind).IsEqualTo(ProxyErrorKind.QueueFull);
        await Assert.That(failure.Error.HttpStatus).IsEqualTo(503);
        await Assert.That(failure.Error.Message).IsEqualTo("Rate limit queue full");

        // The refusal consumed no slot: the queued waiter still starts when its slot is due.
        clock.Advance(TimeSpan.FromMilliseconds(9_999));
        await Assert.That(queued.IsCompleted).IsFalse();
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await queued.WaitAsync(ct);

        // The waiter left the queue on completion, so the next request waits instead of failing.
        Task next = limiter.AcquireAsync(ct).AsTask();
        clock.Advance(TimeSpan.FromMilliseconds(9_999));
        await Assert.That(next.IsCompleted).IsFalse();
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await next.WaitAsync(ct);
    }

    [Test, Timeout(10_000)]
    public async Task ParallelCancellationsNeverLeakAPendingWaiter(CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        var limiter = new RequestRateLimiter(1, wait: true, clock, maxPending: 4096);
        await limiter.AcquireAsync(ct);

        int workers = Math.Max(2, Math.Min(Environment.ProcessorCount, 8));
        Task[] storm = [.. Enumerable.Range(0, workers).Select(_ => Task.Run(async () =>
        {
            for (int i = 0; i < 32; i++)
            {
                using var abandoned = new CancellationTokenSource();
                Task waiter = limiter.AcquireAsync(abandoned.Token).AsTask();
                abandoned.Cancel();
                var cancellation = await Assert.ThrowsAsync<OperationCanceledException>(() => waiter);
                await Assert.That(cancellation!.CancellationToken).IsEqualTo(abandoned.Token);
            }
        }, ct))];

        await Task.WhenAll(storm);

        // Every reservation was released: a decrement that raced an increment would leave the
        // counter above zero and permanently shrink the queue.
        await Assert.That(limiter.PendingWaiters).IsEqualTo(0);
        using var probe = new CancellationTokenSource();
        Task pending = limiter.AcquireAsync(probe.Token).AsTask();
        probe.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => pending);
        await Assert.That(limiter.PendingWaiters).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task WallClockChangesCannotReopenOrExtendTheSlot(CancellationToken ct)
    {
        var clock = new RateLimitClock(new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero));
        var limiter = new RequestRateLimiter(10, wait: false, clock);
        await limiter.AcquireAsync(ct);

        clock.Wall += TimeSpan.FromDays(1);
        ProxyError? early = await RequestGuardOracle.OutcomeAsync(() => limiter.AcquireAsync(ct));
        await Assert.That(early?.HttpStatus).IsEqualTo(429);

        clock.Wall -= TimeSpan.FromDays(2);
        clock.Advance(TimeSpan.FromSeconds(10));
        ProxyError? onTime = await RequestGuardOracle.OutcomeAsync(() => limiter.AcquireAsync(ct));
        await Assert.That(onTime).IsNull();
    }

    [Test, Timeout(10_000)]
    public async Task FractionalFinalMillisecondStillWaitsForTheBoundary(CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        var limiter = new RequestRateLimiter(1, wait: true, clock);
        await limiter.AcquireAsync(ct);
        clock.Advance(TimeSpan.FromSeconds(1) - TimeSpan.FromTicks(1));

        Task next = limiter.AcquireAsync(ct).AsTask();
        await Assert.That(next.IsCompleted).IsFalse();
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await next.WaitAsync(ct);
    }

    [Test, Timeout(10_000)]
    public async Task MaximumSafeIntegerIntervalQueuesWithoutOverflowingTheTimer(CancellationToken ct)
    {
        const long interval = 9_007_199_254_740_991L;
        var clock = new RateLimitClock(new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero));
        var logger = new RequestGuardTestLogger<RequestRateLimiter>();
        var limiter = new RequestRateLimiter(interval, wait: true, clock, logger);
        using var abandoned = new CancellationTokenSource();
        await limiter.AcquireAsync(ct);

        Task pending = limiter.AcquireAsync(abandoned.Token).AsTask();
        await Assert.That(clock.Waits.SequenceEqual([uint.MaxValue - 1L])).IsTrue();
        await Assert.That(logger.Warnings.Single().Seconds).IsEqualTo(interval);
        clock.Advance(TimeSpan.FromDays(40));
        await Assert.That(pending.IsCompleted).IsFalse();

        abandoned.Cancel();
        var cancellation = await Assert.ThrowsAsync<OperationCanceledException>(() => pending.WaitAsync(ct));
        await Assert.That(cancellation!.CancellationToken).IsEqualTo(abandoned.Token);
    }

    private sealed class RateLimitClock(DateTimeOffset start) : TimeProvider
    {
        private readonly FakeTimeProvider _clock = new(start);

        internal DateTimeOffset Wall { get; set; } = start;

        internal List<long> Waits { get; } = [];

        public override long TimestampFrequency => _clock.TimestampFrequency;

        public override DateTimeOffset GetUtcNow() => Wall;

        public override long GetTimestamp() => _clock.GetTimestamp();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Waits.Add((long)dueTime.TotalMilliseconds);
            return _clock.CreateTimer(callback, state, dueTime, period);
        }

        internal void Advance(TimeSpan by) => _clock.Advance(by);
    }
}
