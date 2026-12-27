using Ghcp.Kernel.UpstreamCredentials;

namespace Ghcp.Features.CopilotTokenExchange;

public sealed partial class CopilotBearerSource : IUpstreamBearerSource, IAsyncDisposable
{
    private const int RefreshSkewSeconds = 60;
    private static readonly TimeSpan MinimumRefreshDelay = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan FailureRetryDelay = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan OnDemandCooldown = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan[] TransientBackoffDelays =
    [
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(10),
        TimeSpan.FromSeconds(20),
        TimeSpan.FromSeconds(40),
    ];

    private readonly Uri _gitHubApiBaseUrl;
    private readonly string _gitHubToken;
    private readonly CopilotAccountType _accountType;
    private readonly string _editorVersion;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly TimeProvider _timeProvider;
    private readonly bool _showToken;
    private readonly TextWriter _consoleOut;
    private readonly ILogger<CopilotBearerSource> _logger;

    private readonly object _gate = new();
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly Action? _onRefreshCallerEntered;
    private UpstreamBearer? _current;
    private Task<bool>? _inFlightRefresh;
    private OnDemandRefreshOutcome? _lastOnDemandRefresh;
    private Task? _scheduleLoop;
    private TaskCompletionSource _scheduleChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private DateTimeOffset _nextRefreshAt;
    private long _scheduleRevision;
    private DateTimeOffset? _lastRefreshAt;
    private bool? _lastRefreshSucceeded;
    private bool _disposed;

    public CopilotBearerSource(
        Uri gitHubApiBaseUrl,
        string gitHubToken,
        CopilotAccountType accountType,
        string editorVersion,
        IHttpClientFactory httpClientFactory,
        TimeProvider timeProvider,
        bool showToken,
        TextWriter consoleOut,
        ILogger<CopilotBearerSource> logger,
        Action? onRefreshCallerEntered = null)
    {
        ArgumentNullException.ThrowIfNull(gitHubApiBaseUrl);
        ArgumentException.ThrowIfNullOrEmpty(gitHubToken);
        ArgumentException.ThrowIfNullOrEmpty(editorVersion);
        ArgumentNullException.ThrowIfNull(httpClientFactory);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(consoleOut);
        ArgumentNullException.ThrowIfNull(logger);

        _gitHubApiBaseUrl = gitHubApiBaseUrl;
        _gitHubToken = gitHubToken;
        _accountType = accountType;
        _editorVersion = editorVersion;
        _httpClientFactory = httpClientFactory;
        _timeProvider = timeProvider;
        _showToken = showToken;
        _consoleOut = consoleOut;
        _logger = logger;
        _onRefreshCallerEntered = onRefreshCallerEntered;
    }

    public static TimeSpan ComputeRefreshDelay(int refreshInSeconds)
    {
        long clampedSeconds = Math.Clamp(
            (long)refreshInSeconds - RefreshSkewSeconds,
            (long)MinimumRefreshDelay.TotalSeconds,
            CopilotTokenExchanger.MaximumRefreshInSeconds);
        return TimeSpan.FromSeconds(clampedSeconds);
    }

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        CopilotTokenLease lease = await CopilotTokenExchanger.ExchangeAsync(
            _gitHubApiBaseUrl,
            _gitHubToken,
            _accountType,
            _editorVersion,
            _httpClientFactory,
            _timeProvider,
            cancellationToken,
            detail => LogLeaseFieldClamped(_logger, detail));

        lock (_gate)
        {
            if (_current is not null)
            {
                throw new InvalidOperationException("the Copilot bearer source is already initialized");
            }

            _current = lease.Bearer;
            _lastRefreshAt = _timeProvider.GetUtcNow();
            _lastRefreshSucceeded = true;
            _nextRefreshAt = _timeProvider.GetUtcNow() + ComputeRefreshDelay(lease.RefreshInSeconds);
            _scheduleLoop = RunScheduleLoopAsync(_shutdownCts.Token);
        }

