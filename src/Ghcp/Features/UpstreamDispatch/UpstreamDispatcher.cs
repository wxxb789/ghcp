using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.UpstreamAdmission;
using Ghcp.Features.UpstreamRecovery;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.UpstreamCredentials;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ghcp.Features.UpstreamDispatch;

public sealed partial class UpstreamDispatcher
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly string _editorVersion;
    private readonly TimeProvider _clock;
    private readonly UpstreamAdmissionQueue _admission;
    private readonly UpstreamRecoveryOptions _policy;
    private readonly TimeSpan _upstreamTimeout;
    private readonly ILogger<UpstreamDispatcher> _logger;
    private readonly Action<RecoveryEvent>? _recoveryObserver;

    public UpstreamDispatcher(
        IHttpClientFactory httpClientFactory,
        string editorVersion,
        TimeProvider? timeProvider = null,
        UpstreamAdmissionQueue? admission = null,
        UpstreamRecoveryOptions? recovery = null,
        TimeSpan? upstreamTimeout = null,
        ILogger<UpstreamDispatcher>? logger = null,
        Action<RecoveryEvent>? recoveryObserver = null)
    {
        ArgumentNullException.ThrowIfNull(httpClientFactory);
        ArgumentException.ThrowIfNullOrEmpty(editorVersion);
        _httpClientFactory = httpClientFactory;
        _editorVersion = editorVersion;
        _clock = timeProvider ?? TimeProvider.System;
        _admission = admission ?? new UpstreamAdmissionQueue(_clock);
        _policy = recovery ?? new UpstreamRecoveryOptions();
        _upstreamTimeout = upstreamTimeout ?? TimeSpan.FromMinutes(30);
        _logger = logger ?? NullLogger<UpstreamDispatcher>.Instance;
        _recoveryObserver = recoveryObserver;
    }

    public UpstreamTimeoutPolicy CreateTimeout(CancellationToken cancellationToken) =>
        new(_clock, _upstreamTimeout, cancellationToken);

    public UpstreamTimeoutPolicy CreateTimeout(TimeSpan timeout, CancellationToken cancellationToken) =>
        new(_clock, timeout, cancellationToken);

    public UpstreamRecoveryRecord CreateRecovery(string? sourceModel, List<string>? effects = null)
    {
        var record = new UpstreamRecoveryRecord(sourceModel, _policy.MaxRetries, effects)
        {
            Observer = _recoveryObserver,
        };
        return record;
    }

    public Task<UpstreamExchange> PostAsync(
        IUpstreamBearerSource bearerSource,
        string relativePath,
        ReadOnlyMemory<byte> body,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? headers = null,
        UpstreamRetryClass retryClass = UpstreamRetryClass.Capacity) =>
        SendAsync(new UpstreamAttempt(bearerSource, HttpMethod.Post, relativePath, body, headers, retryClass), cancellationToken);

    public Task<UpstreamExchange> GetAsync(
        IUpstreamBearerSource bearerSource,
        string relativePath,
        string? apiVersion,
        CancellationToken cancellationToken,
        UpstreamTimeoutPolicy? timeout = null) =>
        SendAsync(new UpstreamAttempt(bearerSource, HttpMethod.Get, relativePath, null, null,
            UpstreamRetryClass.EffectFree, Timeout: timeout, ApiVersion: apiVersion, DefaultError: "Failed to get models"), cancellationToken);

    public Task<UpstreamExchange> GetResourceAsync(
        IUpstreamBearerSource bearerSource,
        string relativePath,
        IReadOnlyDictionary<string, string> headers,
        CancellationToken cancellationToken) =>
        SendAsync(new UpstreamAttempt(bearerSource, HttpMethod.Get, relativePath, null, headers,
            UpstreamRetryClass.EffectFree, DefaultError: "Failed to get response"), cancellationToken);

    public Task<UpstreamExchange> DeleteResourceAsync(
        IUpstreamBearerSource bearerSource,
        string relativePath,
        IReadOnlyDictionary<string, string> headers,
        CancellationToken cancellationToken) =>
        SendAsync(new UpstreamAttempt(bearerSource, HttpMethod.Delete, relativePath, null, headers,
            UpstreamRetryClass.None, DefaultError: "Failed to delete response"), cancellationToken);

    public async Task<UpstreamExchange> SendAsync(UpstreamAttempt attempt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(attempt.BearerSource);
        ValidateRequestHeaders(attempt.Headers);
        UpstreamTimeoutPolicy? ownedTimeout = attempt.Timeout is null ? CreateTimeout(cancellationToken) : null;
        CancellationToken token = (attempt.Timeout ?? ownedTimeout!).Token;
        UpstreamRecoveryRecord recovery = attempt.Recovery ?? CreateRecovery(attempt.EffectiveModel);
        recovery.SourceModel ??= attempt.EffectiveModel;
        try
        {
            token.ThrowIfCancellationRequested();
            UpstreamExchange exchange = await DispatchAsync(attempt, recovery, ownedTimeout, token);
            ownedTimeout = null; // Ownership passes to the exchange, including through its body read.
            return exchange;
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            // A caller cancellation outranks every dispatch failure: an admission rejection or a
            // transport error on an aborted request is that cancellation, not a local capacity error,
            // and the request keeps the caller's token instead of the deadline it outlived.
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
        catch (Exception error) when (token.IsCancellationRequested
            && (IsCanceledTransportFailure(error)
                || (!cancellationToken.IsCancellationRequested && error is IOException or HttpRequestException)))
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                recovery.RecordDeadlineExhausted();
            }

            if (error is OperationCanceledException)
            {
                throw;
            }

            // Some handlers report an aborted network read as an IO error instead of cancellation.
            CancellationToken canceled = cancellationToken.IsCancellationRequested ? cancellationToken : token;
            throw new OperationCanceledException(error.Message, error, canceled);
        }
        finally
        {
            ownedTimeout?.Dispose();
        }
    }

    private async Task<UpstreamBearer> AcquireBearerAsync(
        UpstreamAttempt attempt, UpstreamRecoveryRecord recovery, Exception? lastConnectionError, CancellationToken token)
    {
        ValueTask<UpstreamBearer> lookup = attempt.BearerSource.GetBearerAsync(token);
        if (lookup.IsCompletedSuccessfully || recovery.Deadline is not { } deadline)
        {
            return await lookup;
        }

        // Measure the remaining budget after starting lookup to deduct synchronous credential work.
        TimeSpan remaining = _clock.GetElapsedTime(_clock.GetTimestamp(), deadline);
        if (remaining <= TimeSpan.Zero)
        {
            // A total deadline that the credential call crossed outranks the recovery budget: it is
            // the 504 timeout, not a local capacity error.
            token.ThrowIfCancellationRequested();
            throw BudgetFailure(recovery, lastConnectionError);
        }

        // Bound the credential lookup by what is left of the recovery budget, clamped the same
        // way as the 401 refresh so a positive sub-millisecond remainder still gets one attempt.
        TimeSpan wait = TimeSpan.FromTicks(Math.Max(remaining.Ticks, TimeSpan.TicksPerMillisecond));
        try
        {
            // Do not cancel a shared credential refresh: only this caller's wait is bounded.
            return await lookup.AsTask().WaitAsync(wait, _clock, token);
        }
        catch (TimeoutException)
        {
            token.ThrowIfCancellationRequested();
            throw BudgetFailure(recovery, lastConnectionError);
        }
    }

    private async Task<UpstreamExchange> DispatchAsync(
        UpstreamAttempt attempt,
        UpstreamRecoveryRecord recovery,
        UpstreamTimeoutPolicy? ownedTimeout,
        CancellationToken token)
    {
        Exception? lastConnectionError = null;
        UpstreamBearer bearer = await AcquireBearerAsync(attempt, recovery, lastConnectionError, token);
        Uri uri = new(bearer.ApiBase, attempt.Path);
        string requestId = Guid.NewGuid().ToString();
        string defaultError = attempt.DefaultError ?? "Upstream request failed";
        bool refreshAttempted = false;
        bool offerModelCooldown = attempt.OfferLocalModelCooldown;

        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (IsExpired(recovery))
            {
                ExceptionDispatchInfo.Throw(BudgetFailure(recovery, lastConnectionError));
            }

            AdmissionLease? immediate = recovery.Deadline is null
                ? _admission.TryAcquireImmediate(token)
                : null;
            AdmissionLease lease;
            if (immediate is not null)
            {
                lease = immediate;
            }
            else
            {
                lease = await AcquireLeaseAsync(attempt, recovery, lastConnectionError, offerModelCooldown, token);
            }

            offerModelCooldown = false;
            HttpResponseMessage? response = null;
            bool transferred = false;
            try
            {
                if (lease.WaitDuration > TimeSpan.Zero)
                {
                    recovery.AddEffect("recovery.queued");
                    recovery.Emit(
                        "admission",
                        queueWaitMs: (long)lease.WaitDuration.TotalMilliseconds,
                        decision: "admission");
                }

                token.ThrowIfCancellationRequested();
                UpstreamTimeoutPolicy? fetchBudget = null;
                if (recovery.Deadline is { } deadline)
                {
                    TimeSpan remaining = _clock.GetElapsedTime(_clock.GetTimestamp(), deadline);
                    if (remaining <= TimeSpan.Zero)
                    {
                        ExceptionDispatchInfo.Throw(BudgetFailure(recovery, lastConnectionError));
                    }

                    fetchBudget = new UpstreamTimeoutPolicy(_clock,
                        TimeSpan.FromTicks(Math.Max(remaining.Ticks, TimeSpan.TicksPerMillisecond)), token);
                }

                CancellationToken fetchToken = fetchBudget?.Token ?? token;
                try
                {
                    using (fetchBudget)
                    {
                        response = await SendOnceAsync(
                            attempt, recovery, bearer, uri, requestId, lastConnectionError, fetchToken);
                    }
                }
                catch (Exception failure)
                {
                    bool recoveryExpired = fetchToken.IsCancellationRequested || IsExpired(recovery);
                    token.ThrowIfCancellationRequested();
                    if (recoveryExpired)
                    {
                        ExceptionDispatchInfo.Throw(BudgetFailure(recovery, lastConnectionError));
                    }

                    if (attempt.RetryClass == UpstreamRetryClass.None || ConnectionEstablishmentClassifier.Classify(failure) is null)
                    {
                        throw;
                    }

                    lease.Release();
                    StartRecovery(recovery);
                    if (recovery.RetryCount >= recovery.RetryLimit)
                    {
                        throw;
                    }

                    lastConnectionError = failure;
                    long delay = Backoff(recovery);
                    token.ThrowIfCancellationRequested();
                    if (RetryDelayExhaustsBudget(delay, recovery, serverDelay: false))
                    {
                        ExceptionDispatchInfo.Throw(BudgetFailure(recovery, lastConnectionError));
                    }

                    RecordRetry(recovery);
                    recovery.Emit(
                        "retry",
                        connectionClass: ConnectionEstablishmentClassifier.Classify(failure)?.ToString(),
                        delayMs: delay,
                        decision: "retry");
                    await WaitForRetryAsync(delay, token);
                    continue;
                }

                token.ThrowIfCancellationRequested();
                if (IsExpired(recovery))
                {
                    ExceptionDispatchInfo.Throw(BudgetFailure(recovery, lastConnectionError));
                }

                lastConnectionError = null;
                if (response.IsSuccessStatusCode)
                {
                    var exchange = new UpstreamExchange(response, lease, ownedTimeout, token);
                    transferred = true;
                    return exchange;
                }

                if (response.StatusCode == HttpStatusCode.Unauthorized && !refreshAttempted)
                {
                    // Release admission without awaiting the 401 body (stalled body must not block refresh/queue; original 401 body is preserved on refresh failure, disposed in finally before replay).
                    lease.Release();
                    refreshAttempted = true;
                    ValueTask<UpstreamBearer?> refresh = attempt.BearerSource.RefreshAfterUnauthorizedAsync(token);
                    UpstreamBearer? replacement;
                    if (!refresh.IsCompletedSuccessfully && recovery.Deadline is { } refreshDeadline)
                    {
                        // Measure the remaining budget after starting refresh to deduct synchronous credential work.
                        TimeSpan remaining = _clock.GetElapsedTime(_clock.GetTimestamp(), refreshDeadline);
                        if (remaining <= TimeSpan.Zero)
                        {
                            // The total deadline wins when the refresh crossed both budgets.
                            token.ThrowIfCancellationRequested();
                            throw BudgetFailure(recovery, lastConnectionError);
                        }

                        TimeSpan wait = TimeSpan.FromTicks(Math.Max(remaining.Ticks, TimeSpan.TicksPerMillisecond));
                        try
                        {
                            // Do not cancel the shared refresh: only this caller's wait is bounded.
                            replacement = await refresh.AsTask().WaitAsync(wait, _clock, token);
                        }
                        catch (TimeoutException)
                        {
                            token.ThrowIfCancellationRequested();
                            throw BudgetFailure(recovery, lastConnectionError);
                        }
                    }
                    else
                    {
                        replacement = await refresh;
                    }

                    token.ThrowIfCancellationRequested();
                    if (replacement is null && IsExpired(recovery))
                    {
                        throw BudgetFailure(recovery, lastConnectionError);
                    }

                    if (replacement is { } refreshed)
                    {
                        bearer = refreshed;
                        uri = new Uri(bearer.ApiBase, attempt.Path);
                        requestId = Guid.NewGuid().ToString();
                        offerModelCooldown = attempt.OfferLocalModelCooldown;
                        continue;
                    }
                }

                int status = (int)response.StatusCode;
                bool capacity = UpstreamRecoveryPolicy.IsCapacity(status);
                bool canReplay = UpstreamAttempt.CanReplayStatus(attempt.RetryClass, status);
                long delayMs = 0;
                string? retryAfter = null;
                string? sourceRetryAfter = null;
                bool serverDelay = false;
                if (capacity || canReplay)
                {
                    StartRecovery(recovery);
                    sourceRetryAfter = Header(response, "retry-after");
                    serverDelay = TryGetServerDelay(response, sourceRetryAfter, out delayMs);
                    if (serverDelay)
                    {
                        retryAfter = sourceRetryAfter;
                    }
                    else
                    {
                        delayMs = Backoff(recovery);
                    }

                    if (capacity)
                    {
                        retryAfter ??= RetryAfterValue.Format(delayMs);
                        InstallCooldown(recovery, status, attempt.EffectiveModel, delayMs);
                        recovery.PublicError = (status, retryAfter);
                    }
                    else
                    {
                        recovery.PublicError = (status, null);
                    }
                }

                bool retryAvailable = canReplay && recovery.RetryCount < recovery.RetryLimit;
                bool retryBudgetExhausted = retryAvailable && RetryDelayExhaustsBudget(delayMs, recovery, serverDelay);
                if (retryBudgetExhausted)
                {
                    if (!serverDelay)
                    {
                        token.ThrowIfCancellationRequested();
                        ExceptionDispatchInfo.Throw(BudgetFailure(recovery, lastConnectionError));
                    }

                    recovery.RecordDeadlineExhausted();
                }

                if (!retryAvailable || retryBudgetExhausted)
                {
                    if (capacity && retryAfter != sourceRetryAfter)
                    {
                        response.Headers.Remove("retry-after");
                        response.Headers.TryAddWithoutValidation("retry-after", retryAfter);
                    }

                    UpstreamFailureException failure = await UpstreamFailureException.FromResponseAsync(
                        defaultError, response, token, recovery);
                    token.ThrowIfCancellationRequested();
                    throw status == 529 ? new TerminalCapacityException(failure, recovery) : failure;
                }

                response.Dispose();
                response = null;
                lease.Release();
                RecordRetry(recovery);
                recovery.Emit(
                    "retry",
                    status: status,
                    delayMs: delayMs,
                    delaySource: serverDelay ? "retry-after" : null,
                    decision: "retry");
                if (_logger.IsEnabled(LogLevel.Warning))
                {
                    LogRetry(_logger, StatusLabel(status), attempt.Method.Method, SanitizeLogPath(attempt.Method, attempt.Path),
                        FormatDuration(delayMs), recovery.RetryCount, recovery.RetryLimit);
                }

                await WaitForRetryAsync(delayMs, token);
            }
            finally
            {
                if (!transferred)
                {
                    try
                    {
                        response?.Dispose();
                    }
                    finally
                    {
                        lease.Release();
                    }
                }
            }
        }
    }

    /// <summary>
    /// Waits for an admission slot. A total deadline that the wait crossed outranks the local capacity
    /// error the queue reports, so an aborted or timed-out request still ends as a cancellation.
    /// </summary>
    private async Task<AdmissionLease> AcquireLeaseAsync(
        UpstreamAttempt attempt,
        UpstreamRecoveryRecord recovery,
        Exception? lastConnectionError,
        bool offerModelCooldown,
        CancellationToken token)
    {
        var callback = new AdmissionRecoveryCallback(this, attempt, recovery, lastConnectionError);
        try
        {
            return await _admission.AcquireAsync(new AdmissionRequest(
                attempt.EffectiveModel, _policy.RecoveryBudget, recovery.Deadline,
                attempt.FallbackAttempt, offerModelCooldown, callback.Invoke), token);
        }
        catch
        {
            token.ThrowIfCancellationRequested();
            throw;
        }
    }

    private Exception? OnAdmissionRecovery(
        AdmissionRecovery info, UpstreamAttempt attempt, UpstreamRecoveryRecord recovery, Exception? lastConnectionError)
    {
        if (info.Decision == AdmissionRecoveryDecision.DeadlineExpired)
        {
            return BudgetFailure(recovery, lastConnectionError);
        }

        if (info.Decision == AdmissionRecoveryDecision.FallbackCooldown)
        {
            return new FallbackCooldownException();
        }

        int status = info.Scope == CooldownScope.Account ? 429 : 529;
        string retryAfter = RetryAfterValue.Format((long)Math.Ceiling(info.RemainingCooldown.TotalMilliseconds));
        recovery.Start(info.Timestamp, info.RecoveryDeadline);
        if (info.CooldownDeadline is { } cooldownDeadline && info.Scope is { } scope)
        {
            RememberCooldown(recovery, scope, attempt.EffectiveModel, cooldownDeadline);
        }

        recovery.PublicError = (status, retryAfter);
        return info.Decision switch
        {
            AdmissionRecoveryDecision.OfferModelCooldown => LocalCapacityFailure(recovery),
            AdmissionRecoveryDecision.CooldownBeyondBudget => BudgetFailure(recovery, null),
            _ => null,
        };
    }

    private void StartRecovery(UpstreamRecoveryRecord recovery)
    {
        if (recovery.Deadline is null)
        {
            long now = _clock.GetTimestamp();
            long budget = long.CreateSaturating(Math.Ceiling(_policy.RecoveryBudget.TotalSeconds * _clock.TimestampFrequency));
            recovery.Start(now, now > long.MaxValue - budget ? long.MaxValue : now + budget);
        }
    }

    private bool IsExpired(UpstreamRecoveryRecord recovery) =>
        recovery.Deadline is { } deadline && _clock.GetTimestamp() >= deadline;

    private double RemainingMilliseconds(UpstreamRecoveryRecord recovery) => recovery.Deadline is { } deadline
        ? Math.Max(0, _clock.GetElapsedTime(_clock.GetTimestamp(), deadline).TotalMilliseconds)
        : _policy.RecoveryBudget.TotalMilliseconds;

    private long Backoff(UpstreamRecoveryRecord recovery) =>
        UpstreamRecoveryPolicy.BackoffMilliseconds(_policy, recovery.RetryCount, RemainingMilliseconds(recovery));

    private bool RetryDelayExhaustsBudget(long delayMs, UpstreamRecoveryRecord recovery, bool serverDelay) =>
        // Decide before arming a timer. A server delay is a lower bound that does not fit at equality,
        // so the response commits with the source header. A local backoff is clamped to the remaining
        // budget, and at exactly that value the retry still waits it out: the absolute deadline ends
        // the dispatch instead of an early local capacity error.
        recovery.Deadline is not null
        && (serverDelay ? delayMs >= RemainingMilliseconds(recovery) : delayMs > RemainingMilliseconds(recovery));

    private async Task WaitForRetryAsync(long delayMs, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (delayMs == 0)
        {
            // Task.Delay(0) completes inline. A due-now retry is registered behind
            // timers already due at this timestamp, just like the reference queue.
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using ITimer timer = _clock.CreateTimer(static state => ((TaskCompletionSource)state!).TrySetResult(),
                ready, TimeSpan.Zero, Timeout.InfiniteTimeSpan);
            using CancellationTokenRegistration cancellation = token.UnsafeRegister(
                static (state, canceled) => ((TaskCompletionSource)state!).TrySetCanceled(canceled), ready);
            await ready.Task;
        }
        else
        {
            await Task.Delay(TimeSpan.FromMilliseconds(delayMs), _clock, token);
        }
    }

    private static void RecordRetry(UpstreamRecoveryRecord recovery)
    {
        recovery.RetryCount++;
        recovery.AddEffect("recovery.retry");
    }

    private void InstallCooldown(UpstreamRecoveryRecord recovery, int status, string? model, long delayMs)
    {
        CooldownScope scope = status == 429 ? CooldownScope.Account
            : string.IsNullOrEmpty(model) ? CooldownScope.Request : CooldownScope.Model;
        TimeSpan delay = delayMs > TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerMillisecond
            ? TimeSpan.MaxValue : TimeSpan.FromMilliseconds(delayMs);
        long cooldownDeadline = _admission.InstallCooldown(scope, model, delay);
        RememberCooldown(recovery, scope, model, cooldownDeadline);
        recovery.AddEffect("recovery.cooldown");
        recovery.Emit(
            "cooldown",
            status: status,
            scope: scope switch
            {
                CooldownScope.Account => "account",
                CooldownScope.Model => "model",
                _ => "request",
            },
            delayMs: delayMs,
            decision: "cooldown");
    }

    private static void RememberCooldown(UpstreamRecoveryRecord recovery, CooldownScope scope, string? model, long deadline) =>
        recovery.SetCooldown(scope, deadline, scope == CooldownScope.Model ? model : null);

    private Exception BudgetFailure(UpstreamRecoveryRecord recovery, Exception? cause)
    {
        recovery.RecordDeadlineExhausted();
        recovery.Emit("budget", remainingBudgetMs: 0, decision: "budget");
        return recovery.FallbackFetchStarted ? UpstreamRecoveryErrors.LocalCapacity(504)
            : cause ?? LocalCapacityFailure(recovery);
    }

    private Exception LocalCapacityFailure(UpstreamRecoveryRecord recovery)
    {
        (int status, string? retryAfter) = recovery.PublicError ?? (504, null);
        if (retryAfter is null && recovery.Cooldown is { } cooldown && recovery.Deadline is { } deadline)
        {
            long ms = (long)Math.Ceiling(_clock.GetElapsedTime(deadline, cooldown.Deadline).TotalMilliseconds);
            retryAfter = RetryAfterValue.Format(ms);
        }

        ProxyErrorException local = UpstreamRecoveryErrors.FromPreviousStatus(status, retryAfter);
        return status == 529 ? new TerminalCapacityException(local, recovery) : local;
    }

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.NonValidated.TryGetValues(name, out HeaderStringValues values) ? values.ToString() : null;

    private bool TryGetServerDelay(HttpResponseMessage response, string? retryAfter, out long delay)
    {
        if (retryAfter is null)
        {
            delay = 0;
            return false;
        }

        long reference = RetryAfterValue.ParseUpstreamDate(Header(response, "date")) ?? _clock.GetUtcNow().ToUnixTimeMilliseconds();
        return RetryAfterValue.TryParse(retryAfter, reference, out delay);
    }

    private static bool IsCanceledTransportFailure(Exception error) => error switch
    {
        OperationCanceledException { InnerException: TimeoutException } => false,
        OperationCanceledException { InnerException: OperationCanceledException inner } =>
            inner.CancellationToken.IsCancellationRequested && IsCanceledTransportFailure(inner),
        OperationCanceledException => true,
        // Under an expired deadline every socket and disposed-object failure is the aborted
        // connection, whatever code the handler happened to report for it.
        SocketException or ObjectDisposedException => true,
        HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError or HttpRequestError.ProxyTunnelError } => false,
        HttpRequestException or IOException => error.InnerException is { } cause && IsCanceledTransportFailure(cause),
        _ => false,
    };

    private static string StatusLabel(int status) => status switch
    {
        429 => "rate limited (429)",
        529 => "overloaded (529)",
        _ => status.ToString(CultureInfo.InvariantCulture),
    };

    private static string SanitizeLogPath(HttpMethod method, string path)
    {
        // Query parameters and fragments are caller-supplied too: strip them before matching so a
        // cursor such as `input_items?after=<item id>` never reaches a log line.
        int suffix = path.IndexOfAny(['?', '#']);
        if (suffix >= 0)
        {
            path = path[..suffix];
        }

        // The attempt's own relative path, never the resolved URI: a base address that happens to
        // contain /responses/ must not shift the segment this redacts. Logged paths keep the
        // leading slash of the request target.
        if (!path.StartsWith('/'))
        {
            path = string.Concat("/", path);
        }

        const string marker = "responses/";
        int markerStart = path.IndexOf(marker, StringComparison.Ordinal);
        if (markerStart < 0)
        {
            return path;
        }

        // Token counting is a fixed route with nothing caller-supplied to hide, but only the POST
        // to that exact path: a GET names a response whose id merely spells input_tokens.
        if (method == HttpMethod.Post
            && path.AsSpan(markerStart).TrimStart('/').SequenceEqual("responses/input_tokens"))
        {
            return path;
        }

        // A resource lookup carries a caller-supplied Responses ID; keep it out of default logs.
        int start = markerStart + marker.Length;
        int end = path.IndexOf('/', start);
        return end < 0
            ? string.Concat(path.AsSpan(0, start), "{id}")
            : string.Concat(path.AsSpan(0, start), "{id}", path.AsSpan(end));
    }

    private static string FormatDuration(long ms) => ms < 1000
        ? string.Create(CultureInfo.InvariantCulture, $"{ms}ms")
        : string.Create(CultureInfo.InvariantCulture, $"{(ms + 500) / 1000}s");

    private static void ValidateRequestHeaders(IReadOnlyDictionary<string, string>? headers)
    {
        if (headers is null)
        {
            return;
        }

        foreach ((string name, string value) in headers)
        {
            if (ContainsForbiddenHeaderCharacter(value))
            {
                throw new ProxyErrorException(new ProxyError(
                    ProxyErrorKind.InvalidRequest,
                    400,
                    $"The request header '{name}' contains an invalid control character."));
            }
        }
    }

    private static bool ContainsForbiddenHeaderCharacter(string value)
    {
        foreach (char character in value)
        {
            if (character == '\u007F' || (character < ' ' && character != '\t'))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>GitHub GET with the GitHub header profile (no Copilot bearer or admission).</summary>
    public async Task<HttpResponseMessage> GetGitHubAsync(
        Uri gitHubApiBaseUrl,
        string relativePath,
        string gitHubToken,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(gitHubApiBaseUrl);
        ArgumentException.ThrowIfNullOrEmpty(gitHubToken);

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(gitHubApiBaseUrl, relativePath));
        CopilotHeaders.ApplyGitHubApi(request, gitHubToken, _editorVersion);

        HttpClient client = _httpClientFactory.CreateClient(CopilotHttpClientSetup.GitHubClientName);
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    private async Task<HttpResponseMessage> SendOnceAsync(
        UpstreamAttempt attempt,
        UpstreamRecoveryRecord recovery,
        UpstreamBearer bearer,
        Uri uri,
        string requestId,
        Exception? lastConnectionError,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(attempt.Method, uri);
        if (attempt.Body is { } body)
        {
            var content = new ReadOnlyMemoryContent(body);
            string mediaType = attempt.Headers is not null
                && attempt.Headers.TryGetValue("content-type", out string? bodyContentType)
                && !string.IsNullOrWhiteSpace(bodyContentType)
                ? bodyContentType
                : "application/json";
            content.Headers.ContentType = MediaTypeHeaderValue.Parse(mediaType);
            request.Content = content;
        }
        else if (attempt.Headers is not null && attempt.Headers.TryGetValue("content-type", out string? contentType))
        {
            var content = new ByteArrayContent([]);
            content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
            request.Content = content;
        }

        CopilotHttpVersion.Apply(request);
        if (bearer.Profile == UpstreamHeaderProfile.M365)
        {
            M365Headers.Apply(request, bearer.Token, attempt.Headers);
        }
        else
        {
            CopilotHeaders.Apply(request, bearer.Token, _editorVersion, requestId, attempt.ApiVersion, attempt.Headers);
        }

        HttpClient client = _httpClientFactory.CreateClient(CopilotHttpClientSetup.ClientName);
        cancellationToken.ThrowIfCancellationRequested();
        if (IsExpired(recovery))
        {
            // An expired sub-millisecond budget must not send the fallback request: doing so would
            // also mark the fallback fetch as started and replace the source 529 with a 504.
            ExceptionDispatchInfo.Throw(BudgetFailure(recovery, lastConnectionError));
        }

        if (attempt.FallbackAttempt)
        {
            recovery.FallbackFetchStarted = true;
        }

        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Upstream {Status}; retrying {Method} {Path} in {Duration} (attempt {Attempt}/{Limit})", EventName = "UpstreamRetry")]
    private static partial void LogRetry(ILogger logger, string status, string method, string path, string duration, int attempt, int limit);

    private sealed class AdmissionRecoveryCallback(
        UpstreamDispatcher dispatcher,
        UpstreamAttempt attempt,
        UpstreamRecoveryRecord recovery,
        Exception? lastConnectionError)
    {
        public Exception? Invoke(AdmissionRecovery info) =>
            dispatcher.OnAdmissionRecovery(info, attempt, recovery, lastConnectionError);
    }
}
