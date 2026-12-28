using Ghcp.Kernel.UpstreamCredentials;
using Ghcp.Platform;
using Microsoft.Extensions.Logging;

namespace Ghcp.Features.M365BrokerCredential;

public sealed partial class M365BrokerCredential : IUpstreamBearerSource, IDisposable
{
    private const int UnavailableCauseLimit = 400;
    private static readonly Uri DefaultEndpoint = new("https://loki.delve.office.com/api/v1/llmapi", UriKind.Absolute);
    private static readonly TimeSpan RefreshSkew = TimeSpan.FromMinutes(5);
    private readonly object sync = new();
    private readonly M365BrokerChain chain;
    private readonly TimeProvider time;
    private M365BrokerOptions options;
    private Uri endpoint;
    private Identity identity = new();
    private Flight? flight;

    public M365BrokerCredential(IEnumerable<IM365TokenBroker> backends, M365BrokerOptions options,
        TimeProvider time, M365BrokerTimeouts? timeouts = null, ILogger? logger = null,
        Action<string>? notice = null, CancellationToken stopping = default)
    {
        this.options = options.Snapshot();
        this.time = time;
        this.endpoint = DefaultEndpoint;
        Action<string>? installNotice = logger is null && notice is null
            ? null
            : text =>
            {
                if (logger is not null)
                {
                    LogInstallNotice(logger, text);
                }

                notice?.Invoke(text);
            };
        chain = new M365BrokerChain(
            backends, time, timeouts ?? M365BrokerTimeouts.Default, stopping, installNotice);
    }

    public string? LastServingBackend { get; private set; }

    public bool HasBackends => chain.HasBackends;

    public bool PlatformSupported => chain.PlatformSupported;

    public string? Username
    {
        get
        {
            lock (sync)
            {
                return identity.Username;
            }
        }
    }

    public string? Tenant
    {
        get
        {
            lock (sync)
            {
                return identity.Tenant;
            }
        }
    }

    public string? HomeAccountId
    {
        get
        {
            lock (sync)
            {
                return identity.HomeAccountId;
            }
        }
    }

    public DateTimeOffset? TokenExpiresAt
    {
        get
        {
            lock (sync)
            {
                return identity.Token?.ExpiresAt;
            }
        }
    }

    public M365BrokerOptions Options
    {
        get
        {
            lock (sync)
            {
                return options;
            }
        }
    }

    public static M365BrokerCredential Create(IServiceProvider services, M365BrokerOptions options,
        Action<string>? notice = null, CancellationToken stopping = default) =>
        new(services.GetServices<IM365TokenBroker>(), options, services.GetRequiredService<TimeProvider>(),
            logger: services.GetService<ILogger<M365BrokerCredential>>(), stopping: stopping, notice: notice);

    public void Dispose()
    {
        lock (sync)
        {
            flight?.Cancel();
        }

        chain.Dispose();
    }

    public Uri ApiBase => endpoint;

    public string? CurrentToken
    {
        get
        {
            lock (sync)
            {
                return identity.Token?.Value;
            }
        }
    }

    public void SetEndpoint(Uri selected)
    {
        ArgumentNullException.ThrowIfNull(selected);
        if (!selected.IsAbsoluteUri)
        {
            throw new ArgumentException("M365 endpoint must be absolute.", nameof(selected));
        }

        lock (sync)
        {
            endpoint = selected;
        }
    }

    public async ValueTask<UpstreamBearer> GetBearerAsync(CancellationToken cancellationToken)
    {
        M365BrokerResult<M365BrokerToken> result = await TokenAsync(cancellationToken);
        if (result.Value is { } token)
        {
            return new UpstreamBearer(endpoint, token.Value, token.ExpiresAt, UpstreamHeaderProfile.M365);
        }

        string cause = result.Failure?.Cause ?? "the selected account could not obtain a gateway token; pick another account";
        cause = M365FailureText.Bound(cause);
        if (cause.Length > UnavailableCauseLimit)
        {
            cause = cause[..UnavailableCauseLimit];
        }

        throw new UpstreamTargetUnavailableException(cause);
    }

    public ValueTask<UpstreamBearer?> RefreshAfterUnauthorizedAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult<UpstreamBearer?>(null);

    public M365BackendInstallState GetInstallState() => chain.GetInstallState();

    public void UpdateOptions(M365BrokerOptions replacement)
    {
        M365BrokerOptions next = replacement.Snapshot();
        lock (sync)
        {
            if (options.Selector != next.Selector || options.UsernameOnly != next.UsernameOnly)
            {
                identity = new Identity();
                flight = null;
            }

            options = next;
        }
    }

    public Task<IReadOnlyList<M365BackendStatus>> StatusAsync(CancellationToken ct = default) =>
        chain.StatusAsync(Snapshot().Options, ct);

    public Task<M365BrokerResult<IReadOnlyList<M365BrokerAccount>>> AccountsAsync(CancellationToken ct = default) =>
        chain.AccountsAsync(Snapshot().Options, ct);

    public Task<M365BrokerResult<M365BackendInstallState>> InstallAsync(
        Action<string>? notice, CancellationToken ct = default) =>
        chain.InstallAsync(notice, ct);

