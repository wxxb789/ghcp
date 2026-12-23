using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.UpstreamAdmission;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Features.UpstreamRecovery;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.UpstreamCredentials;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.CodecTests;

public sealed class UpstreamDispatcherBoundaryTests
{
    internal const string ErrorBody = """{"error":{"message":"upstream response","type":"fixture_error"}}""";
    internal const string BudgetExhausted = "recovery.budget_exhausted";
    internal static readonly TimeSpan Budget = TimeSpan.FromSeconds(1);
    internal const string BusyModel = "busy-model";

    [Test, Timeout(10_000)]
    public async Task PositiveSubMillisecondFetchBudgetCancelsAtOneMillisecond(CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        CancellationToken transportToken = default;
        var blocked = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var dispatch = new DispatchFixture(clock, token =>
        {
            transportToken = token;
            return blocked.Task.WaitAsync(token);
        });
        dispatch.StartRecovery();
        var halfMillisecond = TimeSpan.FromTicks(TimeSpan.TicksPerMillisecond / 2);
        clock.Advance(Budget - halfMillisecond);

        Task<UpstreamExchange> pending = dispatch.SendAsync(ct);
        clock.Advance(halfMillisecond);
        await Assert.That(transportToken.IsCancellationRequested).IsFalse();
        clock.Advance(halfMillisecond);

        var failure = await Assert.ThrowsAsync<ProxyErrorException>(async () => (await pending.WaitAsync(ct)).Dispose());
        await Assert.That(failure!.Error.HttpStatus).IsEqualTo(504);
        await Assert.That(dispatch.Effects.Contains(BudgetExhausted)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task PositiveSubMillisecondRefreshBudgetWaitsAtLeastOneMillisecond(CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        var refreshStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refresh = new TaskCompletionSource<UpstreamBearer?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var bearer = new TestBearer(_ =>
        {
            refreshStarted.TrySetResult();
            return new ValueTask<UpstreamBearer?>(refresh.Task);
        });
        using var dispatch = new DispatchFixture(clock, _ =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent(ErrorBody),
            }));
        dispatch.StartRecovery();
        TimeSpan halfMillisecond = TimeSpan.FromTicks(TimeSpan.TicksPerMillisecond / 2);
        clock.Advance(Budget - halfMillisecond);

        Task<UpstreamExchange> pending = dispatch.SendAsync(ct, bearer);
        await refreshStarted.Task.WaitAsync(ct);
        clock.Advance(halfMillisecond);
        await Assert.That(pending.IsCompleted).IsFalse();
        clock.Advance(halfMillisecond);

        var failure = await Assert.ThrowsAsync<ProxyErrorException>(async () => (await pending.WaitAsync(ct)).Dispose());
        await Assert.That(failure!.Error.HttpStatus).IsEqualTo(504);
        await Assert.That(dispatch.Effects.Contains(BudgetExhausted)).IsTrue();
        refresh.TrySetCanceled(CancellationToken.None);
    }

    [Test, Timeout(10_000)]
    [Arguments(false)]
    [Arguments(true)]
    public async Task CredentialCallPastRecoveryBudgetFailsWhileCredentialIsPending(bool refresh, CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        Task? sharedCredential = null;
        CancellationToken sourceToken = default;
        var bearer = new TestBearer(
            refresh: refresh ? SpendBudget<UpstreamBearer?> : null,
            get: refresh ? null : SpendBudget<UpstreamBearer>);
        int sends = 0;
        using var dispatch = new DispatchFixture(clock, _ =>
        {
            sends++;
            return Task.FromResult(Response(HttpStatusCode.Unauthorized));
        });
        dispatch.StartRecovery();

        Task<UpstreamExchange> pending = dispatch.SendAsync(ct, bearer);
        await Assert.That(pending.IsCompleted).IsTrue();
        var failure = await Assert.ThrowsAsync<ProxyErrorException>(async () => (await pending).Dispose());
        await Assert.That(failure!.Error.HttpStatus).IsEqualTo(504);
        await Assert.That(failure.Error.Kind).IsEqualTo(ProxyErrorKind.LocalCapacity);
        await Assert.That(dispatch.Effects.Contains(BudgetExhausted)).IsTrue();
        await Assert.That(sharedCredential?.IsCompleted).IsFalse();
        await Assert.That(sourceToken.IsCancellationRequested).IsFalse();
        await Assert.That(sends).IsEqualTo(refresh ? 1 : 0);

        ValueTask<T> SpendBudget<T>(CancellationToken token)
        {
            sourceToken = token;
            clock.Advance(Budget + TimeSpan.FromMilliseconds(1));
            var credential = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            sharedCredential = credential.Task;
            return new ValueTask<T>(credential.Task);
        }
    }

