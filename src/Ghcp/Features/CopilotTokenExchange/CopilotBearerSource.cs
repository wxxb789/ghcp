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
            _scheduleLoop = RunScheduleLoopAsync(ComputeRefreshDelay(lease.RefreshInSeconds), _shutdownCts.Token);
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
            return _current ?? throw new InvalidOperationException("the Copilot bearer source is not initialized");
        }
    }

    private async Task<bool> RefreshOnDemandCoreAsync(CancellationToken cancellationToken)
    {
        Task<bool> sharedTask;
        TaskCompletionSource<bool>? toStart = null;
        lock (_gate)
        {
            if (_inFlightRefresh is not null)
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
                toStart = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                sharedTask = toStart.Task;
                _inFlightRefresh = sharedTask;
            }
        }

        if (toStart is not null)
        {
            _ = ExecuteOnDemandRefreshAsync(toStart);
        }

        _onRefreshCallerEntered?.Invoke();
        return await sharedTask.WaitAsync(cancellationToken);
    }

    private async Task ExecuteOnDemandRefreshAsync(TaskCompletionSource<bool> completion)
    {
        bool succeeded = false;
        try
        {
            CopilotTokenLease lease = await ExchangeWithRetryAsync(_shutdownCts.Token);
            ApplyLease(lease);
            int delaySeconds = (int)ComputeRefreshDelay(lease.RefreshInSeconds).TotalSeconds;
            LogRefreshSucceeded(_logger, delaySeconds);
            succeeded = true;
        }
        catch (OperationCanceledException) when (_shutdownCts.IsCancellationRequested)
        {
        }
        catch (CopilotTokenExchangeException ex)
        {
            LogOnDemandRefreshFailed(_logger, ex.Message);
        }
        finally
        {
            lock (_gate)
            {
                _lastOnDemandRefresh = new OnDemandRefreshOutcome(_timeProvider.GetUtcNow(), succeeded);
                _inFlightRefresh = null;
            }

            completion.TrySetResult(succeeded);
        }
    }

    private async Task RunScheduleLoopAsync(TimeSpan nextDelay, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(nextDelay, _timeProvider, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                CopilotTokenLease lease = await ExchangeWithRetryAsync(cancellationToken);
                ApplyLease(lease);
                nextDelay = ComputeRefreshDelay(lease.RefreshInSeconds);
                LogRefreshSucceeded(_logger, (int)nextDelay.TotalSeconds);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (CopilotTokenExchangeException ex)
            {
                nextDelay = FailureRetryDelay;
                LogScheduledRefreshFailed(_logger, ex.Message, (int)FailureRetryDelay.TotalSeconds);
            }
        }
    }

    private void ApplyLease(CopilotTokenLease lease)
    {
        lock (_gate)
        {
            _current = lease.Bearer;
        }

        if (_showToken)
        {
            _consoleOut.WriteLine($"Copilot token: {lease.Bearer.Token}");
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
