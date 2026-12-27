using Ghcp.Features.AccountRegistry;
using Ghcp.Features.AccountRouting;
using Registry = Ghcp.Features.AccountRegistry.AccountRegistry;

namespace Ghcp.Features.DashboardAccounts;

/// <summary>
/// Dashboard device-auth session orchestration (<c>src/accounts/manager.ts:568-818</c>):
/// reservations, the 32-session cap, completion commits through the registry mutation queue,
/// refresh cleanup registration after commit and shutdown abort/await/cleanup semantics.
/// </summary>
public sealed class AccountAuthenticationOrchestrator
{
    public const int MaxAuthenticationSessions = 32;
    public const string SessionNotFoundMessage = "Account authentication session was not found.";
    public const string BeginFailureMessage = "Could not start account authentication.";
    public const string CompletionFailureMessage = "Account authentication failed.";
    public const string TooManySessionsMessage = "Too many account authentication sessions are in progress.";

    private readonly AccountRegistryAccessor _registryAccessor;
    private readonly IAccountAuthenticationFlow _flow;
    private readonly Func<string> _createSessionId;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, InternalSession> _sessions = new(StringComparer.Ordinal);
    private readonly HashSet<Task<AccountAuthenticationSession>> _authenticationStarts = [];
    private readonly HashSet<CancellationTokenSource> _authenticationControllers = [];
    private long _sessionSequence;
    private bool _stopped;
    private Task? _stopTask;

    public AccountAuthenticationOrchestrator(
        AccountRegistryAccessor registryAccessor,
        IAccountAuthenticationFlow flow,
        Func<string>? createSessionId = null)
    {
        ArgumentNullException.ThrowIfNull(registryAccessor);
        ArgumentNullException.ThrowIfNull(flow);
        _registryAccessor = registryAccessor;
        _flow = flow;
        _createSessionId = createSessionId ?? (static () => Guid.NewGuid().ToString("D"));
    }