    [Test, Timeout(10_000)]
    [Arguments(false)]
    [Arguments(true)]
    public async Task CredentialCallPastBothDeadlinesYieldsTheTotalDeadline(bool refresh, CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        var pendingCredential = new TaskCompletionSource<UpstreamBearer>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pendingRefresh = new TaskCompletionSource<UpstreamBearer?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var bearer = new TestBearer(
            refresh: refresh ? _ => SpendTotalDeadline(pendingRefresh.Task) : null,
            get: refresh ? null : _ => SpendTotalDeadline(pendingCredential.Task));
        int sends = 0;
        using var dispatch = new DispatchFixture(clock, _ =>
        {
            sends++;
            return Task.FromResult(Response(HttpStatusCode.Unauthorized));
        }, upstreamTimeout: Budget);
        dispatch.StartRecovery();
        using UpstreamTimeoutPolicy total = dispatch.Dispatcher.CreateTimeout(ct);

        // The credential call crosses the recovery budget and the request's total deadline at once:
        // the deadline is the 504 timeout, never the local capacity error that the budget implies.
        await Assert.ThrowsAsync<OperationCanceledException>(
            async () => (await dispatch.SendAsync(ct, bearer, timeout: total)).Dispose());
        await Assert.That(sends).IsEqualTo(refresh ? 1 : 0);
        await Assert.That(pendingCredential.Task.IsCompleted).IsFalse();
        await Assert.That(pendingRefresh.Task.IsCompleted).IsFalse();

        ValueTask<T> SpendTotalDeadline<T>(Task<T> pending)
        {
            clock.Advance(Budget + TimeSpan.FromMilliseconds(1));
            return new ValueTask<T>(pending);
        }
    }

