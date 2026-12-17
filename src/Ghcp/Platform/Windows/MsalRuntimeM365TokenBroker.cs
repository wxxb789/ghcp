using System.Globalization;
using System.Runtime.Versioning;

namespace Ghcp.Platform.Windows;

[SupportedOSPlatform("windows")]
internal sealed class MsalRuntimeM365TokenBroker : IM365TokenBroker, IDisposable
{
    private const string RedirectUriPrefix = "ms-appx-web://Microsoft.AAD.BrokerPlugin/";

    private readonly MsalRuntimeAbi abi;
    private readonly IMsalRuntimeProvisioner provisioner;
    private readonly TimeProvider time;
    private readonly TimeSpan callTimeout;
    private readonly TimeSpan signInTimeout;
    private readonly bool keepStartErrorCookie;
    private readonly BrokerAccountCache accounts;
    private readonly BrokerAbandonment abandonment = new();
    private readonly object cacheSync = new();
    private readonly object startupSync = new();
    private long ignoredAccounts;
    private bool started;
    private string? startupFailure;
    private bool disposed;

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
        bool keepStartErrorCookie = false)
    {
        this.abi = abi;
        this.provisioner = provisioner;
        this.time = time;
        this.callTimeout = callTimeout;
        this.signInTimeout = signInTimeout;
        this.keepStartErrorCookie = keepStartErrorCookie;
        accounts = new BrokerAccountCache(null, ReleaseAccount);
    }

    public string Name => "msal";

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

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            M365BrokerResult<MsalRuntimeModule> ready = await EnsureStartedAsync(cancellationToken);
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

    public M365BackendInstallState GetInstallState() => provisioner.GetInstallState();

    public ValueTask<M365BrokerResult<M365BackendInstallState>> InstallAsync(
        Action<string>? notice, CancellationToken cancellationToken) =>
        provisioner.InstallAsync(notice, cancellationToken);

    public async ValueTask<M365BrokerResult<IReadOnlyList<M365BrokerAccount>>> ListAccountsAsync(
        CancellationToken cancellationToken)
    {
        if (abandonment.Disabled)
        {
            return M365BrokerResults.Fail<IReadOnlyList<M365BrokerAccount>>(
                M365FailureClass.Unavailable, "MSALRuntime abandoned operation limit reached; restart ghcp");
        }

        M365BrokerResult<MsalRuntimeModule> ready = await EnsureStartedAsync(cancellationToken);
        if (ready.Failure is { } failure)
        {
            return M365BrokerResults.Fail<IReadOnlyList<M365BrokerAccount>>(failure);
        }

        var batch = new AccountBatch(DiscardAccount);
        try
        {
            var operation = new MsalRuntimeOperation<AccountBatch>(
                abi, abandonment,
                ReadDiscoverError,
                result => ReadDiscoverResult(result, batch),
                ReleaseDiscoverAccountsResult,
                static () => { },
                keepStartErrorCookie);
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

            lock (cacheSync)
            {
                if (disposed)
                {
                    return M365BrokerResults.Fail<IReadOnlyList<M365BrokerAccount>>(
                        M365FailureClass.Unavailable, "MSALRuntime broker disposed");
                }

                var keys = new HashSet<string>(StringComparer.Ordinal);
                var mapped = new List<M365BrokerAccount>();
                for (int index = 0; index < batch.Count; index++)
                {
                    M365BrokerAccount account = batch.AccountAt(index);
                    if (string.IsNullOrEmpty(account.HomeAccountId) || !keys.Add(account.HomeAccountId))
                    {
                        continue;
                    }

                    if (accounts.Find(account.HomeAccountId) is { } old)
                    {
                        accounts.Evict(account.HomeAccountId, old);
                    }

                    nint handle = batch.Take(index);
                    if (handle == 0)
                    {
                        continue;
                    }

                    accounts.Remember(account.HomeAccountId, handle);
                    mapped.Add(account);
                }

                accounts.RetainOnly(keys);
                return M365BrokerResults.Success<IReadOnlyList<M365BrokerAccount>>(mapped);
            }
        }
        finally
        {
            batch.Dispose();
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

        M365BrokerResult<MsalRuntimeModule> ready = await EnsureStartedAsync(cancellationToken);
        if (ready.Failure is { } failure)
        {
            return M365BrokerResults.Fail<M365BrokerToken>(failure);
        }

        BrokerAccountCache.AccountEntry? entry = accounts.Find(homeAccountId);
        BrokerAccountCache.Borrow? borrow = accounts.TryBorrow(homeAccountId);
        if (borrow is null)
        {
            M365BrokerResult<IReadOnlyList<M365BrokerAccount>> listed = await ListAccountsAsync(cancellationToken);
            if (listed.Failure is { } listedFailure)
            {
                return M365BrokerResults.Fail<M365BrokerToken>(listedFailure);
            }

            entry = accounts.Find(homeAccountId);
            borrow = accounts.TryBorrow(homeAccountId);
            if (borrow is null)
            {
                return M365BrokerResults.Fail<M365BrokerToken>(
                    M365FailureClass.NoUniqueAccount, "pinned account not found");
            }
        }

        return await ExecuteTokenAsync(
            borrow, entry, homeAccountId, interactive: false, loginHint: null, cancellationToken);
    }

    public async ValueTask<M365BrokerResult<M365BrokerToken>> SignInAsync(
        M365BrokerAccount? account, string? loginHint, CancellationToken cancellationToken)
    {
        if (abandonment.Disabled)
        {
            return M365BrokerResults.Fail<M365BrokerToken>(
                M365FailureClass.Unavailable, "MSALRuntime abandoned operation limit reached; restart ghcp");
        }

        M365BrokerResult<MsalRuntimeModule> ready = await EnsureStartedAsync(cancellationToken);
        if (ready.Failure is { } failure)
        {
            return M365BrokerResults.Fail<M365BrokerToken>(failure);
        }

        if (account is null)
        {
            return await ExecuteTokenAsync(
                borrow: null, entry: null, homeAccountId: null, interactive: true, loginHint, cancellationToken);
        }

        string homeAccountId = account.HomeAccountId;
        BrokerAccountCache.AccountEntry? entry = accounts.Find(homeAccountId);
        BrokerAccountCache.Borrow? borrow = accounts.TryBorrow(homeAccountId);
        if (borrow is null)
        {
            M365BrokerResult<IReadOnlyList<M365BrokerAccount>> listed = await ListAccountsAsync(cancellationToken);
            if (listed.Failure is { } listedFailure)
            {
                return M365BrokerResults.Fail<M365BrokerToken>(listedFailure);
            }

            entry = accounts.Find(homeAccountId);
            borrow = accounts.TryBorrow(homeAccountId);
            if (borrow is null)
            {
                return M365BrokerResults.Fail<M365BrokerToken>(
                    M365FailureClass.NoUniqueAccount, "pinned account not found");
            }
        }

        return await ExecuteTokenAsync(
            borrow, entry, homeAccountId, interactive: true, loginHint: null, cancellationToken);
    }

    public void Dispose()
    {
        lock (cacheSync)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            accounts.Dispose();
        }

        provisioner.Dispose();
        if (Volatile.Read(ref started) && abandonment.Outstanding == 0)
        {
            try
            {
                abi.Shutdown();
            }
            catch (Exception)
            {
            }

            started = false;
        }
    }

    private async ValueTask<M365BrokerResult<MsalRuntimeModule>> EnsureStartedAsync(CancellationToken cancellationToken)
    {
        M365BrokerResult<MsalRuntimeModule> prepared = await provisioner.AcquireModuleAsync(cancellationToken);
        if (prepared.Failure is { } failure)
        {
            return M365BrokerResults.Fail<MsalRuntimeModule>(failure);
        }

        lock (startupSync)
        {
            if (disposed)
            {
                return M365BrokerResults.Fail<MsalRuntimeModule>(M365FailureClass.Unavailable, "MSALRuntime broker disposed");
            }

            if (startupFailure is { } failed)
            {
                return M365BrokerResults.Fail<MsalRuntimeModule>(M365FailureClass.Unavailable, failed);
            }

            if (!started)
            {
                string? missing = MsalRuntimeSelfCheck.Check(abi, prepared.Value!.Handle);
                if (missing is not null)
                {
                    startupFailure = "MSALRuntime self-check failed: missing export " + missing;
                    return M365BrokerResults.Fail<MsalRuntimeModule>(
                        M365FailureClass.Unavailable, startupFailure);
                }

                nint startupError = abi.Startup();
                if (startupError != 0)
                {
                    M365BrokerFailure decoded = ReadError(startupError);
                    startupFailure = "MSALRuntime Startup failed (status " + decoded.Code + ")";
                    return M365BrokerResults.Fail<MsalRuntimeModule>(
                        M365FailureClass.Unavailable, startupFailure, decoded.Code);
                }

                abi.SetIsPiiEnabled(0);
                started = true;
            }

            return M365BrokerResults.Success(prepared.Value!);
        }
    }

    private async ValueTask<M365BrokerResult<M365BrokerToken>> ExecuteTokenAsync(
        BrokerAccountCache.Borrow? borrow,
        BrokerAccountCache.AccountEntry? entry,
        string? homeAccountId,
        bool interactive,
        string? loginHint,
        CancellationToken cancellationToken)
    {
        nint parameters = 0;
        M365BrokerResult<M365BrokerToken>? setupFailure = null;
        nint createError = abi.CreateAuthParameters(
            M365BrokerParameters.ClientId, M365BrokerParameters.Authority, out parameters);
        if (createError != 0)
        {
            M365BrokerFailure failure = ReadError(createError);
            setupFailure = M365BrokerResults.Fail<M365BrokerToken>(failure);
        }
        else
        {
            nint scopeError = abi.SetRequestedScopes(parameters, M365BrokerParameters.Scope);
            if (scopeError != 0)
            {
                setupFailure = M365BrokerResults.Fail<M365BrokerToken>(ReadError(scopeError));
            }
            else
            {
                nint redirectError = abi.SetRedirectUri(
                    parameters, RedirectUriPrefix + M365BrokerParameters.ClientId);
                if (redirectError != 0)
                {
                    setupFailure = M365BrokerResults.Fail<M365BrokerToken>(ReadError(redirectError));
                }
            }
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
            keepStartErrorCookie);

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

    private M365BrokerResult<M365BrokerToken> ReadTokenResult(nint resultHandle)
    {
        unsafe
        {
            nint callError = abi.GetError(resultHandle, out nint errorHandle);
            if (callError != 0)
            {
                _ = abi.ReleaseError(callError);
                return M365BrokerResults.Fail<M365BrokerToken>(
                    M365FailureClass.Backend, "MSALRuntime result error could not be read");
            }

            if (errorHandle != 0)
            {
                return M365BrokerResults.Fail<M365BrokerToken>(ReadError(errorHandle));
            }

            M365BrokerResult<string> token = ReadString(
                resultHandle, (target, buffer, size) => abi.GetAccessToken(target, buffer, size));
            if (token.Failure is { } tokenFailure)
            {
                return M365BrokerResults.Fail<M365BrokerToken>(tokenFailure);
            }

            if (string.IsNullOrEmpty(token.Value))
            {
                return M365BrokerResults.Fail<M365BrokerToken>(
                    M365FailureClass.Backend, "MSALRuntime returned an empty token");
            }

            long expiresOn = 0;
            nint expiryError = abi.GetExpiresOn(resultHandle, &expiresOn);
            if (expiryError != 0)
            {
                _ = abi.ReleaseError(expiryError);
            }

            DateTimeOffset expiry = expiresOn > 0 && expiresOn <= DateTimeOffset.MaxValue.ToUnixTimeSeconds()
                ? DateTimeOffset.FromUnixTimeSeconds(expiresOn)
                : DateTimeOffset.MinValue;
            return M365BrokerResults.Success(new M365BrokerToken(token.Value, expiry));
        }
    }

    private M365BrokerResult<M365BrokerToken> ReadAuthError(nint errorHandle) =>
        M365BrokerResults.Fail<M365BrokerToken>(ReadError(errorHandle));

    private M365BrokerResult<AccountBatch> ReadDiscoverError(nint errorHandle) =>
        M365BrokerResults.Fail<AccountBatch>(ReadError(errorHandle));

    private M365BrokerResult<AccountBatch> ReadDiscoverResult(nint resultHandle, AccountBatch batch)
    {
        unsafe
        {
            nint callError = abi.GetDiscoverAccountsError(resultHandle, out nint errorHandle);
            if (callError != 0)
            {
                _ = abi.ReleaseError(callError);
                return M365BrokerResults.Fail<AccountBatch>(
                    M365FailureClass.Backend, "MSALRuntime discovery error could not be read");
            }

            if (errorHandle != 0)
            {
                return M365BrokerResults.Fail<AccountBatch>(ReadError(errorHandle));
            }

            for (int index = 0; index < 10000; index++)
            {
                nint atError = abi.GetDiscoverAccountsAt(resultHandle, index, out nint account);
                if (atError != 0)
                {
                    M365BrokerFailure failure = ReadError(atError);
                    batch.Dispose();
                    return M365BrokerResults.Fail<AccountBatch>(failure);
                }

                if (account == 0)
                {
                    break;
                }

                batch.Add(account);
                M365BrokerResult<string> home = ReadString(
                    account, (target, buffer, size) => abi.GetHomeAccountId(target, buffer, size));
                if (home.Failure is { } homeFailure)
                {
                    batch.Dispose();
                    return M365BrokerResults.Fail<AccountBatch>(homeFailure);
                }

                M365BrokerResult<string> user = ReadString(
                    account, (target, buffer, size) => abi.GetUserName(target, buffer, size));
                if (user.Failure is { } userFailure)
                {
                    batch.Dispose();
                    return M365BrokerResults.Fail<AccountBatch>(userFailure);
                }

                M365BrokerResult<string> environment = ReadString(
                    account, (target, buffer, size) => abi.GetEnvironment(target, buffer, size));
                if (environment.Failure is { } environmentFailure)
                {
                    batch.Dispose();
                    return M365BrokerResults.Fail<AccountBatch>(environmentFailure);
                }

                if (string.IsNullOrEmpty(home.Value))
                {
                    Interlocked.Increment(ref ignoredAccounts);
                    continue;
                }

                batch.SetAccount(index, new M365BrokerAccount(home.Value, user.Value ?? "", environment.Value ?? ""));
            }

            return M365BrokerResults.Success(batch);
        }
    }

    private unsafe M365BrokerResult<string> ReadString(nint target, StringGetter getter)
    {
        int size = 0;
        nint probe = getter(target, null, &size);
        if (probe != 0)
        {
            _ = abi.ReleaseError(probe);
            if (size <= 0)
            {
                return M365BrokerResults.Fail<string>(
                    M365FailureClass.Backend, "MSALRuntime string property is unavailable");
            }
        }

        if (size <= 0)
        {
            return M365BrokerResults.Success("");
        }

        var buffer = new char[size];
        fixed (char* pointer = buffer)
        {
            int capacity = size;
            nint error = getter(target, pointer, &capacity);
            if (error != 0)
            {
                return M365BrokerResults.Fail<string>(ReadError(error));
            }

            size = capacity;
        }

        int length = Math.Min(size, buffer.Length);
        if (length > 0 && buffer[length - 1] == '\0')
        {
            length--;
        }

        return M365BrokerResults.Success(new string(buffer, 0, Math.Max(0, length)));
    }

    private unsafe M365BrokerFailure ReadError(nint errorHandle)
    {
        int status = 0;
        long code = 0;
        int tag = 0;
        nint statusError = abi.GetStatus(errorHandle, &status);
        ReleaseReturned(statusError);
        nint codeError = abi.GetErrorCode(errorHandle, &code);
        ReleaseReturned(codeError);
        nint tagError = abi.GetTag(errorHandle, &tag);
        ReleaseReturned(tagError);
        ReadContextDiscarded(errorHandle);
        _ = abi.ReleaseError(errorHandle);
        int? failureCode = code != 0 && code >= int.MinValue && code <= int.MaxValue ? (int)code : status;
        string cause = string.Create(
            CultureInfo.InvariantCulture,
            $"MSALRuntime error status {status} code 0x{code:X} tag 0x{(uint)tag:X8}");
        return new M365BrokerFailure(ClassifyStatus(status), failureCode, cause);
    }

    private unsafe void ReadContextDiscarded(nint errorHandle)
    {
        int size = 0;
        nint probe = abi.GetContext(errorHandle, null, &size);
        if (probe != 0)
        {
            _ = abi.ReleaseError(probe);
        }

        if (size <= 0)
        {
            return;
        }

        var buffer = new char[size];
        fixed (char* pointer = buffer)
        {
            int capacity = size;
            nint error = abi.GetContext(errorHandle, pointer, &capacity);
            if (error != 0)
            {
                _ = abi.ReleaseError(error);
            }
        }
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