        if (_showToken)
        {
            _consoleOut.WriteLine($"Copilot token: {lease.Bearer.Token}");
        }
    }

    public string? CurrentToken
    {
        get
        {
            lock (_gate)
            {
                return _current?.Token;
            }
        }
    }

    public Uri? ApiBase
    {
        get
        {
            lock (_gate)
            {
                return _current?.ApiBase;
            }
        }
    }

    public DateTimeOffset? ExpiresAt
    {
        get
        {
            lock (_gate)
            {
                return _current?.ExpiresAt;
            }
        }
    }

    public DateTimeOffset? LastRefreshAt
    {
        get
        {
            lock (_gate)
            {
                return _lastRefreshAt;
            }
        }
    }

    public bool? LastRefreshSucceeded
    {
        get
        {
            lock (_gate)
            {
                return _lastRefreshSucceeded;
            }
        }
    }

    public async ValueTask<UpstreamBearer> GetBearerAsync(CancellationToken cancellationToken)
    {
        UpstreamBearer current = RequireCurrent();

        if (_timeProvider.GetUtcNow() >= current.ExpiresAt)
        {
            await RefreshOnDemandCoreAsync(cancellationToken);
            current = RequireCurrent();
        }

        return current;
    }

    public async ValueTask<UpstreamBearer?> RefreshAfterUnauthorizedAsync(CancellationToken cancellationToken)
    {
        bool ok = await RefreshOnDemandCoreAsync(cancellationToken);
        return ok ? RequireCurrent() : null;
    }

    public async ValueTask DisposeAsync()
    {
        Task? loop;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            loop = _scheduleLoop;
        }

        await _shutdownCts.CancelAsync();

        if (loop is not null)
        {
            try
            {
                await loop;
            }
            catch (OperationCanceledException)
            {
            }
        }

        _shutdownCts.Dispose();
    }

    private UpstreamBearer RequireCurrent()
    {
        lock (_gate)
        {
            return _current ?? throw new CopilotBearerUnavailableException("Copilot token not found");
        }
    }

    private async Task<bool> RefreshOnDemandCoreAsync(CancellationToken cancellationToken)
    {
        Task<bool> sharedTask;
        TaskCompletionSource<bool>? toStart = null;
        CancellationToken shutdownToken = default;
        lock (_gate)
        {
            if (_disposed)
            {
                return false;
            }
            else if (_inFlightRefresh is not null)
            {
                sharedTask = _inFlightRefresh;
            }
            else if (_lastOnDemandRefresh is OnDemandRefreshOutcome last
                     && _timeProvider.GetUtcNow() - last.FinishedAt < OnDemandCooldown)
            {
                return last.Succeeded;
            }
            else
            {
                shutdownToken = _shutdownCts.Token;
                toStart = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                sharedTask = toStart.Task;
                _inFlightRefresh = sharedTask;
            }
        }

        if (toStart is not null)
        {
            _ = ExecuteOnDemandRefreshAsync(toStart, shutdownToken);
        }

        _onRefreshCallerEntered?.Invoke();
        return await sharedTask.WaitAsync(cancellationToken);
    }

    private async Task ExecuteOnDemandRefreshAsync(TaskCompletionSource<bool> completion, CancellationToken shutdownToken)
    {
        bool succeeded = false;
        try
        {
            CopilotTokenLease lease = await ExchangeWithRetryAsync(shutdownToken);
            TimeSpan delay = ApplyLease(lease);
            LogRefreshSucceeded(_logger, (int)delay.TotalSeconds);
            succeeded = true;
        }
        catch (OperationCanceledException) when (shutdownToken.IsCancellationRequested)
        {
        }
        catch (ObjectDisposedException) when (shutdownToken.IsCancellationRequested)
        {
        }
        catch (CopilotTokenExchangeException ex)
        {
            LogOnDemandRefreshFailed(_logger, ex.Message);
        }
        catch (Exception ex)
        {
            LogOnDemandRefreshFailed(_logger, $"unexpected {ex.GetType().Name}");
        }
        finally
        {
            lock (_gate)
            {
                if (!succeeded)
                {
                    _lastRefreshAt = _timeProvider.GetUtcNow();
                    _lastRefreshSucceeded = false;
                }

                _lastOnDemandRefresh = new OnDemandRefreshOutcome(_timeProvider.GetUtcNow(), succeeded);
                _inFlightRefresh = null;
            }

            completion.TrySetResult(succeeded);
        }
    }

    private async Task RunScheduleLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TimeSpan delay;
            long revision;
            Task scheduleChanged;
            lock (_gate)
            {
                delay = _nextRefreshAt - _timeProvider.GetUtcNow();
                revision = _scheduleRevision;
                scheduleChanged = _scheduleChanged.Task;
            }

            bool delayElapsed;
            try
            {
                if (delay <= TimeSpan.Zero)
                {
                    delayElapsed = true;
                }
                else
                {
                    using CancellationTokenSource waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    Task delayTask = Task.Delay(delay, _timeProvider, waitCts.Token);

                    // The deadline is absolute but the timer is relative: a clock jump between the read
                    // above and the registration below would park the refresh a whole extra delay behind
                    // the deadline (sleep/resume in production, `FakeTimeProvider.Advance` in tests).
                    // Re-read after registration so a deadline that passed meanwhile waits for nothing.
                    if (DeadlineReached(revision))
                    {
                        waitCts.Cancel();
                        try
                        {
                            await delayTask;
                        }
                        catch (OperationCanceledException)
                        {
                        }

                        delayElapsed = true;
                    }
                    else if (ReferenceEquals(await Task.WhenAny(delayTask, scheduleChanged), delayTask))
                    {
                        if (delayTask.IsCanceled)
                        {
                            return;
                        }

                        delayElapsed = true;
                    }
                    else
                    {
                        delayElapsed = false;
                        waitCts.Cancel();
                        try
                        {
                            await delayTask;
                        }
                        catch (OperationCanceledException)
                        {
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            if (!delayElapsed)
            {
                continue;
            }

            bool scheduleUnchanged;
            lock (_gate)
            {
                scheduleUnchanged = _scheduleRevision == revision;
            }

            if (!scheduleUnchanged)
            {
                continue;
            }

            try
            {
                CopilotTokenLease lease = await ExchangeWithRetryAsync(cancellationToken);
                TimeSpan refreshedDelay = ApplyLease(lease);
                LogRefreshSucceeded(_logger, (int)refreshedDelay.TotalSeconds);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (CopilotTokenExchangeException ex)
            {
                RecordRefreshFailure();
                ScheduleFailureRetry(revision);
                LogScheduledRefreshFailed(_logger, ex.Message, (int)FailureRetryDelay.TotalSeconds);
            }
            catch (Exception ex)
            {
                RecordRefreshFailure();
                ScheduleFailureRetry(revision);
                LogScheduledRefreshFailed(_logger, $"unexpected {ex.GetType().Name}", (int)FailureRetryDelay.TotalSeconds);
            }
        }
    }

    private void ScheduleFailureRetry(long revision)
    {
        TaskCompletionSource? signal = null;
        lock (_gate)
        {
            if (_scheduleRevision == revision)
            {
                signal = SetScheduleDelayLocked(FailureRetryDelay);
            }
        }

        signal?.TrySetResult();
    }

    private bool DeadlineReached(long revision)
    {
        lock (_gate)
        {
            return _scheduleRevision == revision && _timeProvider.GetUtcNow() >= _nextRefreshAt;
        }
    }

    private TimeSpan ApplyLease(CopilotTokenLease lease)
    {
        TimeSpan delay = ComputeRefreshDelay(lease.RefreshInSeconds);
        TaskCompletionSource signal;
        lock (_gate)
        {
            _current = lease.Bearer;
            _lastRefreshAt = _timeProvider.GetUtcNow();
            _lastRefreshSucceeded = true;
            signal = SetScheduleDelayLocked(delay);
        }

        signal.TrySetResult();

        if (_showToken)
        {
            _consoleOut.WriteLine($"Copilot token: {lease.Bearer.Token}");
        }

        return delay;
    }

    private TaskCompletionSource SetScheduleDelayLocked(TimeSpan delay)
    {
        _nextRefreshAt = _timeProvider.GetUtcNow() + delay;
        _scheduleRevision++;
        TaskCompletionSource previous = _scheduleChanged;
        _scheduleChanged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return previous;
    }

    private void RecordRefreshFailure()
    {
        lock (_gate)
        {
            _lastRefreshAt = _timeProvider.GetUtcNow();
            _lastRefreshSucceeded = false;
        }
    }

    private async Task<CopilotTokenLease> ExchangeWithRetryAsync(CancellationToken cancellationToken)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return await CopilotTokenExchanger.ExchangeAsync(
                    _gitHubApiBaseUrl,
                    _gitHubToken,
                    _accountType,
                    _editorVersion,
                    _httpClientFactory,
                    _timeProvider,
                    cancellationToken,
                    detail => LogLeaseFieldClamped(_logger, detail));
            }
            catch (CopilotTokenExchangeException ex) when (ex.IsTransient && attempt < TransientBackoffDelays.Length)
            {
                TimeSpan delay = TransientBackoffDelays[attempt];
                LogRefreshRetry(_logger, attempt + 1, ex.Message, (int)delay.TotalSeconds);
                await Task.Delay(delay, _timeProvider, cancellationToken);
            }
        }
    }

    private readonly record struct OnDemandRefreshOutcome(DateTimeOffset FinishedAt, bool Succeeded);
}
