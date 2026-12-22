using Ghcp.Platform;
using Microsoft.Extensions.Logging;

namespace Ghcp.Features.M365BrokerCredential;

public sealed partial class M365BrokerCredential : IDisposable
{
    private static readonly TimeSpan RefreshSkew = TimeSpan.FromMinutes(5);
    private readonly object sync = new();
    private readonly M365BrokerChain chain;
    private readonly TimeProvider time;
    private M365BrokerOptions options;
    private Identity identity = new();
    private Flight? flight;

    public M365BrokerCredential(IEnumerable<IM365TokenBroker> backends, M365BrokerOptions options,
        TimeProvider time, M365BrokerTimeouts? timeouts = null, ILogger? logger = null,
        Action<string>? notice = null, CancellationToken stopping = default)
    {
        this.options = options.Snapshot();
        this.time = time;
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

    public static M365BrokerCredential Create(IServiceProvider services, M365BrokerOptions options,
        Action<string>? notice = null, CancellationToken stopping = default) =>
        new(services.GetServices<IM365TokenBroker>(), options, services.GetRequiredService<TimeProvider>(),
            logger: services.GetService<ILogger<M365BrokerCredential>>(), stopping: stopping, notice: notice);

    public void Dispose() => chain.Dispose();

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
        }

        if (start)
        {
            _ = AcquireAsync(current);
        }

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
            lock (sync)
            {
                // The shared flight is only abandoned when the waiter that leaves last really asked for
                // cancellation on its own token, not merely because its completion raced the result.
                if (--current.Waiters == 0
                    && !current.Completion.Task.IsCompleted
                    && ct.IsCancellationRequested)
                {
                    if (ReferenceEquals(flight, current))
                    {
                        flight = null;
                    }

                    current.Cancelling = current.Cancellation.CancelAsync();
                }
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
            try
            {
                if (item.Cancelling is { } cancelling)
                {
                    await cancelling;
                }
            }
            finally
            {
                item.Cancellation.Dispose();
            }
        }
    }

    private static M365BrokerResult<M365BrokerToken> Cancelled() =>
        M365BrokerResults.Fail<M365BrokerToken>(M365FailureText.Aggregate(M365FailureClass.Cancelled, []));

    private sealed class Identity
    {
        internal string? Pin;
        internal M365BrokerToken? Token;
    }

    private sealed class Flight(M365BrokerOptions options, Identity identity)
    {
        internal M365BrokerOptions Options { get; } = options;
        internal Identity Identity { get; } = identity;
        internal CancellationTokenSource Cancellation { get; } = new();
        internal TaskCompletionSource<M365BrokerResult<M365BrokerToken>> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task? Cancelling;
        internal int Waiters;
    }
}
