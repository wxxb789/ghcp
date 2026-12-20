using Ghcp.Features.UpstreamAdmission;
using Ghcp.Features.UpstreamRecovery;
using Ghcp.Kernel.ProxyErrors;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.CodecTests;

public sealed class UpstreamAdmissionQueueTests
{
    [Test, Timeout(10_000)]
    public async Task EleventhRequestQueuesAndWaitersAreGrantedFifo(CancellationToken ct)
    {
        var observer = new RecordingObserver();
        using var queue = new UpstreamAdmissionQueue(new FakeTimeProvider(), observer: observer);
        var held = new AdmissionLease[10];
        for (int i = 0; i < held.Length; i++)
        {
            held[i] = await queue.AcquireAsync(new AdmissionRequest("held"), ct);
        }

        string[] models = ["b0", "b1", "b2"];
        var waiting = new Task<AdmissionLease>[models.Length];
        for (int i = 0; i < waiting.Length; i++)
        {
            waiting[i] = queue.AcquireAsync(new AdmissionRequest(models[i]), ct).AsTask();
        }

        await Assert.That(queue.Snapshot()).IsEqualTo(new UpstreamAdmissionSnapshot(10, 10, 3, 1000, false, 0));
        for (int i = 0; i < waiting.Length; i++)
        {
            held[i].Release();
            await Assert.That(waiting[i].IsCompletedSuccessfully).IsTrue();
            await Assert.That(queue.Snapshot().Pending).IsEqualTo(waiting.Length - i - 1);
        }

        AdmissionEvent[] granted = [.. observer.Events.Where(static e => e.Kind == AdmissionEventKind.Granted).Skip(10)];
        await Assert.That(granted.Select(static e => e.EffectiveModel).SequenceEqual(models)).IsTrue();
        await Assert.That(granted.Select(static e => e.GrantSequence).SequenceEqual([11L, 12L, 13L])).IsTrue();
        foreach (AdmissionLease lease in held)
        {
            lease.Release();
        }

        foreach (Task<AdmissionLease> task in waiting)
        {
            (await task).Release();
        }

        await Assert.That(queue.Snapshot().Active).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    [Arguments(2_147_483_648L)]
    [Arguments(9_007_199_254_740_991L)]
    public async Task LargeConcurrencyStillGrantsAndReportsTheExactLimit(long concurrency, CancellationToken ct)
    {
        using var queue = new UpstreamAdmissionQueue(new FakeTimeProvider(), concurrency: concurrency);
        using AdmissionLease acquired = await queue.AcquireAsync(default, ct);

        await Assert.That(queue.Snapshot()).IsEqualTo(new UpstreamAdmissionSnapshot(1, concurrency, 0, 1000, false, 0));
    }

    [Test, Timeout(10_000)]
    public async Task QueueFullHasNoRetryAfterAndDoesNotReplaceOlderWaiters(CancellationToken ct)
    {
        using var queue = new UpstreamAdmissionQueue(new FakeTimeProvider(), concurrency: 1, maxQueueDepth: 2);
        using AdmissionLease held = await queue.AcquireAsync(default, ct);
        var first = queue.AcquireAsync(default, ct).AsTask();
        var second = queue.AcquireAsync(default, ct).AsTask();

        ProxyError error = await Reject(queue, default, ct);

        await Assert.That(error).IsEqualTo(new ProxyError(ProxyErrorKind.QueueFull, 503, "Upstream queue full"));
        await Assert.That(queue.Snapshot().Pending).IsEqualTo(2);
        held.Release();
        using AdmissionLease firstLease = await first;
        await Assert.That(second.IsCompleted).IsFalse();
        firstLease.Release();
        using AdmissionLease secondLease = await second;
    }

    [Test, Timeout(10_000)]
    public async Task FullDepthOfCooledWaitersStillAllowsAnEligibleFreeSlot(CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        using var queue = new UpstreamAdmissionQueue(clock, concurrency: 1, maxQueueDepth: 1);
        queue.InstallCooldown(CooldownScope.Model, "cold", TimeSpan.FromSeconds(5));
        var pending = queue.AcquireAsync(new AdmissionRequest("cold"), ct).AsTask();

        using AdmissionLease eligible = await queue.AcquireAsync(new AdmissionRequest("ready"), ct);

        await Assert.That(queue.Snapshot()).IsEqualTo(new UpstreamAdmissionSnapshot(1, 1, 1, 1, false, 1));
        eligible.Release();
        clock.Advance(TimeSpan.FromSeconds(5));
        using AdmissionLease thawed = await pending;
    }

    [Test, Timeout(10_000)]
    public async Task ASecondCooledRequestAtFullDepthGetsQueueFullEvenWithAFreeSlot(CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        using var queue = new UpstreamAdmissionQueue(clock, concurrency: 1, maxQueueDepth: 1);
        queue.InstallCooldown(CooldownScope.Model, "cold", TimeSpan.FromSeconds(5));
        var pending = queue.AcquireAsync(new AdmissionRequest("cold"), ct).AsTask();

        ProxyError error = await Reject(queue, new AdmissionRequest("cold"), ct);

        await Assert.That(error.Kind).IsEqualTo(ProxyErrorKind.QueueFull);
        await Assert.That(queue.Snapshot().Active).IsEqualTo(0);
        clock.Advance(TimeSpan.FromSeconds(5));
        using AdmissionLease thawed = await pending;
    }

    [Test, Timeout(10_000)]
    public async Task ModelCooldownSkipsAnOlderWaiterUntilTheDeadline(CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        using var queue = new UpstreamAdmissionQueue(clock, concurrency: 1);
        queue.InstallCooldown(CooldownScope.Model, "X", TimeSpan.FromSeconds(5));
        using AdmissionLease held = await queue.AcquireAsync(new AdmissionRequest("Y"), ct);
        var x = queue.AcquireAsync(new AdmissionRequest("X"), ct).AsTask();
        var y = queue.AcquireAsync(new AdmissionRequest("Y"), ct).AsTask();

        held.Release();
        await Assert.That(x.IsCompleted).IsFalse();
        using AdmissionLease eligible = await y;
        eligible.Release();
        clock.Advance(TimeSpan.FromMilliseconds(4999));
        await Assert.That(x.IsCompleted).IsFalse();
        clock.Advance(TimeSpan.FromMilliseconds(1));
        using AdmissionLease cooled = await x;

        await Assert.That(cooled.WaitDuration).IsEqualTo(TimeSpan.FromSeconds(5));
        await Assert.That(queue.Snapshot().ModelCooldowns).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task AccountCooldownBlocksTheEntireTargetUntilTheExactDeadline(CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        using var queue = new UpstreamAdmissionQueue(clock);
        queue.InstallCooldown(CooldownScope.Account, "source", TimeSpan.FromSeconds(3));
        var other = queue.AcquireAsync(new AdmissionRequest("other"), ct).AsTask();
        var unmodeled = queue.AcquireAsync(default, ct).AsTask();

        clock.Advance(TimeSpan.FromMilliseconds(2999));
        await Assert.That(other.IsCompleted || unmodeled.IsCompleted).IsFalse();
        await Assert.That(queue.Snapshot().AccountCooldown).IsTrue();
        clock.Advance(TimeSpan.FromMilliseconds(1));
        using AdmissionLease first = await other;
        using AdmissionLease second = await unmodeled;

        await Assert.That(queue.Snapshot().AccountCooldown).IsFalse();
    }

    [Test, Timeout(10_000)]
    [Arguments(CooldownScope.Request, "X")]
    [Arguments(CooldownScope.Model, null)]
    public async Task RequestLocalCooldownDoesNotBecomeShared(CooldownScope scope, string? model, CancellationToken ct)
    {
        using var queue = new UpstreamAdmissionQueue(new FakeTimeProvider());
        queue.InstallCooldown(scope, model, TimeSpan.FromSeconds(30));

        using AdmissionLease unmodeled = await queue.AcquireAsync(default, ct);
        using AdmissionLease sameModel = await queue.AcquireAsync(new AdmissionRequest("X"), ct);

        await Assert.That(queue.Snapshot()).IsEqualTo(new UpstreamAdmissionSnapshot(2, 10, 0, 1000, false, 0));
    }

    [Test, Timeout(10_000)]
    public async Task AbortingAQueuedWaiterFreesDepthAndPreservesItsSuccessor(CancellationToken ct)
    {
        using var queue = new UpstreamAdmissionQueue(new FakeTimeProvider(), concurrency: 1, maxQueueDepth: 2);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using AdmissionLease held = await queue.AcquireAsync(default, ct);
        var first = queue.AcquireAsync(default, canceled.Token).AsTask();
        var successor = queue.AcquireAsync(default, ct).AsTask();

        canceled.Cancel();

        var error = await Assert.ThrowsAsync<TaskCanceledException>(async () => (await first).Dispose());
        await Assert.That(error!.CancellationToken).IsEqualTo(canceled.Token);
        var last = queue.AcquireAsync(default, ct).AsTask();
        await Assert.That(queue.Snapshot().Pending).IsEqualTo(2);
        held.Release();
        using AdmissionLease next = await successor;
        await Assert.That(last.IsCompleted).IsFalse();
        next.Release();
        using AdmissionLease lastLease = await last;
    }

    [Test, Timeout(10_000)]
    public async Task CancellationBetweenEnqueueAndRegistrationRemovesTheWaiter(CancellationToken ct)
    {
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var observer = new RecordingObserver(e =>
        {
            if (e.Kind == AdmissionEventKind.Queued)
            {
                canceled.Cancel();
            }
        });
        using var queue = new UpstreamAdmissionQueue(new FakeTimeProvider(), concurrency: 1, observer: observer);
        using AdmissionLease held = await queue.AcquireAsync(default, ct);

        var waiting = queue.AcquireAsync(default, canceled.Token).AsTask();

        await Assert.That(waiting.IsCanceled).IsTrue();
        await Assert.That(queue.Snapshot().Pending).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task CanceledCallerCannotTakeAnAvailableSlot(CancellationToken ct)
    {
        using var queue = new UpstreamAdmissionQueue(new FakeTimeProvider(), concurrency: 1);
        var aborted = new CancellationToken(canceled: true);

        var error = await Assert.ThrowsAsync<OperationCanceledException>(
            async () => (await queue.AcquireAsync(default, aborted)).Dispose());
        using AdmissionLease next = await queue.AcquireAsync(default, ct);

        await Assert.That(error!.CancellationToken).IsEqualTo(aborted);
        await Assert.That(queue.Snapshot().Active).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task RepeatedReleaseDoesNotGrantAnotherLease(CancellationToken ct)
    {
        using var queue = new UpstreamAdmissionQueue(new FakeTimeProvider(), concurrency: 1);
        using AdmissionLease held = await queue.AcquireAsync(default, ct);
        var first = queue.AcquireAsync(default, ct).AsTask();
        var second = queue.AcquireAsync(default, ct).AsTask();

        held.Release();
        using AdmissionLease next = await first;
        held.Dispose();
        held.Release();

        await Assert.That(second.IsCompleted).IsFalse();
        await Assert.That(queue.Snapshot().Active).IsEqualTo(1);
        next.Release();
        using AdmissionLease last = await second;
    }

    [Test, Timeout(10_000)]
    public async Task InstallingCooldownBeforeReleaseBlocksAWaiterAlreadyQueuedForTheModel(CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        using var queue = new UpstreamAdmissionQueue(clock, concurrency: 1);
        using AdmissionLease held = await queue.AcquireAsync(new AdmissionRequest("X"), ct);
        var sameModel = queue.AcquireAsync(new AdmissionRequest("X"), ct).AsTask();

        queue.InstallCooldown(CooldownScope.Model, "X", TimeSpan.FromSeconds(3));
        held.Release();

        await Assert.That(sameModel.IsCompleted).IsFalse();
        clock.Advance(TimeSpan.FromSeconds(3));
        using AdmissionLease lease = await sameModel;
    }

    [Test, Timeout(10_000)]
    [Arguments(CooldownScope.Account)]
    [Arguments(CooldownScope.Model)]
    public async Task InstallingAShorterCooldownCannotShortenTheExistingWindow(CooldownScope scope, CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        using var queue = new UpstreamAdmissionQueue(clock);
        long initial = queue.InstallCooldown(scope, "X", TimeSpan.FromSeconds(5));
        var pending = queue.AcquireAsync(new AdmissionRequest("X"), ct).AsTask();

        clock.Advance(TimeSpan.FromSeconds(1));
        long stored = queue.InstallCooldown(scope, "X", TimeSpan.FromSeconds(2));
        clock.Advance(TimeSpan.FromSeconds(2));

        await Assert.That(stored).IsEqualTo(initial);
        await Assert.That(pending.IsCompleted).IsFalse();
        clock.Advance(TimeSpan.FromSeconds(2));
        using AdmissionLease lease = await pending;
    }

    [Test, Timeout(10_000)]
    [Arguments(CooldownScope.Account, 429, "The upstream account is temporarily rate limited.")]
    [Arguments(CooldownScope.Model, 529, "The selected upstream model is temporarily overloaded.")]
    public async Task CooldownBeyondBudgetRejectsImmediatelyWithRemainingDelay(
        CooldownScope scope, int status, string message, CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        using var queue = new UpstreamAdmissionQueue(clock);
        queue.InstallCooldown(scope, "X", TimeSpan.FromSeconds(30));
        clock.Advance(TimeSpan.FromMilliseconds(1234));

        ProxyError error = await Reject(queue, new AdmissionRequest("X", TimeSpan.FromSeconds(2)), ct);

        await Assert.That(error).IsEqualTo(new ProxyError(ProxyErrorKind.LocalCapacity, status, message, RetryAfter: "29"));
        await Assert.That(queue.Snapshot().Pending).IsEqualTo(0);
        await Assert.That(queue.Snapshot().Active).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task RecoveryDeadlineEqualToCooldownWinsAtWake(CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        using var queue = new UpstreamAdmissionQueue(clock);
        TimeSpan budget = TimeSpan.FromSeconds(3);
        long cooldown = queue.InstallCooldown(CooldownScope.Account, null, budget);
        List<AdmissionRecovery> notifications = [];
        var pending = queue.AcquireAsync(new AdmissionRequest(RecoveryBudget: budget, OnRecovery: recovery =>
        {
            notifications.Add(recovery);
            return null;
        }), ct).AsTask();

        clock.Advance(TimeSpan.FromMilliseconds(2999));
        await Assert.That(pending.IsCompleted).IsFalse();
        clock.Advance(TimeSpan.FromMilliseconds(1));

        var failure = await Assert.ThrowsAsync<ProxyErrorException>(async () => (await pending).Dispose());
        ProxyError error = failure!.Error;
        await Assert.That(error.HttpStatus).IsEqualTo(429);
        await Assert.That(error.RetryAfter).IsEqualTo("3");
        await Assert.That(notifications.Select(static r => r.Decision).SequenceEqual(
            [AdmissionRecoveryDecision.Wait, AdmissionRecoveryDecision.DeadlineExpired])).IsTrue();
        await Assert.That(notifications[0].RecoveryDeadline).IsEqualTo(cooldown);
        await Assert.That(notifications[1].Timestamp).IsEqualTo(cooldown);
    }

    [Test, Timeout(10_000)]
    public async Task AQueuedRecoveryDeadlineWakesWithoutReleasingTheActiveSlot(CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        using var queue = new UpstreamAdmissionQueue(clock, concurrency: 1);
        using AdmissionLease held = await queue.AcquireAsync(default, ct);
        long deadline = clock.GetTimestamp() + 2 * clock.TimestampFrequency;
        var pending = queue.AcquireAsync(new AdmissionRequest(RecoveryDeadline: deadline), ct).AsTask();

        clock.Advance(TimeSpan.FromSeconds(2));

        var failure = await Assert.ThrowsAsync<ProxyErrorException>(async () => (await pending).Dispose());
        await Assert.That(failure!.Error).IsEqualTo(new ProxyError(
            ProxyErrorKind.LocalCapacity, 504, "The upstream recovery budget was exhausted."));
        await Assert.That(queue.Snapshot().Active).IsEqualTo(1);
        await Assert.That(queue.Snapshot().Pending).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task ExistingModelCooldownOffersFallbackRatherThanWaiting(CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        using var queue = new UpstreamAdmissionQueue(clock);
        long cooldown = queue.InstallCooldown(CooldownScope.Model, "source", TimeSpan.FromSeconds(5));
        AdmissionRecovery seen = default;
        var request = new AdmissionRequest("source", OfferLocalModelCooldown: true, OnRecovery: recovery =>
        {
            seen = recovery;
            return null;
        });

        ProxyError error = await Reject(queue, request, ct);

        await Assert.That(error.HttpStatus).IsEqualTo(529);
        await Assert.That(seen.Decision).IsEqualTo(AdmissionRecoveryDecision.OfferModelCooldown);
        await Assert.That(seen.CooldownDeadline).IsEqualTo((long?)cooldown);
        await Assert.That(queue.Snapshot().Pending).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task AccountCooldownTakesPrecedenceOverTheModelOffer(CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        using var queue = new UpstreamAdmissionQueue(clock);
        queue.InstallCooldown(CooldownScope.Model, "source", TimeSpan.FromSeconds(3));
        queue.InstallCooldown(CooldownScope.Account, null, TimeSpan.FromSeconds(4));
        var pending = queue.AcquireAsync(new AdmissionRequest("source", OfferLocalModelCooldown: true), ct).AsTask();

        clock.Advance(TimeSpan.FromSeconds(3));
        await Assert.That(pending.IsCompleted).IsFalse();
        clock.Advance(TimeSpan.FromSeconds(1));
        using AdmissionLease lease = await pending;
    }

    [Test, Timeout(10_000)]
    public async Task OfferedSourceDoesNotRetroactivelyOfferWhenCooldownStartsAfterEnqueue(CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        using var queue = new UpstreamAdmissionQueue(clock, concurrency: 1);
        using AdmissionLease held = await queue.AcquireAsync(default, ct);
        var pending = queue.AcquireAsync(new AdmissionRequest("source", TimeSpan.FromSeconds(1), OfferLocalModelCooldown: true), ct).AsTask();

        queue.InstallCooldown(CooldownScope.Model, "source", TimeSpan.FromSeconds(3));
        held.Release();
        clock.Advance(TimeSpan.FromSeconds(1));
        await Assert.That(pending.IsCompleted).IsFalse();
        clock.Advance(TimeSpan.FromSeconds(2));
        using AdmissionLease lease = await pending;
    }

    [Test, Timeout(10_000)]
    [Arguments(false)]
    [Arguments(true)]
    public async Task FallbackIsRejectedForCooldownBothOnArrivalAndWhileQueued(bool installAfterEnqueue, CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        using var queue = new UpstreamAdmissionQueue(clock, concurrency: 1);
        using AdmissionLease held = await queue.AcquireAsync(default, ct);
        AdmissionRecovery seen = default;
        var request = new AdmissionRequest("target", FallbackAttempt: true, OnRecovery: recovery =>
        {
            seen = recovery;
            return null;
        });

        Task<AdmissionLease>? pending = installAfterEnqueue ? queue.AcquireAsync(request, ct).AsTask() : null;
        queue.InstallCooldown(CooldownScope.Model, "target", TimeSpan.FromSeconds(3));

        var failure = await Assert.ThrowsAsync<ProxyErrorException>(async () =>
            (await (pending ?? queue.AcquireAsync(request, ct).AsTask())).Dispose());
        await Assert.That(failure!.Error.HttpStatus).IsEqualTo(529);
        await Assert.That(seen.Decision).IsEqualTo(AdmissionRecoveryDecision.FallbackCooldown);
        await Assert.That(queue.Snapshot().Pending).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task OneTimerMovesToTheNextCooldownWhenItsEarliestWaiterCancels(CancellationToken ct)
    {
        var clock = new TimerObservingFakeTimeProvider();
        var observer = new RecordingObserver();
        using var queue = new UpstreamAdmissionQueue(clock, observer: observer);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct);
        queue.InstallCooldown(CooldownScope.Model, "first", TimeSpan.FromSeconds(2));
        queue.InstallCooldown(CooldownScope.Model, "second", TimeSpan.FromSeconds(5));
        var first = queue.AcquireAsync(new AdmissionRequest("first"), canceled.Token).AsTask();
        var second = queue.AcquireAsync(new AdmissionRequest("second"), ct).AsTask();

        canceled.Cancel();
        clock.Advance(TimeSpan.FromSeconds(2));

        await Assert.That(first.IsCanceled).IsTrue();
        await Assert.That(second.IsCompleted).IsFalse();
        await Assert.That(observer.Events.Count(static e => e.Kind == AdmissionEventKind.Woke)).IsEqualTo(0);
        clock.Advance(TimeSpan.FromSeconds(3));
        using AdmissionLease lease = await second;
        await Assert.That(observer.Events.Count(static e => e.Kind == AdmissionEventKind.Woke)).IsEqualTo(1);
        await Assert.That(clock.CreatedTimerCount).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task MaximumCooldownCannotOverflowIntoImmediateAdmission(CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        using var queue = new UpstreamAdmissionQueue(clock);
        long deadline = queue.InstallCooldown(CooldownScope.Account, null, TimeSpan.MaxValue);

        ProxyError error = await Reject(queue, default, ct);

        await Assert.That(deadline).IsEqualTo(long.MaxValue);
        await Assert.That(error.HttpStatus).IsEqualTo(429);
        await Assert.That(queue.Snapshot().Active).IsEqualTo(0);
    }

    private static async Task<ProxyError> Reject(UpstreamAdmissionQueue queue, AdmissionRequest request, CancellationToken ct)
    {
        var failure = await Assert.ThrowsAsync<ProxyErrorException>(async () => (await queue.AcquireAsync(request, ct)).Dispose());
        return failure!.Error;
    }

    private sealed class RecordingObserver(Action<AdmissionEvent>? afterEvent = null) : IUpstreamAdmissionObserver
    {
        public List<AdmissionEvent> Events { get; } = [];

        public void OnEvent(AdmissionEvent admissionEvent)
        {
            Events.Add(admissionEvent);
            afterEvent?.Invoke(admissionEvent);
        }
    }
}