    public async Task<M365BrokerResult<M365BrokerToken>> TokenAsync(CancellationToken ct = default)
    {
        Flight current;
        bool start;
        TokenWaiter waiter;
        CancellationTokenRegistration registration;
        lock (sync)
        {
            if (ct.IsCancellationRequested)
            {
                return Cancelled();
            }

            if (identity.Token is { } token && token.ExpiresAt - time.GetUtcNow() > RefreshSkew)
            {
                return M365BrokerResults.Success<M365BrokerToken>(token);
            }

            start = flight is null;
            current = flight ??= new(options, identity);
            current.Waiters++;
            waiter = new TokenWaiter(this, current);
            // Registered under the same gate as the waiter count: the last caller that cancels cancels
            // the shared flight synchronously, so the chain can never start a fallback or a background
            // install after every caller is gone.
            registration = ct.Register(
                static state => ((TokenWaiter)state!).OnCancelled(),
                waiter,
                useSynchronizationContext: false);
        }

        if (start)
        {
            _ = AcquireAsync(current);
        }

        using (registration)
        {
            try
            {
                return await current.Completion.Task.WaitAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return Cancelled();
            }
            finally
            {
                LeaveWaiter(waiter, ct.IsCancellationRequested);
            }
        }
    }

    /// <summary>
    /// One waiter leaves a flight, and the last cancelling waiter cancels the shared operation inline on
    /// the cancelling thread. Nothing can resume on a continuation between that cancellation and the
    /// chain observing it, so no fallback or background install starts after the caller left.
    /// </summary>
    private void LeaveWaiter(TokenWaiter waiter, bool cancelled)
    {
        lock (sync)
        {
            if (!waiter.Leave())
            {
                return;
            }

            Flight flight = waiter.Flight;
            if (--flight.Waiters != 0 || !cancelled || flight.Completion.Task.IsCompleted)
            {
                return;
            }

            // Cancel BEFORE detaching, both inside sync: M365BrokerDeadline routes cancellation through a
            // non-blocking M365DeadlineGate (waking callerWake and queueing native backend cancel on the
            // thread pool), so Cancellation.Cancel() publishes IsCancellationRequested while this flight is
            // still the one a new caller would join: nothing can observe a detached but uncancelled flight.
            flight.Cancel();
            if (ReferenceEquals(this.flight, flight))
            {
                this.flight = null;
            }
        }
    }

    public async Task<M365BrokerResult<M365BrokerToken>> SignInAsync(CancellationToken ct = default)
    {
        (M365BrokerOptions selected, Identity previous) = Snapshot();
        M365BrokerResult<M365BrokerToken> result = await chain.SignInAsync(selected, () => Volatile.Read(ref previous.Pin), ct);
        if (result.Value is { } token)
        {
            lock (sync)
            {
                identity = new Identity();
                flight = null;
                AdoptIdentityLocked(token);
                LastServingBackend = token.ServingBackend;
            }
        }

        return result;
    }

    private (M365BrokerOptions Options, Identity Identity) Snapshot()
    {
        lock (sync)
        {
            return (options, identity);
        }
    }

    private async Task AcquireAsync(Flight item)
    {
        try
        {
            M365BrokerResult<M365BrokerToken> result = await chain.TokenAsync(item.Options,
                () => Volatile.Read(ref item.Identity.Pin),
                id => Interlocked.CompareExchange(ref item.Identity.Pin, id, null),
                item.Cancellation.Token);
            lock (sync)
            {
                if (ReferenceEquals(flight, item))
                {
                    flight = null;
                    if (result.Value is { } token)
                    {
                        identity.Token = token;
                        AdoptIdentityLocked(token);
                        LastServingBackend = token.ServingBackend;
                    }
                }

                item.Completion.TrySetResult(result);
            }
        }
        catch (Exception error)
        {
            lock (sync)
            {
                if (ReferenceEquals(flight, item))
                {
                    flight = null;
                }

                item.Completion.TrySetException(error);
            }
        }
        finally
        {
            item.Cancellation.Dispose();
        }
    }

    private static M365BrokerResult<M365BrokerToken> Cancelled() =>
        M365BrokerResults.Fail<M365BrokerToken>(M365FailureText.Aggregate(M365FailureClass.Cancelled, []));

    private void AdoptIdentityLocked(M365BrokerToken token)
    {
        if (token.Username is not null)
        {
            identity.Username = token.Username;
        }

        if (token.Tenant is not null)
        {
            identity.Tenant = token.Tenant;
        }

        if (token.HomeAccountId is not null)
        {
            identity.HomeAccountId = token.HomeAccountId;
        }
    }

    private sealed class Identity
    {
        internal string? Pin;
        internal M365BrokerToken? Token;
        internal string? Username;
        internal string? Tenant;
        internal string? HomeAccountId;
    }

    private sealed class Flight(M365BrokerOptions options, Identity identity)
    {
        internal M365BrokerOptions Options { get; } = options;
        internal Identity Identity { get; } = identity;
        internal CancellationTokenSource Cancellation { get; } = new();
        internal TaskCompletionSource<M365BrokerResult<M365BrokerToken>> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Waiters;

        /// <summary>Cancels the shared operation synchronously; downstream deadline gates are non-blocking.</summary>
        internal void Cancel()
        {
            try
            {
                Cancellation.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The flight already published its result and disposed the source.
            }
        }
    }

    private sealed class TokenWaiter(M365BrokerCredential owner, Flight flight)
    {
        private int left;

        internal Flight Flight { get; } = flight;

        internal bool Leave() => Interlocked.Exchange(ref left, 1) == 0;

        internal void OnCancelled() => owner.LeaveWaiter(this, cancelled: true);
    }
}