    public Task<AccountAuthenticationSession> BeginAddAccountAsync(
        AccountAuthenticationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Task<AccountAuthenticationSession> start = StartAccountAuthenticationAsync(request);
        lock (_gate)
        {
            _authenticationStarts.Add(start);
        }

        _ = start.ContinueWith(
            completed =>
            {
                _ = completed.Exception;
                lock (_gate)
                {
                    _authenticationStarts.Remove(completed);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return start;
    }

    public AccountAuthenticationSession? GetAuthenticationSession(string id)
    {
        lock (_gate)
        {
            return _sessions.TryGetValue(id, out InternalSession? session) ? PublicLocked(session) : null;
        }
    }

    public async Task<AccountAuthenticationSession> WaitForAuthenticationAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        Task<AccountAuthenticationSession> settled;
        lock (_gate)
        {
            if (!_sessions.TryGetValue(id, out InternalSession? session))
            {
                throw new AccountManagementException(SessionNotFoundMessage, 404);
            }

            settled = session.Settled;
        }

        return await settled.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task StopAsync()
    {
        lock (_gate)
        {
            return _stopTask ??= StopCoreAsync();
        }
    }

    private async Task StopCoreAsync()
    {
        Registry? registry;
        Task<AccountAuthenticationSession>[] starts;
        Task<AccountAuthenticationSession>[] settled;
        lock (_gate)
        {
            _stopped = true;
            registry = _registryAccessor.Current;
            registry?.BeginStop();
            foreach (CancellationTokenSource controller in _authenticationControllers)
            {
                try
                {
                    controller.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }

            starts = [.. _authenticationStarts];
            settled = [.. _sessions.Values.Select(static session => session.Settled)];
        }

        await Task.WhenAll(starts.Select(IgnoreFaultsAsync)).ConfigureAwait(false);
        await Task.WhenAll(settled.Select(IgnoreFaultsAsync)).ConfigureAwait(false);
        if (registry is not null)
        {
            await registry.StopAsync().ConfigureAwait(false);
        }
    }

    private static async Task IgnoreFaultsAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private async Task<AccountAuthenticationSession> StartAccountAuthenticationAsync(
        AccountAuthenticationRequest request)
    {
        Registry registry;
        string accountName;
        string hostname;
        string? gheDomain;
        CancellationTokenSource controller;
        lock (_gate)
        {
            if (_stopped)
            {
                throw ShuttingDown();
            }

            registry = RequireRegistry();
            if (!registry.RoutingEnabled)
            {
                throw new AccountManagementException(Registry.AddRoutingDisabledMessage, 409);
            }

            accountName = AccountManagementValidation.ParseAccountName(request.AccountName);
            hostname = AccountManagementValidation.ParseHostname(request.Hostname);
            gheDomain = AccountManagementValidation.ParseGheDomain(request.GheDomain);
            if (string.Equals(accountName, AccountRoutingCompiler.ReservedM365Target, StringComparison.Ordinal))
            {
                throw new AccountManagementException(AccountManagementValidation.ReservedM365AddMessage, 409);
            }

            if (string.Equals(hostname, registry.BaseHostname, StringComparison.Ordinal))
            {
                throw new AccountManagementException(
                    AccountManagementValidation.DedicatedHostnameBaseMessage,
                    400);
            }

            if (registry.IsKnownAccount(accountName) || registry.IsAccountReserved(accountName))
            {
                throw new AccountManagementException(
                    $"Account \"{accountName}\" already exists or is being authenticated.",
                    409);
            }

            if (registry.HasHostname(hostname) || registry.IsHostnameReserved(hostname))
            {
                throw new AccountManagementException(
                    $"Hostname \"{hostname}\" is already configured or reserved.",
                    409);
            }

            MakeRoomForAuthenticationSessionLocked(registry);
            registry.ReserveAuthentication(accountName, hostname);
            controller = new CancellationTokenSource();
            _authenticationControllers.Add(controller);
        }

        AccountAuthenticationStart flow;
        try
        {
            flow = await _flow.BeginAsync(
                new AccountAuthenticationStartRequest(accountName, hostname, gheDomain),
                controller.Token).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            RemoveController(controller);
            registry.ReleaseAuthentication(accountName, hostname);
            if (_stopped)
            {
                throw ShuttingDown();
            }

            throw new AccountManagementException(BeginFailureMessage, 502, error);
        }

        if (_stopped)
        {
            await AbortStartedFlowAsync(flow, controller, registry, accountName, hostname).ConfigureAwait(false);
            throw ShuttingDown();
        }

        InternalSession session;
        AccountAuthenticationSession pendingSnapshot;
        lock (_gate)
        {
            if (_stopped)
            {
                session = null!;
                pendingSnapshot = null!;
            }
            else
            {
                session = new InternalSession(
                    _createSessionId(),
                    ++_sessionSequence,
                    accountName,
                    hostname,
                    flow.Authorization,
                    controller);
                pendingSnapshot = PublicLocked(session);
                _sessions.Add(session.Id, session);
                session.Settled = CompleteSessionAsync(session, flow.Completion, gheDomain, registry);
            }
        }

        if (session is null)
        {
            await AbortStartedFlowAsync(flow, controller, registry, accountName, hostname).ConfigureAwait(false);
            throw ShuttingDown();
        }

        return pendingSnapshot;
    }

    private async Task AbortStartedFlowAsync(
        AccountAuthenticationStart flow,
        CancellationTokenSource controller,
        Registry registry,
        string accountName,
        string hostname)
    {
        controller.Cancel();
        try
        {
            AuthenticatedAccount authenticated = await flow.Completion.ConfigureAwait(false);
            authenticated.StopRefresh();
        }
        catch
        {
        }

        RemoveController(controller);
        registry.ReleaseAuthentication(accountName, hostname);
    }

    private async Task<AccountAuthenticationSession> CompleteSessionAsync(
        InternalSession session,
        Task<AuthenticatedAccount> completion,
        string? gheDomain,
        Registry registry)
    {
        try
        {
            AuthenticatedAccount authenticated = await completion.ConfigureAwait(false);
            if (_stopped)
            {
                authenticated.StopRefresh();
                throw ShuttingDown();
            }

            try
            {
                await registry.AddAccountAsync(
                    new AccountRegistryAddRequest(
                        session.AccountName,
                        session.Hostname,
                        gheDomain,
                        authenticated.GitHubToken),
                    authenticated.Runtime,
                    authenticated.StopRefresh,
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                authenticated.StopRefresh();
                throw;
            }

            lock (_gate)
            {
                session.State = "succeeded";
            }
        }
        catch (Exception error)
        {
            lock (_gate)
            {
                session.State = "failed";
                session.Message = error is AccountManagementException management && management.Status == 409
                    ? management.Message
                    : CompletionFailureMessage;
            }
        }
        finally
        {
            RemoveController(session.Controller);
            registry.ReleaseAuthentication(session.AccountName, session.Hostname);
        }

        lock (_gate)
        {
            return PublicLocked(session);
        }
    }

    private void RemoveController(CancellationTokenSource controller)
    {
        lock (_gate)
        {
            _authenticationControllers.Remove(controller);
        }

        controller.Dispose();
    }

    private void MakeRoomForAuthenticationSessionLocked(Registry registry)
    {
        int sessionCount = registry.ReservedAccountCount;
        foreach (InternalSession session in _sessions.Values)
        {
            if (!string.Equals(session.State, "pending", StringComparison.Ordinal))
            {
                sessionCount++;
            }
        }

        if (sessionCount < MaxAuthenticationSessions)
        {
            return;
        }

        foreach (InternalSession session in _sessions.Values.OrderBy(static session => session.Sequence))
        {
            if (string.Equals(session.State, "pending", StringComparison.Ordinal))
            {
                continue;
            }

            _sessions.Remove(session.Id);
            sessionCount--;
            if (sessionCount < MaxAuthenticationSessions)
            {
                return;
            }
        }

        throw new AccountManagementException(TooManySessionsMessage, 429);
    }

    private Registry RequireRegistry() =>
        _registryAccessor.Current
        ?? throw new AccountManagementException(Registry.UnavailableMessage, 409);

    private static AccountManagementException ShuttingDown() =>
        new(Registry.ShuttingDownMessage, 503);

    private static AccountAuthenticationSession PublicLocked(InternalSession session) =>
        new()
        {
            Id = session.Id,
            State = session.State,
            AccountName = session.AccountName,
            Hostname = session.Hostname,
            Authorization = session.Authorization,
            Message = session.Message,
        };

    private sealed class InternalSession(
        string id,
        long sequence,
        string accountName,
        string hostname,
        AccountDeviceAuthorization authorization,
        CancellationTokenSource controller)
    {
        public string Id { get; } = id;

        public long Sequence { get; } = sequence;

        public string AccountName { get; } = accountName;

        public string Hostname { get; } = hostname;

        public AccountDeviceAuthorization Authorization { get; } = authorization;

        public CancellationTokenSource Controller { get; } = controller;

        public string State { get; set; } = "pending";

        public string? Message { get; set; }

        public Task<AccountAuthenticationSession> Settled { get; set; } = Task.FromResult<AccountAuthenticationSession>(null!);
    }
}