    [Test, Timeout(10_000)]
    [Arguments(false)]
    [Arguments(true)]
    public async Task CanceledTotalDeadlineWinsOverRefreshBudgetTimeout(bool clientAbort, CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        var refreshStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refresh = new TaskCompletionSource<UpstreamBearer?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var bearer = new TestBearer(_ =>
        {
            refreshStarted.TrySetResult();
            return new ValueTask<UpstreamBearer?>(refresh.Task);
        });
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var dispatch = new DispatchFixture(clock, _ =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent(ErrorBody),
            }), upstreamTimeout: clientAbort ? TimeSpan.Zero : Budget + TimeSpan.FromMilliseconds(5));
        using UpstreamTimeoutPolicy? total = clientAbort
            ? null
            : dispatch.Dispatcher.CreateTimeout(cancellation.Token);
        dispatch.StartRecovery();

        // Run the dispatch under a posted continuation so the refresh timeout and the total
        // deadline cancellation are two observable steps instead of one inline continuation.
        SynchronizationContext? previous = SynchronizationContext.Current;
        using var pump = new ContinuationPump();
        Task<UpstreamExchange> pending;
        SynchronizationContext.SetSynchronizationContext(pump);
        try
        {
            pending = clientAbort
                ? dispatch.SendAsync(cancellation.Token, bearer)
                : dispatch.SendAsync(ct, bearer, timeout: total);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        await refreshStarted.Task.WaitAsync(ct);
        clock.Advance(Budget);
        await Assert.That(pending.IsCompleted).IsFalse();
        if (clientAbort)
        {
            cancellation.Cancel();
        }
        else
        {
            // Fire the real total-deadline timer (budget + 5 ms) instead of canceling by hand.
            clock.Advance(TimeSpan.FromMilliseconds(5));
        }

        await pump.RunUntilAsync(pending, ct);

        var canceled = await Assert.ThrowsAsync<OperationCanceledException>(async () => (await pending).Dispose());
        await Assert.That(canceled!.CancellationToken.IsCancellationRequested).IsTrue();
        refresh.TrySetCanceled(CancellationToken.None);
    }

    [Test, Timeout(10_000)]
    [Arguments(false, true, false)]
    [Arguments(false, true, true)]
    [Arguments(true, true, false)]
    [Arguments(true, false, false)]
    public async Task ConnectionResetYieldsToExpiredDeadlines(bool subMillisecond, bool expires, bool totalDeadlineExpires, CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        var reset = new HttpRequestException(HttpRequestError.ConnectionError, "connection reset",
            new SocketException((int)SocketError.ConnectionReset));
        TimeSpan remaining = subMillisecond ? TimeSpan.FromTicks(TimeSpan.TicksPerMillisecond / 2) : Budget;
        using var dispatch = new DispatchFixture(clock, _ =>
        {
            if (expires)
            {
                clock.Advance(remaining);
            }

            return Task.FromException<HttpResponseMessage>(reset);
        }, upstreamTimeout: totalDeadlineExpires ? Budget : 2 * Budget);
        dispatch.StartRecovery();
        dispatch.Recovery.PublicError = (429, "2");
        clock.Advance(Budget - remaining);

        if (!expires)
        {
            var failure = await Assert.ThrowsAsync<HttpRequestException>(async () => (await dispatch.SendAsync(ct)).Dispose());
            await Assert.That(ReferenceEquals(failure, reset)).IsTrue();
        }
        else if (totalDeadlineExpires)
        {
            await Assert.ThrowsAsync<OperationCanceledException>(async () => (await dispatch.SendAsync(ct)).Dispose());
        }
        else
        {
            var failure = await Assert.ThrowsAsync<ProxyErrorException>(async () => (await dispatch.SendAsync(ct)).Dispose());
            await Assert.That(failure!.Error.HttpStatus).IsEqualTo(429);
            await Assert.That(failure.Error.RetryAfter).IsEqualTo("2");
        }

        await Assert.That(dispatch.Effects.Contains(BudgetExhausted)).IsEqualTo(expires);
    }

    [Test, Timeout(10_000)]
    [Arguments(false)]
    [Arguments(true)]
    public async Task TransportCancellationAtRecoveryCutoffPreservesPriorOutcome(bool transportTimedOut, CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        var original = new TaskCanceledException("transport canceled", transportTimedOut ? new TimeoutException() : null);
        using var dispatch = new DispatchFixture(clock, _ =>
        {
            clock.Advance(Budget);
            return Task.FromException<HttpResponseMessage>(original);
        });
        dispatch.StartRecovery();

        var failure = await Assert.ThrowsAsync<ProxyErrorException>(async () => (await dispatch.SendAsync(ct)).Dispose());
        await Assert.That(failure!.Error.HttpStatus).IsEqualTo(504);
        await Assert.That(dispatch.Effects.Contains(BudgetExhausted)).IsTrue();
    }

    [Test, Timeout(10_000)]
    [Arguments(false)]
    [Arguments(true)]
    public async Task PriorEstablishmentFailureSurfacesWhenRetryReachesRecoveryCutoff(bool retryReturnsHeaders, CancellationToken ct)
    {
        var clock = new TimerClock();
        HttpRequestException first = Refused("first refusal");
        HttpRequestException latest = Refused("latest refusal");
        var secondFetch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pendingResponse = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        using var dispatch = new DispatchFixture(clock, _ =>
        {
            if (++calls == 1)
            {
                return Task.FromException<HttpResponseMessage>(first);
            }

            secondFetch.TrySetResult();
            return pendingResponse.Task.WaitAsync(ct);
        }, new UpstreamRecoveryOptions(2, Budget, Budget, jitter: static () => 0.5));

        Task<UpstreamExchange> pending = dispatch.SendAsync(ct);
        await clock.FirstTimer.WaitAsync(ct);
        clock.Advance(Budget / 2);
        await secondFetch.Task.WaitAsync(ct);
        clock.Advance(Budget / 2);
        if (retryReturnsHeaders)
        {
            pendingResponse.SetResult(Response(HttpStatusCode.OK));
        }
        else
        {
            pendingResponse.SetException(latest);
        }

        var failure = await Assert.ThrowsAsync<HttpRequestException>(async () => (await pending.WaitAsync(ct)).Dispose());
        await Assert.That(ReferenceEquals(failure, first)).IsTrue();
        await Assert.That(dispatch.Effects.Contains(BudgetExhausted)).IsTrue();
        await Assert.That(calls).IsEqualTo(2);
    }

    [Test, Timeout(10_000)]
    [Arguments(false)]
    [Arguments(true)]
    public async Task SuccessHeadersAtRecoveryCutoffAreRejectedButTotalDeadlineStillWins(bool totalDeadlineExpires, CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        // On the recovery-only path, the fetch timer is rounded up and is not yet canceled at the cutoff.
        TimeSpan remaining = totalDeadlineExpires ? Budget : TimeSpan.FromTicks(TimeSpan.TicksPerMillisecond / 2);
        using var dispatch = new DispatchFixture(clock, _ =>
        {
            clock.Advance(remaining);
            return Task.FromResult(Response(HttpStatusCode.OK));
        }, upstreamTimeout: totalDeadlineExpires ? Budget : 2 * Budget);
        dispatch.StartRecovery();
        clock.Advance(Budget - remaining);

        if (totalDeadlineExpires)
        {
            await Assert.ThrowsAsync<OperationCanceledException>(async () => (await dispatch.SendAsync(ct)).Dispose());
        }
        else
        {
            var failure = await Assert.ThrowsAsync<ProxyErrorException>(async () => (await dispatch.SendAsync(ct)).Dispose());
            await Assert.That(failure!.Error.HttpStatus).IsEqualTo(504);
        }

        await Assert.That(dispatch.Effects.Contains(BudgetExhausted)).IsTrue();
    }

    [Test, Timeout(10_000)]
    [Arguments(HttpStatusCode.BadRequest, false)]
    [Arguments(HttpStatusCode.TooManyRequests, false)]
    [Arguments(HttpStatusCode.Unauthorized, false)]
    [Arguments(HttpStatusCode.OK, true)]
    public async Task HeadersAtRecoveryCutoffDoNotReplacePriorRecoveryOutcome(HttpStatusCode status, bool fallback, CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        int refreshes = 0;
        var bearer = new TestBearer(_ =>
        {
            refreshes++;
            return ValueTask.FromResult<UpstreamBearer?>(null);
        });
        using var dispatch = new DispatchFixture(clock, _ =>
        {
            clock.Advance(Budget);
            return Task.FromResult(Response(status));
        });
        dispatch.StartRecovery();
        dispatch.Recovery.PublicError = fallback ? (529, "2") : (429, "2");

        var failure = await Assert.ThrowsAsync<ProxyErrorException>(async () => (await dispatch.SendAsync(ct, bearer, fallback)).Dispose());
        await Assert.That(failure!.Error.HttpStatus).IsEqualTo(fallback ? 504 : 429);
        await Assert.That(failure.Error.RetryAfter).IsEqualTo(fallback ? null : "2");
        await Assert.That(dispatch.Effects.Contains(BudgetExhausted)).IsTrue();
        await Assert.That(dispatch.Recovery.RetryCount).IsEqualTo(0);
        await Assert.That(refreshes).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    [Arguments(1, "30", false)]
    [Arguments(0, "1", true)]
    public async Task ServerDelayDoesNotFitOnlyWhenRetryAllowanceRemains(int retriesUsed, string retryAfter, bool exhaustedBudget, CancellationToken ct)
    {
        var clock = new TimerClock();
        int sends = 0;
        using var dispatch = new DispatchFixture(clock, _ =>
        {
            sends++;
            HttpResponseMessage response = Response(HttpStatusCode.TooManyRequests);
            response.Headers.TryAddWithoutValidation("retry-after", retryAfter);

            return Task.FromResult(response);
        }, new UpstreamRecoveryOptions(1, Budget, Budget, jitter: static () => 1));
        dispatch.Recovery.RetryCount = retriesUsed;

        var failure = await Assert.ThrowsAsync<UpstreamFailureException>(async () => (await dispatch.SendAsync(ct)).Dispose());
        await Assert.That(failure!.StatusCode).IsEqualTo(429);
        await Assert.That(failure.RetryAfter).IsEqualTo(retryAfter);
        await Assert.That(failure.Body).IsEqualTo(ErrorBody);

        await Assert.That(dispatch.Effects.Contains(BudgetExhausted)).IsEqualTo(exhaustedBudget);
        await Assert.That(dispatch.Recovery.RetryCount).IsEqualTo(retriesUsed);
        await Assert.That(sends).IsEqualTo(1);
        await Assert.That(clock.TimerCount).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task LocalBackoffEqualToRemainingBudgetWaitsUntilTheDeadlineAndSkipsTheRetry(CancellationToken ct)
    {
        var clock = new TimerClock();
        int sends = 0;
        using var dispatch = new DispatchFixture(clock, _ =>
        {
            sends++;
            return Task.FromResult(Response((HttpStatusCode)529));
        }, new UpstreamRecoveryOptions(1, Budget, Budget, jitter: static () => 1), upstreamTimeout: Budget - TimeSpan.FromMilliseconds(1));
        dispatch.StartRecovery();
        using UpstreamTimeoutPolicy total = dispatch.Dispatcher.CreateTimeout(ct);

        Task<UpstreamExchange> pending = dispatch.SendAsync(ct, timeout: total);
        // The jittered backoff equals the remaining recovery budget: equality waits the delay out
        // instead of failing at once, so no local 529 is thrown while the budget still stands.
        await Assert.That(pending.IsCompleted).IsFalse();
        await clock.FirstTimer.WaitAsync(ct);
        await Assert.That(pending.IsCompleted).IsFalse();

        // The request's absolute deadline ends the dispatch mid-wait: the caller sees the timeout,
        // so the overload fallback is never posted before the deadline.
        clock.Advance(Budget);
        await Assert.ThrowsAsync<OperationCanceledException>(async () => (await pending.WaitAsync(ct)).Dispose());
        await Assert.That(sends).IsEqualTo(1);
        await Assert.That(dispatch.Recovery.FallbackFetchStarted).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ConnectionBackoffEqualToRemainingBudgetWaitsUntilTheDeadline(CancellationToken ct)
    {
        var clock = new TimerClock();
        HttpRequestException original = Refused("refusal at start of recovery");
        using var dispatch = new DispatchFixture(clock, _ => Task.FromException<HttpResponseMessage>(original),
            new UpstreamRecoveryOptions(1, Budget, Budget, jitter: static () => 1));

        Task<UpstreamExchange> pending = dispatch.SendAsync(ct);
        // Equality is not an overshoot: the retry timer is armed for the deadline itself rather
        // than a premature fallback-eligible local error.
        await clock.FirstTimer.WaitAsync(ct);
        await Assert.That(pending.IsCompleted).IsFalse();
        clock.Advance(Budget);

        var failure = await Assert.ThrowsAsync<HttpRequestException>(async () => (await pending.WaitAsync(ct)).Dispose());
        await Assert.That(ReferenceEquals(failure, original)).IsTrue();
        await Assert.That(dispatch.Effects.Contains(BudgetExhausted)).IsTrue();
        await Assert.That(dispatch.Recovery.RetryCount).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task MissingReplacementPreservesUnauthorizedBodyWithoutHoldingLeaseDuringRefresh(CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        using var admission = new UpstreamAdmissionQueue(clock, concurrency: 1);
        var content = new ObservedErrorContent(admission);
        int refreshes = 0;
        var bearer = new TestBearer(_ =>
        {
            refreshes++;
            if (content.ActiveAtRead is not null || content.ActiveAtDispose is not null || admission.Snapshot().Active != 0)
            {
                throw new InvalidOperationException("Refresh must start after lease release and before reading or disposing the response.");
            }

            return ValueTask.FromResult<UpstreamBearer?>(null);
        });
        using var dispatch = new DispatchFixture(clock, _ => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = content }), admission: admission);

        var failure = await Assert.ThrowsAsync<UpstreamFailureException>(async () => (await dispatch.SendAsync(ct, bearer)).Dispose());
        await Assert.That(failure!.StatusCode).IsEqualTo(401);
        await Assert.That(failure.Body).IsEqualTo(ErrorBody);
        await Assert.That(content.ActiveAtRead).IsEqualTo(0);
        await Assert.That(content.ActiveAtDispose).IsEqualTo(0);
        await Assert.That(refreshes).IsEqualTo(1);
        await Assert.That(dispatch.Recovery.RetryCount).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task StalledUnauthorizedBodyDoesNotBlockRefreshOrQueuedAdmission(CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        using var admission = new UpstreamAdmissionQueue(clock, concurrency: 1);
        var bodyGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var content = new ObservedErrorContent(admission, bodyGate.Task);
        var headers = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refresh = new TaskCompletionSource<UpstreamBearer?>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        using var dispatch = new DispatchFixture(clock, token => Interlocked.Increment(ref calls) switch
        {
            1 => headers.Task.WaitAsync(token),
            2 => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("queued") }),
            3 => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("replayed") }),
            _ => throw new InvalidOperationException("Unexpected upstream send."),
        }, admission: admission);
        var bearer = new TestBearer(token =>
        {
            refreshStarted.SetResult();
            return new ValueTask<UpstreamBearer?>(refresh.Task.WaitAsync(token));
        });

        Task<UpstreamExchange> original = dispatch.SendAsync(ct, bearer);
        Task<UpstreamExchange> queued = dispatch.SendAsync(ct, recovery: new UpstreamRecoveryRecord(null, 1, null));
        try
        {
            await Assert.That(admission.Snapshot().Pending).IsEqualTo(1);
            headers.SetResult(new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = content });
            Task first = await Task.WhenAny(refreshStarted.Task, content.ReadStarted).WaitAsync(ct);
            await Assert.That(ReferenceEquals(first, refreshStarted.Task)).IsTrue();
            await Assert.That(admission.Snapshot().Pending).IsEqualTo(0);
            using (UpstreamExchange exchange = await queued.WaitAsync(ct))
            {
                await Assert.That(await exchange.Response.Content.ReadAsStringAsync(exchange.Token)).IsEqualTo("queued");
            }

            refresh.SetResult(TestBearer.Replacement);
            using UpstreamExchange replay = await original.WaitAsync(ct);
            await Assert.That(await replay.Response.Content.ReadAsStringAsync(replay.Token)).IsEqualTo("replayed");
            await Assert.That(content.ReadStarted.IsCompleted).IsFalse();
            await Assert.That(content.ActiveAtDispose.HasValue).IsTrue();
            await Assert.That(dispatch.Recovery.RetryCount).IsEqualTo(0);
            await Assert.That(calls).IsEqualTo(3);
        }
        finally
        {
            bodyGate.TrySetResult();
            refresh.TrySetCanceled(CancellationToken.None);
        }
    }

    [Test, Timeout(10_000)]
    public async Task SuccessfulRefreshAtRateLimitRecoveryCutoffDoesNotResend(CancellationToken ct)
    {
        var clock = new TimerClock();
        int calls = 0;
        using var dispatch = new DispatchFixture(clock, _ =>
        {
            if (++calls == 1)
            {
                HttpResponseMessage limited = Response(HttpStatusCode.TooManyRequests);
                limited.Headers.TryAddWithoutValidation("retry-after", "0.5");
                return Task.FromResult(limited);
            }

            return Task.FromResult(Response(HttpStatusCode.Unauthorized));
        }, new UpstreamRecoveryOptions(1, Budget));
        var bearer = new TestBearer(_ =>
        {
            clock.Advance(Budget / 2);
            return ValueTask.FromResult<UpstreamBearer?>(TestBearer.Replacement);
        });

        Task<UpstreamExchange> pending = dispatch.SendAsync(ct, bearer);
        await clock.FirstTimer.WaitAsync(ct);
        clock.Advance(Budget / 2);

        var failure = await Assert.ThrowsAsync<ProxyErrorException>(async () => (await pending.WaitAsync(ct)).Dispose());
        await Assert.That(failure!.Error.HttpStatus).IsEqualTo(429);
        await Assert.That(failure.Error.RetryAfter).IsEqualTo("0.5");
        await Assert.That(dispatch.Effects.Contains(BudgetExhausted)).IsTrue();
        await Assert.That(dispatch.Recovery.RetryCount).IsEqualTo(1);
        await Assert.That(calls).IsEqualTo(2);
    }

    [Test, Timeout(10_000)]
    public async Task RefreshWaitingPastRecoveryBudgetFailsWithoutCancellingSharedRefresh(CancellationToken ct)
    {
        var clock = new TimerClock();
        using var admission = new UpstreamAdmissionQueue(clock, concurrency: 1);
        var refresh = new TaskCompletionSource<UpstreamBearer?>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken refreshToken = default;
        var bearer = new TestBearer(token =>
        {
            refreshToken = token;
            return new ValueTask<UpstreamBearer?>(refresh.Task);
        });
        using var dispatch = new DispatchFixture(clock, _ =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent(ErrorBody),
            }), admission: admission);
        dispatch.StartRecovery();

        Task<UpstreamExchange> pending = dispatch.SendAsync(ct, bearer);
        await clock.FirstTimer.WaitAsync(ct);
        await Assert.That(admission.Snapshot().Active).IsEqualTo(0);
        clock.Advance(Budget);

        var failure = await Assert.ThrowsAsync<ProxyErrorException>(async () => (await pending.WaitAsync(ct)).Dispose());
        await Assert.That(failure!.Error.HttpStatus).IsEqualTo(504);
        await Assert.That(dispatch.Effects.Contains(BudgetExhausted)).IsTrue();
        await Assert.That(dispatch.Recovery.RetryCount).IsEqualTo(0);
        await Assert.That(refreshToken.IsCancellationRequested).IsFalse();
        await Assert.That(refresh.Task.IsCompleted).IsFalse();
        refresh.TrySetCanceled(CancellationToken.None);
    }

    [Test, Timeout(10_000)]
    public async Task RefreshReturningNullAfterRecoveryBudgetExpiresFailsWithBudgetError(CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        using var admission = new UpstreamAdmissionQueue(clock, concurrency: 1);
        var bearer = new TestBearer(_ =>
        {
            clock.Advance(Budget);
            return ValueTask.FromResult<UpstreamBearer?>(null);
        });
        using var dispatch = new DispatchFixture(clock, _ =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent(ErrorBody),
            }), admission: admission);
        dispatch.StartRecovery();

        var failure = await Assert.ThrowsAsync<ProxyErrorException>(
            async () => (await dispatch.SendAsync(ct, bearer)).Dispose());
        await Assert.That(failure!.Error.HttpStatus).IsEqualTo(504);
        await Assert.That(failure.Error.Kind).IsEqualTo(ProxyErrorKind.LocalCapacity);
        await Assert.That(dispatch.Effects.Contains(BudgetExhausted)).IsTrue();
        await Assert.That(admission.Snapshot().Active).IsEqualTo(0);
    }
    private static HttpRequestException Refused(string message) =>
        new(HttpRequestError.ConnectionError, message, new SocketException((int)SocketError.ConnectionRefused));

    internal static HttpResponseMessage Response(HttpStatusCode status) => new(status) { Content = new StringContent(ErrorBody) };

    internal sealed class DispatchFixture : IHttpClientFactory, IDisposable
    {
        private readonly FakeTimeProvider _clock;
        private readonly HttpClient _client;
        private readonly UpstreamDispatcher _dispatcher;

        public DispatchFixture(FakeTimeProvider clock, Func<CancellationToken, Task<HttpResponseMessage>> send,
            UpstreamRecoveryOptions? recovery = null, TimeSpan upstreamTimeout = default,
            UpstreamAdmissionQueue? admission = null, ILogger<UpstreamDispatcher>? logger = null)
        {
            _clock = clock;
            _client = new HttpClient(new Handler(send)) { Timeout = Timeout.InfiniteTimeSpan };
            _dispatcher = new UpstreamDispatcher(this, CopilotHeaders.FallbackEditorVersion, clock, admission,
                recovery, upstreamTimeout, logger);
            Recovery = _dispatcher.CreateRecovery(null, Effects);
        }

        public List<string> Effects { get; } = [];
        public UpstreamRecoveryRecord Recovery { get; }
        public UpstreamDispatcher Dispatcher => _dispatcher;

        public void StartRecovery()
        {
            long now = _clock.GetTimestamp();
            Recovery.Start(now, now + _clock.TimestampFrequency);
        }

        public Task<UpstreamExchange> SendAsync(CancellationToken ct, TestBearer? bearer = null, bool fallback = false,
            UpstreamRecoveryRecord? recovery = null, UpstreamTimeoutPolicy? timeout = null, string path = "/test",
            string? model = null, bool offerModelCooldown = false) =>
            _dispatcher.SendAsync(new UpstreamAttempt(bearer ?? new TestBearer(), HttpMethod.Get, path,
                null, null, UpstreamRetryClass.EffectFree, model, recovery ?? Recovery, timeout,
                FallbackAttempt: fallback, OfferLocalModelCooldown: offerModelCooldown), ct);

        public HttpClient CreateClient(string name) => _client;

        public void Dispose() => _client.Dispose();
    }

    private sealed class Handler(Func<CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(cancellationToken);
    }

    internal sealed class TestBearer(
        Func<CancellationToken, ValueTask<UpstreamBearer?>>? refresh = null,
        Func<CancellationToken, ValueTask<UpstreamBearer>>? get = null) : IUpstreamBearerSource
    {
        private static readonly Uri ApiBase = new("http://127.0.0.1/");
        public static UpstreamBearer Replacement { get; } = new(ApiBase, "refreshed-bearer", DateTimeOffset.MaxValue);
        public string CurrentToken => "test-bearer";

        public ValueTask<UpstreamBearer> GetBearerAsync(CancellationToken cancellationToken) =>
            get?.Invoke(cancellationToken)
            ?? ValueTask.FromResult(new UpstreamBearer(ApiBase, CurrentToken, DateTimeOffset.MaxValue));

        public ValueTask<UpstreamBearer?> RefreshAfterUnauthorizedAsync(CancellationToken cancellationToken) =>
            refresh?.Invoke(cancellationToken) ?? ValueTask.FromResult<UpstreamBearer?>(null);
    }

    private sealed class ObservedErrorContent(UpstreamAdmissionQueue admission, Task? bodyGate = null) : HttpContent
    {
        private readonly byte[] _body = Encoding.UTF8.GetBytes(ErrorBody);
        private readonly TaskCompletionSource _readStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task ReadStarted => _readStarted.Task;
        public int? ActiveAtRead { get; private set; }
        public int? ActiveAtDispose { get; private set; }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            ActiveAtRead = admission.Snapshot().Active;
            _readStarted.TrySetResult();
            if (bodyGate is not null)
            {
                await bodyGate;
            }

            await stream.WriteAsync(_body);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = _body.Length;
            return true;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ActiveAtDispose ??= admission.Snapshot().Active;
            }

            base.Dispose(disposing);
        }
    }

    internal sealed class TimerClock : FakeTimeProvider
    {
        private readonly TaskCompletionSource _firstTimer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task FirstTimer => _firstTimer.Task;
        public int TimerCount { get; private set; }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ITimer timer = base.CreateTimer(callback, state, dueTime, period);
            TimerCount++;
            _firstTimer.TrySetResult();
            return timer;
        }
    }

    private sealed class ContinuationPump : SynchronizationContext, IDisposable
    {
        private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _queue = new();
        private readonly SemaphoreSlim _posted = new(0);

        public override void Post(SendOrPostCallback d, object? state)
        {
            _queue.Enqueue((d, state));
            _posted.Release();
        }

        public async Task RunUntilAsync(Task task, CancellationToken cancellationToken)
        {
            while (!task.IsCompleted)
            {
                await _posted.WaitAsync(cancellationToken);
                if (!_queue.TryDequeue(out (SendOrPostCallback Callback, object? State) item))
                {
                    continue;
                }

                SynchronizationContext? outer = Current;
                SetSynchronizationContext(this);
                try
                {
                    item.Callback(item.State);
                }
                finally
                {
                    SetSynchronizationContext(outer);
                }
            }
        }

        public void Dispose() => _posted.Dispose();
    }
}
