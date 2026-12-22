using System.Net;
using System.Net.Sockets;
using Ghcp.Features.UpstreamAdmission;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Features.UpstreamRecovery;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.UpstreamCredentials;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Fixture = Ghcp.CodecTests.UpstreamDispatcherBoundaryTests.DispatchFixture;
using TestBearer = Ghcp.CodecTests.UpstreamDispatcherBoundaryTests.TestBearer;
using TimerClock = Ghcp.CodecTests.UpstreamDispatcherBoundaryTests.TimerClock;

namespace Ghcp.CodecTests;

public sealed class UpstreamDispatchRecoveryBoundaryTests
{
    private static readonly TimeSpan Budget = UpstreamDispatcherBoundaryTests.Budget;
    private const string BudgetExhausted = UpstreamDispatcherBoundaryTests.BudgetExhausted;

    [Test, Timeout(10_000)]
    public async Task BearerAcquisitionIsBoundedByTheRecoveryBudget(CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pendingBearer = new TaskCompletionSource<UpstreamBearer>(TaskCreationOptions.RunContinuationsAsynchronously);
        var bearer = new TestBearer(get: _ =>
        {
            started.TrySetResult();
            return new ValueTask<UpstreamBearer>(pendingBearer.Task);
        });
        int sends = 0;
        using var dispatch = new Fixture(clock, _ =>
        {
            sends++;
            return Task.FromResult(UpstreamDispatcherBoundaryTests.Response(HttpStatusCode.OK));
        });
        dispatch.StartRecovery();
        dispatch.Recovery.PublicError = (429, "2");

        Task<UpstreamExchange> pending = dispatch.SendAsync(ct, bearer);
        await started.Task.WaitAsync(ct);
        clock.Advance(Budget);

        var failure = await Assert.ThrowsAsync<ProxyErrorException>(async () => (await pending.WaitAsync(ct)).Dispose());
        await Assert.That(failure!.Error.HttpStatus).IsEqualTo(429);
        await Assert.That(failure.Error.RetryAfter).IsEqualTo("2");
        await Assert.That(dispatch.Effects.Contains(BudgetExhausted)).IsTrue();
        await Assert.That(sends).IsEqualTo(0);
        pendingBearer.TrySetCanceled(CancellationToken.None);
    }

