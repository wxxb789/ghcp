using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.UpstreamAdmission;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Features.UpstreamRecovery;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.UpstreamCredentials;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.CodecTests;

public sealed class UpstreamDispatcherBoundaryTests
{
    private const string ErrorBody = """{"error":{"message":"upstream response","type":"fixture_error"}}""";
    private const string BudgetExhausted = "recovery.budget_exhausted";
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(1);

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
    [Arguments(HttpRequestError.SecureConnectionError)]
    [Arguments(HttpRequestError.Unknown)]
    public async Task NonretryableTransportFailureIsNotReplacedAtRecoveryCutoff(HttpRequestError kind, CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        var original = new HttpRequestException(kind, "nonretryable failure",
            kind == HttpRequestError.SecureConnectionError ? new AuthenticationException("certificate rejected") : null);
        using var dispatch = new DispatchFixture(clock, _ =>
        {
            clock.Advance(Budget);
            return Task.FromException<HttpResponseMessage>(original);
        });
        dispatch.StartRecovery();

        var failure = await Assert.ThrowsAsync<HttpRequestException>(async () => (await dispatch.SendAsync(ct)).Dispose());
        await Assert.That(ReferenceEquals(failure, original)).IsTrue();
        await Assert.That(dispatch.Effects.Contains(BudgetExhausted)).IsFalse();
    }

    [Test, Timeout(10_000)]
    [Arguments(false)]
    [Arguments(true)]
    public async Task IndependentTransportCancellationAtRecoveryCutoffIsNotRecoveryCancellation(bool transportTimedOut, CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        var original = new TaskCanceledException("transport canceled", transportTimedOut ? new TimeoutException() : null);
        using var dispatch = new DispatchFixture(clock, _ =>
        {
            clock.Advance(Budget);
            return Task.FromException<HttpResponseMessage>(original);
        });
        dispatch.StartRecovery();

        var failure = await Assert.ThrowsAsync<TaskCanceledException>(async () => (await dispatch.SendAsync(ct)).Dispose());
        await Assert.That(ReferenceEquals(failure!.GetBaseException(), original.GetBaseException())).IsTrue();
        await Assert.That(dispatch.Effects.Contains(BudgetExhausted)).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task LatestEstablishmentFailureSurfacesWhenBudgetExpiresBeforeAnotherRetry(CancellationToken ct)
    {
        var clock = new TimerClock();
        HttpRequestException first = Refused("first refusal");
        HttpRequestException latest = Refused("latest refusal");
        var secondFetch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pendingFailure = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        using var dispatch = new DispatchFixture(clock, _ =>
        {
            if (++calls == 1)
            {
                return Task.FromException<HttpResponseMessage>(first);
            }

            secondFetch.TrySetResult();
            return pendingFailure.Task.WaitAsync(ct);
        }, new UpstreamRecoveryOptions(2, Budget, Budget, jitter: static () => 0.5));

        Task<UpstreamExchange> pending = dispatch.SendAsync(ct);
        await clock.FirstTimer.WaitAsync(ct);
        clock.Advance(Budget / 2);
        await secondFetch.Task.WaitAsync(ct);
        clock.Advance(Budget / 2);
        pendingFailure.SetException(latest);
        var failure = await Assert.ThrowsAsync<HttpRequestException>(async () => (await pending.WaitAsync(ct)).Dispose());
        await Assert.That(ReferenceEquals(failure, latest)).IsTrue();
        await Assert.That(dispatch.Effects.Contains(BudgetExhausted)).IsTrue();
        await Assert.That(calls).IsEqualTo(2);
    }

    [Test, Timeout(10_000)]
    [Arguments(false)]
    [Arguments(true)]
    public async Task RecoveryCutoffAllowsSuccessButTotalDeadlineStillWins(bool totalDeadlineExpires, CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        using var dispatch = new DispatchFixture(clock, _ =>
        {
            clock.Advance(Budget);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("committed") });
        }, upstreamTimeout: totalDeadlineExpires ? Budget : 2 * Budget);
        dispatch.StartRecovery();

