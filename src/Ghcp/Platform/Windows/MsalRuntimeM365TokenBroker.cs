using System.Runtime.Versioning;

namespace Ghcp.Platform.Windows;

[SupportedOSPlatform("windows")]
internal sealed partial class MsalRuntimeM365TokenBroker : IM365TokenBroker, IDisposable
{
    private const string RedirectUriPrefix = "ms-appx-web://Microsoft.AAD.BrokerPlugin/";
    private const bool RetainDiscoverStartFailureCookie = true;

    private readonly MsalRuntimeAbi abi;
    private readonly IMsalRuntimeProvisioner provisioner;
    private readonly TimeProvider time;
    private readonly TimeSpan callTimeout;
    private readonly TimeSpan signInTimeout;
    private readonly bool keepStartErrorCookie;
    private readonly Action? afterAdmissionRelease;
    private readonly BrokerAccountCache accounts;
    private readonly BrokerAbandonment abandonment = new();
    private readonly MsalRuntimeProcessLifetime processLifetime;
    private readonly object cacheSync = new();
    private readonly object lifetimeSync = new();
    private readonly SemaphoreSlim startupGate = new(1, 1);
    private long ignoredAccounts;
    private bool started;
    private M365BrokerFailure? startupFailure;
    private bool admissionClosed;
    private bool shutdownDone;
    private int disposed;

    internal MsalRuntimeM365TokenBroker(IAppDataLocation location, Func<HttpClient> clientFactory, TimeProvider time)
        : this(
            location, clientFactory, time, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(120),
            TimeSpan.FromSeconds(120), TimeSpan.FromMinutes(10), AuthenticodeVerifier.RevocationMode.Online,
            null, null, null, null, null, null, false)
    {
    }

    internal MsalRuntimeM365TokenBroker(
        IAppDataLocation location,
        Func<HttpClient> clientFactory,
        TimeProvider time,
        TimeSpan callTimeout,
        TimeSpan signInTimeout,
        TimeSpan fetchTimeout,
        TimeSpan backoff,
        AuthenticodeVerifier.RevocationMode revocation,
        Uri? primaryFeed,
        Uri? fallbackFeed,
        Func<Uri, bool>? allowedRedirect,
        Func<string, nint, AuthenticodeVerifier.RevocationMode, bool, AuthenticodeVerifier.Outcome>? verifier,
        Func<string, MsalRuntimePins.Entry, MsalRuntimeModule>? loaderFactory,
        MsalRuntimeAbi? abi,
        bool keepStartErrorCookie,
        string? packageSha256 = null)
        : this(
            abi ?? MsalRuntimeNative.Instance,
            new MsalRuntimeProvisioner(
                location.GetAppDirectory(), clientFactory, time, abi, null, fetchTimeout, backoff, revocation,
                primaryFeed, fallbackFeed, allowedRedirect, packageSha256, verifier, loaderFactory),
            time, callTimeout, signInTimeout, keepStartErrorCookie)
    {
    }

    internal MsalRuntimeM365TokenBroker(
        MsalRuntimeAbi abi,
        IMsalRuntimeProvisioner provisioner,
        TimeProvider time,
        TimeSpan callTimeout,
        TimeSpan signInTimeout,
        bool keepStartErrorCookie = false,
        Action? afterAdmissionRelease = null)
    {
        this.abi = abi;
        this.provisioner = provisioner;
        this.time = time;
        this.processLifetime = MsalRuntimeProcessLifetime.For(abi);
        this.callTimeout = callTimeout;
        this.signInTimeout = signInTimeout;
        this.keepStartErrorCookie = keepStartErrorCookie;
        this.afterAdmissionRelease = afterAdmissionRelease;
        accounts = new BrokerAccountCache(null, ReleaseAccount);
    }

    public string Name => "msal";

    public string? PinnedVersion => MsalRuntimePins.Version;

    public ValueTask<M365BackendInstallState> VerifyInstalledAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult(provisioner.VerifyInstalled(cancellationToken));

    internal long IgnoredAccounts => Interlocked.Read(ref ignoredAccounts);