    [Test, Timeout(10_000)]
    public async Task ExpiredBudgetBeforeTheFallbackSendPreservesTheSourceError(CancellationToken ct)
    {
        var clock = new AdvancingOnTimerClock();
        int sends = 0;
        using var dispatch = new Fixture(clock, _ =>
        {
            sends++;
            return Task.FromResult(UpstreamDispatcherBoundaryTests.Response(HttpStatusCode.OK));
        });
        dispatch.StartRecovery();
        dispatch.Recovery.PublicError = (529, "2");
        TimeSpan halfMillisecond = TimeSpan.FromTicks(TimeSpan.TicksPerMillisecond / 2);
        clock.Advance(Budget - halfMillisecond);
        clock.OnTimer = () => clock.Advance(halfMillisecond);

        var failure = await Assert.ThrowsAsync<TerminalCapacityException>(
            async () => (await dispatch.SendAsync(ct, fallback: true)).Dispose());
        var source = (ProxyErrorException)failure!.InnerException!;
        await Assert.That(source.Error.HttpStatus).IsEqualTo(529);
        await Assert.That(source.Error.RetryAfter).IsEqualTo("2");
        await Assert.That(dispatch.Recovery.FallbackFetchStarted).IsFalse();
        await Assert.That(dispatch.Effects.Contains(BudgetExhausted)).IsTrue();
        await Assert.That(sends).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task CorruptCompressedErrorBodyKeepsTheUpstreamStatus(CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        using var dispatch = new Fixture(clock, _ => Task.FromResult(
            new HttpResponseMessage((HttpStatusCode)529) { Content = new CorruptContent() }),
            new UpstreamRecoveryOptions(0, Budget, Budget));

        var failure = await Assert.ThrowsAsync<TerminalCapacityException>(
            async () => (await dispatch.SendAsync(ct)).Dispose());
        var upstream = (UpstreamFailureException)failure!.InnerException!;
        await Assert.That(upstream.StatusCode).IsEqualTo(529);
        await Assert.That(upstream.Body.Contains("overloaded_error", StringComparison.Ordinal)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task SocketExceptionReadingErrorBodyPreservesTerminal529(CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        var body = new SocketFaultStream();
        using var dispatch = new Fixture(clock, _ =>
        {
            var response = new HttpResponseMessage((HttpStatusCode)529) { Content = new StreamContent(body) };
            response.Headers.TryAddWithoutValidation("retry-after", "2");
            return Task.FromResult(response);
        }, new UpstreamRecoveryOptions(0, Budget, Budget));

        var failure = await Assert.ThrowsAsync<TerminalCapacityException>(
            async () => (await dispatch.SendAsync(ct)).Dispose());
        var upstream = (UpstreamFailureException)failure!.InnerException!;
        await Assert.That(body.ReadAttempted).IsTrue();
        await Assert.That(upstream.StatusCode).IsEqualTo(529);
        await Assert.That(upstream.RetryAfter).IsEqualTo("2");
        await Assert.That(failure.IsTerminalCapacity529).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task RetryWarningRedactsTheResponsesResourceId(CancellationToken ct)
    {
        var clock = new TimerClock();
        var logger = new RecordingLogger();
        int calls = 0;
        using var dispatch = new Fixture(clock, _ =>
        {
            if (++calls == 1)
            {
                HttpResponseMessage limited = UpstreamDispatcherBoundaryTests.Response(HttpStatusCode.TooManyRequests);
                limited.Headers.TryAddWithoutValidation("retry-after", "0");
                return Task.FromResult(limited);
            }

            return Task.FromResult(UpstreamDispatcherBoundaryTests.Response(HttpStatusCode.OK));
        }, new UpstreamRecoveryOptions(1, Budget, Budget, jitter: static () => 0.5), logger: logger);

        Task<UpstreamExchange> pending = dispatch.SendAsync(ct, path: "/responses/resp_secret_123");
        clock.Advance(TimeSpan.Zero);
        using UpstreamExchange exchange = await pending.WaitAsync(ct);

        await Assert.That(logger.Messages.Any(static message => message.Contains("/responses/{id}", StringComparison.Ordinal)))
            .IsTrue();
        await Assert.That(logger.Messages.Any(static message => message.Contains("resp_secret_123", StringComparison.Ordinal)))
            .IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RetryWarningKeepsTheFixedInputTokensPath(CancellationToken ct)
    {
        var clock = new TimerClock();
        var logger = new RecordingLogger();
        int calls = 0;
        using var dispatch = new Fixture(clock, _ =>
        {
            if (++calls == 1)
            {
                HttpResponseMessage limited = UpstreamDispatcherBoundaryTests.Response(HttpStatusCode.TooManyRequests);
                limited.Headers.TryAddWithoutValidation("retry-after", "0");
                return Task.FromResult(limited);
            }

            return Task.FromResult(UpstreamDispatcherBoundaryTests.Response(HttpStatusCode.OK));
        }, new UpstreamRecoveryOptions(1, Budget, Budget, jitter: static () => 0.5), logger: logger);

        Task<UpstreamExchange> pending = dispatch.Dispatcher.SendAsync(
            new UpstreamAttempt(new TestBearer(), HttpMethod.Post, "/responses/input_tokens", null, null,
                UpstreamRetryClass.EffectFree, Recovery: dispatch.Recovery), ct);
        clock.Advance(TimeSpan.Zero);
        using UpstreamExchange exchange = await pending.WaitAsync(ct);

        // Token counting is a fixed route: only a caller-supplied Responses ID gets redacted.
        RecordingLogger.RetryRecord entry = logger.Entries.Single();
        await Assert.That(entry.EventId.Name).IsEqualTo("UpstreamRetry");
        await Assert.That(entry.Path).IsEqualTo("/responses/input_tokens");
        await Assert.That(entry.Message).IsEqualTo(
            "Upstream rate limited (429); retrying POST /responses/input_tokens in 0ms (attempt 1/1)");
    }

    [Test, Timeout(10_000)]
    public async Task RetryWarningStripsTheInputItemsCursorBeforeRedacting(CancellationToken ct)
    {
        var clock = new TimerClock();
        var logger = new RecordingLogger();
        int calls = 0;
        using var dispatch = new Fixture(clock, _ =>
        {
            if (++calls == 1)
            {
                HttpResponseMessage limited = UpstreamDispatcherBoundaryTests.Response(HttpStatusCode.TooManyRequests);
                limited.Headers.TryAddWithoutValidation("retry-after", "0");
                return Task.FromResult(limited);
            }

            return Task.FromResult(UpstreamDispatcherBoundaryTests.Response(HttpStatusCode.OK));
        }, new UpstreamRecoveryOptions(1, Budget, Budget, jitter: static () => 0.5), logger: logger);

        Task<UpstreamExchange> pending = dispatch.Dispatcher.SendAsync(
            new UpstreamAttempt(new TestBearer(), HttpMethod.Get,
                "/responses/resp_secret/input_items?after=item_secret&limit=10", null, null,
                UpstreamRetryClass.EffectFree, Recovery: dispatch.Recovery), ct);
        clock.Advance(TimeSpan.Zero);
        using UpstreamExchange exchange = await pending.WaitAsync(ct);

        // The cursor names a caller-supplied item, so it is stripped together with the id.
        RecordingLogger.RetryRecord entry = logger.Entries.Single();
        await Assert.That(entry.Path).IsEqualTo("/responses/{id}/input_items");
        await Assert.That(logger.Messages.Any(static message => message.Contains("resp_secret", StringComparison.Ordinal)))
            .IsFalse();
        await Assert.That(logger.Messages.Any(static message => message.Contains("item_secret", StringComparison.Ordinal)))
            .IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RetryWarningRedactsTheIdEvenWhenTheBaseUrlContainsTheResponsesSegment(CancellationToken ct)
    {
        var clock = new TimerClock();
        var logger = new RecordingLogger();
        int calls = 0;
        using var dispatch = new Fixture(clock, _ =>
        {
            if (++calls == 1)
            {
                HttpResponseMessage limited = UpstreamDispatcherBoundaryTests.Response(HttpStatusCode.TooManyRequests);
                limited.Headers.TryAddWithoutValidation("retry-after", "0");
                return Task.FromResult(limited);
            }

            return Task.FromResult(UpstreamDispatcherBoundaryTests.Response(HttpStatusCode.OK));
        }, new UpstreamRecoveryOptions(1, Budget, Budget, jitter: static () => 0.5), logger: logger);

        var bearer = new BaseUrlBearer(new Uri("http://127.0.0.1/responses/"));
        Task<UpstreamExchange> pending = dispatch.Dispatcher.SendAsync(
            new UpstreamAttempt(bearer, HttpMethod.Get, "/responses/resp_secret_123", null, null,
                UpstreamRetryClass.EffectFree, Recovery: dispatch.Recovery), ct);
        clock.Advance(TimeSpan.Zero);
        using UpstreamExchange exchange = await pending.WaitAsync(ct);

        // The redaction reads the attempt's own relative path, so a base URL that happens to carry
        // a responses segment can never shift it onto the wrong segment.
        await Assert.That(logger.Messages.Any(static message => message.Contains("/responses/{id}", StringComparison.Ordinal)))
            .IsTrue();
        await Assert.That(logger.Messages.Any(static message => message.Contains("resp_secret_123", StringComparison.Ordinal)))
            .IsFalse();
    }

    [Test, Timeout(10_000)]
    [Arguments(false)]
    [Arguments(true)]
    public async Task TotalDeadlineOutranksTheLocalAdmissionRejection(bool totalTimeoutFires, CancellationToken ct)
    {
        TimeSpan total = TimeSpan.FromSeconds(5);
        var clock = new FakeTimeProvider();
        using var admission = new UpstreamAdmissionQueue(clock,
            observer: new RejectionObserver(totalTimeoutFires ? () => clock.Advance(total) : null));
        admission.InstallCooldown(CooldownScope.Model, UpstreamDispatcherBoundaryTests.BusyModel, TimeSpan.FromSeconds(5));
        int sends = 0;
        using var dispatch = new Fixture(clock, _ =>
        {
            sends++;
            return Task.FromResult(UpstreamDispatcherBoundaryTests.Response(HttpStatusCode.OK));
        }, admission: admission, upstreamTimeout: total);
        dispatch.StartRecovery();
        const string model = UpstreamDispatcherBoundaryTests.BusyModel;

        if (totalTimeoutFires)
        {
            // The caller token never fires: only the request's own total deadline turns the queue's
            // local 529 into the cancellation the caller observes, so the admission re-check is the
            // only thing standing between a timed-out request and a bogus capacity error.
            using var timeout = dispatch.Dispatcher.CreateTimeout(ct);
            var cancelled = await Assert.ThrowsAsync<OperationCanceledException>(
                async () => (await dispatch.SendAsync(ct, model: model, offerModelCooldown: true, timeout: timeout)).Dispose());
            await Assert.That(cancelled!.CancellationToken).IsEqualTo(timeout.Token);
            await Assert.That(cancelled.CancellationToken).IsNotEqualTo(ct);
            await Assert.That(ct.IsCancellationRequested).IsFalse();
        }
        else
        {
            // The local 529 is the terminal capacity error the fallback path consumes, not the
            // cancellation the same rejection becomes once the total deadline has fired.
            var failure = await Assert.ThrowsAsync<TerminalCapacityException>(
                async () => (await dispatch.SendAsync(ct, model: model, offerModelCooldown: true)).Dispose());
            await Assert.That(((ProxyErrorException)failure!.InnerException!).Error.HttpStatus).IsEqualTo(529);
        }

        await Assert.That(sends).IsEqualTo(0);
    }

    private sealed class BaseUrlBearer(Uri apiBase) : IUpstreamBearerSource
    {
        public string CurrentToken => "test-bearer";

        public ValueTask<UpstreamBearer> GetBearerAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(new UpstreamBearer(apiBase, CurrentToken, DateTimeOffset.MaxValue));

        public ValueTask<UpstreamBearer?> RefreshAfterUnauthorizedAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<UpstreamBearer?>(null);
    }

    private sealed class CorruptContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            Task.FromException(new InvalidDataException("corrupt compressed error body"));

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return true;
        }
    }

    private sealed class SocketFaultStream : Stream
    {
        public bool ReadAttempted { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => throw ReadFailure();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(ReadFailure());

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private SocketException ReadFailure()
        {
            ReadAttempted = true;
            return new SocketException((int)SocketError.ConnectionReset);
        }
    }

    private sealed class RecordingLogger : ILogger<UpstreamDispatcher>
    {
        private readonly List<RetryRecord> _entries = [];

        internal IReadOnlyList<RetryRecord> Entries
        {
            get
            {
                lock (_entries)
                {
                    return [.. _entries];
                }
            }
        }

        public IReadOnlyList<string> Messages => [.. Entries.Select(static entry => entry.Message)];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel != LogLevel.Warning)
            {
                return;
            }

            IReadOnlyDictionary<string, object?> values = state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? pairs.ToDictionary(static pair => pair.Key, static pair => pair.Value)
                : new Dictionary<string, object?>();
            lock (_entries)
            {
                _entries.Add(new RetryRecord(eventId, values, formatter(state, exception)));
            }
        }

        internal sealed record RetryRecord(EventId EventId, IReadOnlyDictionary<string, object?> Values, string Message)
        {
            internal string? Path => Values.TryGetValue("Path", out object? value) ? value as string : null;
        }
    }

    private sealed class AdvancingOnTimerClock : FakeTimeProvider
    {
        private bool _advanced;

        public Action? OnTimer { get; set; }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (!_advanced)
            {
                _advanced = true;
                OnTimer?.Invoke();
            }

            return base.CreateTimer(callback, state, dueTime, period);
        }
    }

    /// <summary>Fires the request's total deadline exactly when the queue rejects the request.</summary>
    private sealed class RejectionObserver(Action? onRejected) : IUpstreamAdmissionObserver
    {
        public void OnEvent(AdmissionEvent admissionEvent)
        {
            if (admissionEvent.Kind == AdmissionEventKind.Rejected)
            {
                // The rejection is thrown before any waiter registers, so firing the deadline inline
                // here cannot re-enter the queue lock it is called under.
                onRejected?.Invoke();
            }
        }
    }
}