        if (totalDeadlineExpires)
        {
            await Assert.ThrowsAsync<OperationCanceledException>(async () => (await dispatch.SendAsync(ct)).Dispose());
        }
        else
        {
            using UpstreamExchange exchange = await dispatch.SendAsync(ct);
            await Assert.That(await exchange.Response.Content.ReadAsStringAsync(exchange.Token)).IsEqualTo("committed");
            await Assert.That(dispatch.Effects.Contains(BudgetExhausted)).IsFalse();
        }
    }

    [Test, Timeout(10_000)]
    [Arguments(HttpStatusCode.BadRequest, false)]
    [Arguments(HttpStatusCode.ServiceUnavailable, true)]
    public async Task NonSuccessHeadersAtRecoveryCutoffPreserveStatusAndBody(HttpStatusCode status, bool replayWouldOtherwiseBeAllowed, CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        using var dispatch = new DispatchFixture(clock, _ =>
        {
            clock.Advance(Budget);
            return Task.FromResult(Response(status));
        });
        dispatch.StartRecovery();

        var failure = await Assert.ThrowsAsync<UpstreamFailureException>(async () => (await dispatch.SendAsync(ct)).Dispose());
        await Assert.That(failure!.StatusCode).IsEqualTo((int)status);
        await Assert.That(failure.Body).IsEqualTo(ErrorBody);
        await Assert.That(dispatch.Effects.Contains(BudgetExhausted)).IsEqualTo(replayWouldOtherwiseBeAllowed);
        await Assert.That(dispatch.Recovery.RetryCount).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    [Arguments(1, "30", false)]
    [Arguments(0, "1", true)]
    [Arguments(0, null, true)]
    public async Task DelayDoesNotFitOnlyWhenRetryAllowanceRemains(int retriesUsed, string? retryAfter, bool exhaustedBudget, CancellationToken ct)
    {
        var clock = new TimerClock();
        using var dispatch = new DispatchFixture(clock, _ =>
        {
            HttpResponseMessage response = Response(HttpStatusCode.TooManyRequests);
            if (retryAfter is not null)
            {
                response.Headers.TryAddWithoutValidation("retry-after", retryAfter);
            }

            return Task.FromResult(response);
        }, new UpstreamRecoveryOptions(1, Budget, Budget, jitter: static () => 1));
        dispatch.Recovery.RetryCount = retriesUsed;

        var failure = await Assert.ThrowsAsync<UpstreamFailureException>(async () => (await dispatch.SendAsync(ct)).Dispose());
        await Assert.That(failure!.RetryAfter).IsEqualTo(retryAfter ?? "1");
        await Assert.That(failure.Body).IsEqualTo(ErrorBody);
        await Assert.That(dispatch.Effects.Contains(BudgetExhausted)).IsEqualTo(exhaustedBudget);
        await Assert.That(dispatch.Recovery.RetryCount).IsEqualTo(retriesUsed);
        await Assert.That(clock.TimerCount).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task ConnectionBackoffEqualToRemainingBudgetDoesNotInstallTimer(CancellationToken ct)
    {
        var clock = new TimerClock();
        HttpRequestException original = Refused("refusal at start of recovery");
        using var dispatch = new DispatchFixture(clock, _ => Task.FromException<HttpResponseMessage>(original),
            new UpstreamRecoveryOptions(1, Budget, Budget, jitter: static () => 1));

        Task<UpstreamExchange> pending = dispatch.SendAsync(ct);
        await Assert.That(clock.TimerCount).IsEqualTo(0);
        var failure = await Assert.ThrowsAsync<HttpRequestException>(async () => (await pending.WaitAsync(ct)).Dispose());
        await Assert.That(ReferenceEquals(failure, original)).IsTrue();
        await Assert.That(dispatch.Effects.Contains(BudgetExhausted)).IsTrue();
        await Assert.That(dispatch.Recovery.RetryCount).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task UnauthorizedIsReadAndDisposedUnderLeaseBeforeRefreshAndBodySurvivesMissingReplacement(CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        using var admission = new UpstreamAdmissionQueue(clock, concurrency: 1);
        var content = new ObservedErrorContent(admission);
        int refreshes = 0;
        var bearer = new TestBearer(() =>
        {
            refreshes++;
            if (content.ActiveAtDispose is null || admission.Snapshot().Active != 0)
            {
                throw new InvalidOperationException("Refresh began before disposal and lease release.");
            }
        });
        using var dispatch = new DispatchFixture(clock, _ => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = content }), admission: admission);

        var failure = await Assert.ThrowsAsync<UpstreamFailureException>(async () => (await dispatch.SendAsync(ct, bearer)).Dispose());
        await Assert.That(failure!.StatusCode).IsEqualTo(401);
        await Assert.That(failure.Body).IsEqualTo(ErrorBody);
        await Assert.That(content.ActiveAtRead).IsEqualTo(1);
        await Assert.That(content.ActiveAtDispose).IsEqualTo(1);
        await Assert.That(refreshes).IsEqualTo(1);
        await Assert.That(dispatch.Recovery.RetryCount).IsEqualTo(0);
    }

    private static HttpRequestException Refused(string message) =>
        new(HttpRequestError.ConnectionError, message, new SocketException((int)SocketError.ConnectionRefused));

    private static HttpResponseMessage Response(HttpStatusCode status) => new(status) { Content = new StringContent(ErrorBody) };

    private sealed class DispatchFixture : IHttpClientFactory, IDisposable
    {
        private readonly FakeTimeProvider _clock;
        private readonly HttpClient _client;
        private readonly UpstreamDispatcher _dispatcher;

        public DispatchFixture(FakeTimeProvider clock, Func<CancellationToken, Task<HttpResponseMessage>> send,
            UpstreamRecoveryOptions? recovery = null, TimeSpan upstreamTimeout = default, UpstreamAdmissionQueue? admission = null)
        {
            _clock = clock;
            _client = new HttpClient(new Handler(send)) { Timeout = Timeout.InfiniteTimeSpan };
            _dispatcher = new UpstreamDispatcher(this, CopilotHeaders.FallbackEditorVersion, clock, admission,
                recovery, upstreamTimeout);
            Recovery = _dispatcher.CreateRecovery(null, Effects);
        }

        public List<string> Effects { get; } = [];
        public UpstreamRecoveryRecord Recovery { get; }

        public void StartRecovery()
        {
            long now = _clock.GetTimestamp();
            Recovery.Start(now, now + _clock.TimestampFrequency);
        }

        public Task<UpstreamExchange> SendAsync(CancellationToken ct, TestBearer? bearer = null) =>
            _dispatcher.SendAsync(new UpstreamAttempt(bearer ?? new TestBearer(), HttpMethod.Get, "/test",
                null, null, UpstreamRetryClass.EffectFree, Recovery: Recovery), ct);

        public HttpClient CreateClient(string name) => _client;

        public void Dispose() => _client.Dispose();
    }

    private sealed class Handler(Func<CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(cancellationToken);
    }

    private sealed class TestBearer(Action? refresh = null) : IUpstreamBearerSource
    {
        public string CurrentToken => "test-bearer";

        public ValueTask<UpstreamBearer> GetBearerAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(new UpstreamBearer(new Uri("http://127.0.0.1/"), CurrentToken, DateTimeOffset.MaxValue));

        public ValueTask<UpstreamBearer?> RefreshAfterUnauthorizedAsync(CancellationToken cancellationToken)
        {
            refresh?.Invoke();
            return ValueTask.FromResult<UpstreamBearer?>(null);
        }
    }

    private sealed class ObservedErrorContent(UpstreamAdmissionQueue admission) : HttpContent
    {
        private readonly byte[] _body = Encoding.UTF8.GetBytes(ErrorBody);
        public int? ActiveAtRead { get; private set; }
        public int? ActiveAtDispose { get; private set; }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            ActiveAtRead = admission.Snapshot().Active;
            return stream.WriteAsync(_body).AsTask();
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

    private sealed class TimerClock : FakeTimeProvider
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
}