    internal static M365FailureClass ClassifyStatus(int status) =>
        status switch
        {
            2 or 12 or 13 or 16 or 18 => M365FailureClass.InteractionRequired,
            7 or 8 => M365FailureClass.Cancelled,
            _ => M365FailureClass.Backend,
        };

    public async ValueTask<M365BackendAvailability> GetAvailabilityAsync(CancellationToken cancellationToken)
    {
        if (abandonment.Disabled)
        {
            return new M365BackendAvailability(
                M365AvailabilityKind.Unavailable, "MSALRuntime abandoned operation limit reached; restart ghcp");
        }

        OperationAdmission? admission = TryAdmitOperation();
        if (admission is null)
        {
            return new M365BackendAvailability(M365AvailabilityKind.Unavailable, "MSALRuntime broker disposed");
        }

        try
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Availability reporting is read-only: it never deletes a rejected cached image nor
                // records a backoff, so `m365 status` cannot change what a later request observes.
                M365BrokerResult<MsalRuntimeModule> ready = await EnsureStartedAsync(
                    readOnly: true, cancellationToken);
                if (ready.Failure is { } failure)
                {
                    return new M365BackendAvailability(
                        failure.Class == M365FailureClass.Installable
                            ? M365AvailabilityKind.Installable
                            : M365AvailabilityKind.Unavailable,
                        failure.Cause,
                        failure.Code);
                }

                return new M365BackendAvailability(M365AvailabilityKind.Ready);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new M365BackendAvailability(M365AvailabilityKind.Unavailable, "MSALRuntime availability cancelled");
            }
        }
        finally
        {
            admission.Release();
        }
    }

    /// <summary>
    /// Read-only availability for <c>debug</c>/<c>m365 status</c>: derived from the on-disk image
    /// verification, so reporting it never loads the native runtime or calls <c>Startup</c>.
    /// </summary>
    public ValueTask<M365BackendAvailability> InspectAvailabilityAsync(CancellationToken cancellationToken)
    {
        if (abandonment.Disabled)
        {
            return ValueTask.FromResult(new M365BackendAvailability(
                M365AvailabilityKind.Unavailable, "MSALRuntime abandoned operation limit reached; restart ghcp"));
        }

        lock (lifetimeSync)
        {
            if (startupFailure is { } failed)
            {
                return ValueTask.FromResult(new M365BackendAvailability(
                    M365AvailabilityKind.Unavailable, failed.Cause, failed.Code));
            }
        }

        M365BackendInstallState install = provisioner.VerifyInstalled(cancellationToken);
        return ValueTask.FromResult(install.Kind switch
        {
            M365InstallKind.Installed when install.Verified is true => new M365BackendAvailability(M365AvailabilityKind.Ready),
            M365InstallKind.Installed => new M365BackendAvailability(
                M365AvailabilityKind.Installable,
                install.Cause ?? "installed MSALRuntime failed verification; reinstall"),
            M365InstallKind.Installing => new M365BackendAvailability(
                M365AvailabilityKind.Installable, "installation in progress"),
            M365InstallKind.NotInstalled => new M365BackendAvailability(
                M365AvailabilityKind.Installable, "native library is not installed"),
            _ => new M365BackendAvailability(
                M365AvailabilityKind.Unavailable, install.Cause ?? "MSALRuntime is not available on this platform"),
        });
    }

    public M365BackendInstallState GetInstallState() => provisioner.GetInstallState();

    public ValueTask<M365BrokerResult<M365BackendInstallState>> InstallAsync(
        Action<string>? notice, CancellationToken cancellationToken) =>
        provisioner.InstallAsync(notice, cancellationToken);

    public ValueTask<M365BrokerResult<M365BackendInstallState>> InstallInBackgroundAsync(
        Action<string>? notice, CancellationToken cancellationToken) =>
        provisioner.InstallInBackgroundAsync(notice, cancellationToken);

    public async ValueTask<M365BrokerResult<IReadOnlyList<M365BrokerAccount>>> ListAccountsAsync(
        CancellationToken cancellationToken)
    {
        if (abandonment.Disabled)
        {
            return M365BrokerResults.Fail<IReadOnlyList<M365BrokerAccount>>(
                M365FailureClass.Unavailable, "MSALRuntime abandoned operation limit reached; restart ghcp");
        }

        OperationAdmission? admission = TryAdmitOperation();
        if (admission is null)
        {
            return M365BrokerResults.Fail<IReadOnlyList<M365BrokerAccount>>(
                M365FailureClass.Unavailable, "MSALRuntime broker disposed");
        }

        try
        {
            M365BrokerResult<MsalRuntimeModule> ready = await EnsureStartedAsync(readOnly: false, cancellationToken);
            if (ready.Failure is { } failure)
            {
                return M365BrokerResults.Fail<IReadOnlyList<M365BrokerAccount>>(failure);
            }

            var batch = new AccountBatch(DiscardAccount);
            var operation = new MsalRuntimeOperation<AccountBatch>(
                abi, abandonment,
                ReadDiscoverError,
                result => ReadDiscoverResult(result, batch),
                ReleaseDiscoverAccountsResult,
                static () => { },
                RetainDiscoverStartFailureCookie,
                batch.Dispose,
                admission.Release,
                processLifetime.ObserveCallback);
            admission.Retain();
            M365BrokerResult<AccountBatch> result = await operation.RunAsync(
                cookie =>
                {
                    nint error = abi.DiscoverAccountsAsync(
                        M365BrokerParameters.ClientId, NewCorrelationId(),
                        MsalRuntimeCompletion.CallbackPointer, cookie, out nint asyncHandle);
                    return (error, asyncHandle);
                },
                callTimeout, time, cancellationToken);

            if (result.Failure is { } discoveredFailure)
            {
                return M365BrokerResults.Fail<IReadOnlyList<M365BrokerAccount>>(discoveredFailure);
            }

            using AccountBatch discovered = result.Value!;
            M365BrokerResult<IReadOnlyList<M365BrokerAccount>> outcome;
            lock (cacheSync)
            {
                if (Volatile.Read(ref disposed) != 0)
                {
                    outcome = M365BrokerResults.Fail<IReadOnlyList<M365BrokerAccount>>(
                        M365FailureClass.Unavailable, "MSALRuntime broker disposed");
                }
                else
                {
                    var keys = new HashSet<string>(StringComparer.Ordinal);
                    var mapped = new List<M365BrokerAccount>();
                    for (int index = 0; index < discovered.Count; index++)
                    {
                        M365BrokerAccount account = discovered.AccountAt(index);
                        if (string.IsNullOrEmpty(account.HomeAccountId) || !keys.Add(account.HomeAccountId))
                        {
                            continue;
                        }

                        if (accounts.Find(account.HomeAccountId) is { } old)
                        {
                            accounts.Evict(account.HomeAccountId, old);
                        }

                        nint handle = discovered.Take(index);
                        if (handle == 0)
                        {
                            continue;
                        }

                        accounts.Remember(account.HomeAccountId, handle);
                        mapped.Add(account);
                    }

                    accounts.RetainOnly(keys);
                    outcome = M365BrokerResults.Success<IReadOnlyList<M365BrokerAccount>>(mapped);
                }
            }

            return outcome;
        }
        finally
        {
            admission.Release();
        }
    }

    public async ValueTask<M365BrokerResult<M365BrokerToken>> AcquireSilentAsync(
        string homeAccountId, CancellationToken cancellationToken)
    {
        if (abandonment.Disabled)
        {
            return M365BrokerResults.Fail<M365BrokerToken>(
                M365FailureClass.Unavailable, "MSALRuntime abandoned operation limit reached; restart ghcp");
        }

        OperationAdmission? admission = TryAdmitOperation();
        if (admission is null)
        {
            return M365BrokerResults.Fail<M365BrokerToken>(
                M365FailureClass.Unavailable, "MSALRuntime broker disposed");
        }

        try
        {
            M365BrokerResult<MsalRuntimeModule> ready = await EnsureStartedAsync(readOnly: false, cancellationToken);
            if (ready.Failure is { } failure)
            {
                return M365BrokerResults.Fail<M365BrokerToken>(failure);
            }

            BrokerAccountCache.AccountEntry? entry = accounts.Find(homeAccountId);
            BrokerAccountCache.Borrow? borrow = entry?.TryBorrow();
            if (borrow is null)
            {
                M365BrokerResult<IReadOnlyList<M365BrokerAccount>> listed = await ListAccountsAsync(cancellationToken);
                if (listed.Failure is { } listedFailure)
                {
                    return M365BrokerResults.Fail<M365BrokerToken>(listedFailure);
                }

                entry = accounts.Find(homeAccountId);
                borrow = entry?.TryBorrow();
                if (borrow is null)
                {
                    return M365BrokerResults.Fail<M365BrokerToken>(
                        M365FailureClass.NoUniqueAccount, "pinned account not found");
                }
            }

            return await ExecuteTokenAsync(
                admission, borrow, entry, homeAccountId, interactive: false, loginHint: null, cancellationToken);
        }
        finally
        {
            admission.Release();
        }
    }

    public async ValueTask<M365BrokerResult<M365BrokerToken>> SignInAsync(
        M365BrokerAccount? account, string? loginHint, CancellationToken cancellationToken)
    {
        if (abandonment.Disabled)
        {
            return M365BrokerResults.Fail<M365BrokerToken>(
                M365FailureClass.Unavailable, "MSALRuntime abandoned operation limit reached; restart ghcp");
        }

        OperationAdmission? admission = TryAdmitOperation();
        if (admission is null)
        {
            return M365BrokerResults.Fail<M365BrokerToken>(
                M365FailureClass.Unavailable, "MSALRuntime broker disposed");
        }

        try
        {
            M365BrokerResult<MsalRuntimeModule> ready = await EnsureStartedAsync(readOnly: false, cancellationToken);
            if (ready.Failure is { } failure)
            {
                return M365BrokerResults.Fail<M365BrokerToken>(failure);
            }

            if (account is null)
            {
                return await ExecuteTokenAsync(
                    admission, borrow: null, entry: null, homeAccountId: null, interactive: true, loginHint,
                    cancellationToken);
            }

            string homeAccountId = account.HomeAccountId;
            BrokerAccountCache.AccountEntry? entry = accounts.Find(homeAccountId);
            BrokerAccountCache.Borrow? borrow = entry?.TryBorrow();
            if (borrow is null)
            {
                M365BrokerResult<IReadOnlyList<M365BrokerAccount>> listed = await ListAccountsAsync(cancellationToken);
                if (listed.Failure is { } listedFailure)
                {
                    return M365BrokerResults.Fail<M365BrokerToken>(listedFailure);
                }

                entry = accounts.Find(homeAccountId);
                borrow = entry?.TryBorrow();
                if (borrow is null)
                {
                    return M365BrokerResults.Fail<M365BrokerToken>(
                        M365FailureClass.NoUniqueAccount, "pinned account not found");
                }
            }

            return await ExecuteTokenAsync(
                admission, borrow, entry, homeAccountId, interactive: true, loginHint: null, cancellationToken);
        }
        finally
        {
            admission.Release();
        }
    }

    public void Dispose()
    {
        lock (lifetimeSync)
        {
            if (disposed != 0)
            {
                return;
            }

            disposed = 1;
            admissionClosed = true;
        }

        lock (cacheSync)
        {
            accounts.Dispose();
        }

        provisioner.Dispose();

        bool releaseBroker;
        lock (lifetimeSync)
        {
            releaseBroker = started;
            started = false;
        }

        if (releaseBroker)
        {
            processLifetime.ReleaseBroker();
        }

        // Only the brief state transitions above take lifetimeSync: a stalled native Startup
        // holds startupGate, never lifetimeSync, so Dispose always returns.
        TryCompleteShutdown();
    }

    private void TryCompleteShutdown()
    {
        lock (lifetimeSync)
        {
            if (!admissionClosed || shutdownDone)
            {
                return;
            }
        }

        if (processLifetime.TryCompleteShutdown(abi.Shutdown))
        {
            lock (lifetimeSync)
            {
                shutdownDone = true;
            }
        }
    }

    private OperationAdmission? TryAdmitOperation()
    {
        lock (lifetimeSync)
        {
            if (admissionClosed)
            {
                return null;
            }

            processLifetime.EnterOperation();
            return new OperationAdmission(this);
        }
    }

    private void ReleaseAdmission()
    {
        lock (lifetimeSync)
        {
            processLifetime.LeaveOperation();
        }

        // The last operation in the process can finish a shutdown a disposed peer deferred,
        // even when this broker is still open and never registered as a live native user.
        if (processLifetime.TryCompleteShutdown(abi.Shutdown))
        {
            lock (lifetimeSync)
            {
                if (admissionClosed)
                {
                    shutdownDone = true;
                }
            }
        }

        afterAdmissionRelease?.Invoke();
    }

    private async ValueTask<M365BrokerResult<M365BrokerToken>> ExecuteTokenAsync(
        OperationAdmission admission,
        BrokerAccountCache.Borrow? borrow,
        BrokerAccountCache.AccountEntry? entry,
        string? homeAccountId,
        bool interactive,
        string? loginHint,
        CancellationToken cancellationToken)
    {
        nint parameters = 0;
        M365BrokerResult<M365BrokerToken>? setupFailure;
        try
        {
            setupFailure = ConfigureParameters(ref parameters, interactive, borrow);
        }
        catch (Exception)
        {
            // A throwing setup call must not keep the native parameters or the borrowed account alive.
            ReleaseParameters(parameters);
            borrow?.Dispose();
            throw;
        }

        if (setupFailure is not null)
        {
            ReleaseParameters(parameters);
            borrow?.Dispose();
            return setupFailure;
        }

        var operation = new MsalRuntimeOperation<M365BrokerToken>(
            abi, abandonment,
            ReadAuthError,
            ReadTokenResult,
            ReleaseAuthResult,
            () =>
            {
                ReleaseParameters(parameters);
                borrow?.Dispose();
            },
            keepStartErrorCookie,
            releaseAdmission: admission.Release,
            onCallback: processLifetime.ObserveCallback);
        admission.Retain();

        return await ExecuteOperationAsync(operation, parameters, borrow, entry, homeAccountId, interactive, loginHint,
            cancellationToken);
    }

    /// <summary>Configures the native auth parameters, reporting the first setup call that failed.</summary>
    private M365BrokerResult<M365BrokerToken>? ConfigureParameters(
        ref nint parameters, bool interactive, BrokerAccountCache.Borrow? borrow)
    {
        nint createError = abi.CreateAuthParameters(
            M365BrokerParameters.ClientId, M365BrokerParameters.Authority, out parameters);
        if (createError != 0)
        {
            return M365BrokerResults.Fail<M365BrokerToken>(ReadError(createError));
        }

        nint scopeError = abi.SetRequestedScopes(parameters, M365BrokerParameters.Scope);
        if (scopeError != 0)
        {
            return M365BrokerResults.Fail<M365BrokerToken>(ReadError(scopeError));
        }

        nint redirectError = abi.SetRedirectUri(parameters, RedirectUriPrefix + M365BrokerParameters.ClientId);
        if (redirectError != 0)
        {
            return M365BrokerResults.Fail<M365BrokerToken>(ReadError(redirectError));
        }

        if (interactive && borrow is not null)
        {
            nint promptError = abi.SetAdditionalParameter(parameters, "prompt", "select_account");
            if (promptError != 0)
            {
                return M365BrokerResults.Fail<M365BrokerToken>(ReadError(promptError));
            }
        }

        return null;
    }

    private async ValueTask<M365BrokerResult<M365BrokerToken>> ExecuteOperationAsync(
        MsalRuntimeOperation<M365BrokerToken> operation,
        nint parameters,
        BrokerAccountCache.Borrow? borrow,
        BrokerAccountCache.AccountEntry? entry,
        string? homeAccountId,
        bool interactive,
        string? loginHint,
        CancellationToken cancellationToken)
    {
        M365BrokerResult<M365BrokerToken> result = await operation.RunAsync(
            cookie =>
            {
                string correlationId = NewCorrelationId();
                if (!interactive)
                {
                    nint error = abi.AcquireTokenSilentlyAsync(
                        parameters, correlationId, borrow!.Handle,
                        MsalRuntimeCompletion.CallbackPointer, cookie, out nint asyncHandle);
                    return (error, asyncHandle);
                }

                nint window = abi.GetConsoleWindow();
                if (window == 0)
                {
                    window = abi.GetForegroundWindow();
                }

                if (borrow is not null)
                {
                    nint error = abi.AcquireTokenInteractivelyAsync(
                        window, parameters, correlationId, borrow.Handle,
                        MsalRuntimeCompletion.CallbackPointer, cookie, out nint asyncHandle);
                    return (error, asyncHandle);
                }

                nint signInError = abi.SignInInteractivelyAsync(
                    window, parameters, correlationId, loginHint ?? "",
                    MsalRuntimeCompletion.CallbackPointer, cookie, out nint signInAsync);
                return (signInError, signInAsync);
            },
            interactive ? signInTimeout : callTimeout,
            time,
            cancellationToken);

        if (result.Failure is not null && entry is not null && homeAccountId is not null)
        {
            lock (cacheSync)
            {
                if (ReferenceEquals(accounts.Find(homeAccountId), entry))
                {
                    accounts.Evict(homeAccountId, entry);
                }
            }
        }

        return result;
    }

    private void ReleaseParameters(nint parameters)
    {
        if (parameters == 0)
        {
            return;
        }

        ReleaseReturned(abi.ReleaseAuthParameters(parameters));
    }

    private void ReleaseAuthResult(nint resultHandle)
    {
        if (resultHandle != 0)
        {
            ReleaseReturned(abi.ReleaseAuthResult(resultHandle));
        }
    }

    private void ReleaseDiscoverAccountsResult(nint resultHandle)
    {
        if (resultHandle != 0)
        {
            ReleaseReturned(abi.ReleaseDiscoverAccountsResult(resultHandle));
        }
    }

    private void ReleaseReturned(nint errorHandle)
    {
        if (errorHandle != 0)
        {
            _ = abi.ReleaseError(errorHandle);
        }
    }

    private void ReleaseAccount(nint handle)
    {
        if (handle != 0)
        {
            ReleaseReturned(abi.ReleaseAccount(handle));
        }
    }

    private void DiscardAccount(nint handle)
    {
        if (handle == 0)
        {
            return;
        }

        string key = "\0discard-" + Guid.NewGuid().ToString("N");
        accounts.Remember(key, handle);
        if (accounts.Find(key) is { } entry)
        {
            accounts.Evict(key, entry);
        }
    }

    private static string NewCorrelationId() => Guid.NewGuid().ToString("D");

    private unsafe delegate nint StringGetter(nint target, char* buffer, int* bufferSize);

    private sealed class OperationAdmission(MsalRuntimeM365TokenBroker broker)
    {
        private int references = 1;

        internal void Retain() => Interlocked.Increment(ref references);

        internal void Release()
        {
            if (Interlocked.Decrement(ref references) == 0)
            {
                broker.ReleaseAdmission();
            }
        }
    }

    private sealed class AccountBatch(Action<nint> discard) : IDisposable
    {
        private readonly object sync = new();
        private readonly List<(M365BrokerAccount Account, nint Handle)> items = [];

        internal int Count
        {
            get
            {
                lock (sync)
                {
                    return items.Count;
                }
            }
        }

        internal void Add(nint handle)
        {
            lock (sync)
            {
                items.Add((new M365BrokerAccount("", "", ""), handle));
            }
        }

        internal void SetAccount(int index, M365BrokerAccount account)
        {
            lock (sync)
            {
                items[index] = (account, items[index].Handle);
            }
        }

        internal M365BrokerAccount AccountAt(int index)
        {
            lock (sync)
            {
                return items[index].Account;
            }
        }

        internal nint Take(int index)
        {
            lock (sync)
            {
                (M365BrokerAccount account, nint handle) = items[index];
                items[index] = (account, 0);
                return handle;
            }
        }

        public void Dispose()
        {
            List<nint> handles = [];
            lock (sync)
            {
                foreach ((_, nint handle) in items)
                {
                    if (handle != 0)
                    {
                        handles.Add(handle);
                    }
                }

                items.Clear();
            }

            foreach (nint handle in handles)
            {
                discard(handle);
            }
        }
    }
}
