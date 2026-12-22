using System.Globalization;
using System.Runtime.Versioning;

namespace Ghcp.Platform.Windows;

internal sealed class WinRtM365TokenBroker : IM365TokenBroker, IDisposable
{
    private const string ProviderKey = "work";
    private static readonly DateTimeOffset FileTimeEpoch = new(1601, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly WinRtAbi abi;
    private readonly TimeProvider time;
    private readonly TimeSpan callTimeout;
    private readonly TimeSpan signInTimeout;
    private readonly BrokerAccountCache providers;
    private readonly BrokerAccountCache accounts;
    private readonly BrokerAbandonment abandonment = new();
    private readonly object cacheSync = new();
    private long ignoredAccounts;
    private bool disposed;

    [SupportedOSPlatform("windows")]
    internal WinRtM365TokenBroker(TimeProvider time)
        : this(WinRtNative.Instance, time, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(120))
    {
    }

    internal WinRtM365TokenBroker(WinRtAbi abi, TimeProvider time, TimeSpan callTimeout, TimeSpan signInTimeout)
    {
        this.abi = abi;
        this.time = time;
        this.callTimeout = callTimeout;
        this.signInTimeout = signInTimeout;
        providers = new(abi.AddRef, abi.Release);
        accounts = new(abi.AddRef, abi.Release);
    }

    public string Name => "winrt";
    internal long IgnoredAccounts => Interlocked.Read(ref ignoredAccounts);

    public ValueTask<M365BackendAvailability> GetAvailabilityAsync(CancellationToken cancellationToken)
    {
        if (abandonment.Disabled)
        {
            return ValueTask.FromResult(new M365BackendAvailability(M365AvailabilityKind.Unavailable,
                "WinRT abandoned operation limit reached; restart ghcp"));
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var factory = Activate(WinRtIds.AuthenticationClass, WinRtIds.Statics);
            using var interop = new WinRtRef(abi, abi.Query(factory.Handle, WinRtIds.Interop));
            return ValueTask.FromResult(new M365BackendAvailability(M365AvailabilityKind.Ready));
        }
        catch (WinRtCallException error)
        {
            return ValueTask.FromResult(new M365BackendAvailability(M365AvailabilityKind.Unavailable,
                "WinRT authentication factory or desktop interop unavailable", error.Code));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromResult(new M365BackendAvailability(M365AvailabilityKind.Unavailable, "WinRT activation cancelled"));
        }
    }

    public M365BackendInstallState GetInstallState() => M365BackendInstallState.NotApplicable;

    public ValueTask<M365BrokerResult<M365BackendInstallState>> InstallAsync(
        Action<string>? notice, CancellationToken cancellationToken) =>
        ValueTask.FromResult(M365BrokerResults.Success(GetInstallState()));

    public ValueTask<M365BrokerResult<M365BackendInstallState>> InstallInBackgroundAsync(
        Action<string>? notice, CancellationToken cancellationToken) => InstallAsync(notice, cancellationToken);

    public async ValueTask<M365BrokerResult<IReadOnlyList<M365BrokerAccount>>> ListAccountsAsync(CancellationToken cancellationToken)
    {
        M365BrokerResult<BrokerAccountCache.Borrow> provider = await ProviderAsync(cancellationToken);
        if (provider.Failure is { } failure)
        {
            return M365BrokerResults.Fail<IReadOnlyList<M365BrokerAccount>>(failure);
        }

        BrokerAccountCache.Borrow owned = provider.Value!;
        var completion = new WinRtAsyncCompletion<WinRtAccountBatch>(abi, abandonment, ReadAccounts, owned.Dispose);
        M365BrokerResult<WinRtAccountBatch> result = await completion.RunAsync(() =>
        {
            using var factory = Activate(WinRtIds.AuthenticationClass, WinRtIds.Statics4);
            using var client = WinRtHString.Create(abi, M365BrokerParameters.ClientId);
            return abi.TwoPointers(factory.Handle, WinRtIds.FindAccounts, owned.Handle, client.Handle);
        }, WinRtIds.AccountsCompleted, callTimeout, time, cancellationToken);

        if (result.Failure is { } failureResult)
        {
            return M365BrokerResults.Fail<IReadOnlyList<M365BrokerAccount>>(failureResult);
        }

        using WinRtAccountBatch batch = result.Value!;
        lock (cacheSync)
        {
            if (disposed)
            {
                return M365BrokerResults.Fail<IReadOnlyList<M365BrokerAccount>>(M365FailureClass.Unavailable, "WinRT broker disposed");
            }

            var keys = new HashSet<string>(StringComparer.Ordinal);
            var mapped = new List<M365BrokerAccount>();
            foreach ((M365BrokerAccount account, WinRtRef reference) in batch.Accounts)
            {
                keys.Add(account.HomeAccountId);
                if (accounts.Find(account.HomeAccountId) is { } old)
                {
                    accounts.Evict(account.HomeAccountId, old);
                }

                accounts.Remember(account.HomeAccountId, reference.Handle);
                mapped.Add(account);
            }

            accounts.RetainOnly(keys);
            return M365BrokerResults.Success<IReadOnlyList<M365BrokerAccount>>(mapped);
        }
    }

    public ValueTask<M365BrokerResult<M365BrokerToken>> AcquireSilentAsync(string homeAccountId, CancellationToken cancellationToken) =>
        RequestAsync(homeAccountId, null, interactive: false, cancellationToken);

    public ValueTask<M365BrokerResult<M365BrokerToken>> SignInAsync(
        M365BrokerAccount? account, string? loginHint, CancellationToken cancellationToken) =>
        RequestAsync(account?.HomeAccountId, loginHint, interactive: true, cancellationToken);

    public void Dispose()
    {
        lock (cacheSync)
        {
            disposed = true;
            accounts.Dispose();
            providers.Dispose();
        }
    }

    private async ValueTask<M365BrokerResult<M365BrokerToken>> RequestAsync(
        string? homeAccountId, string? loginHint, bool interactive, CancellationToken ct)
    {
        BrokerAccountCache.Borrow? account = null;
        if (homeAccountId is not null)
        {
            account = accounts.TryBorrow(homeAccountId);
            if (account is null)
            {
                M365BrokerResult<IReadOnlyList<M365BrokerAccount>> listed = await ListAccountsAsync(ct);
                if (listed.Failure is { } failure)
                {
                    return M365BrokerResults.Fail<M365BrokerToken>(failure);
                }

                account = accounts.TryBorrow(homeAccountId);
                if (account is null)
                {
                    return M365BrokerResults.Fail<M365BrokerToken>(M365FailureClass.NoUniqueAccount, "pinned account not found");
                }
            }
        }

        BrokerAccountCache.Borrow? provider = null;
        WinRtRef? request = null;
        bool transferred = false;
        try
        {
            M365BrokerResult<BrokerAccountCache.Borrow> provided = await ProviderAsync(ct);
            if (provided.Failure is { } failure)
            {
                return M365BrokerResults.Fail<M365BrokerToken>(failure);
            }

            provider = provided.Value!;
            var completion = new WinRtAsyncCompletion<M365BrokerToken>(abi, abandonment, ReadToken, ReleaseInputs);
            transferred = true;
            M365BrokerResult<M365BrokerToken> result = await completion.RunAsync(() =>
            {
                request = BuildRequest(provider.Handle, interactive ? account : null, interactive ? loginHint : null);
                nint accountHandle = account?.Handle ?? 0;
                using var factory = Activate(WinRtIds.AuthenticationClass, WinRtIds.Statics);
                if (!interactive)
                {
                    return abi.TwoPointers(factory.Handle, WinRtIds.SilentWithAccount, request.Handle, accountHandle);
                }

                using var interop = new WinRtRef(abi, abi.Query(factory.Handle, WinRtIds.Interop));
                nint window = abi.ConsoleWindow();
                if (window == 0)
                {
                    window = abi.ForegroundWindow();
                }

                return accountHandle != 0
                    ? abi.RequestWithAccountForWindow(interop.Handle, window, request.Handle, accountHandle)
                    : abi.RequestForWindow(interop.Handle, window, request.Handle);
            }, WinRtIds.TokenCompleted, interactive ? signInTimeout : callTimeout, time, ct);

            return result;
        }
        finally
        {
            if (!transferred)
            {
                ReleaseInputs();
            }
        }

        void ReleaseInputs()
        {
            request?.Dispose();
            provider?.Dispose();
            account?.Dispose();
        }
    }

    private async ValueTask<M365BrokerResult<BrokerAccountCache.Borrow>> ProviderAsync(CancellationToken ct)
    {
        if (abandonment.Disabled)
        {
            return M365BrokerResults.Fail<BrokerAccountCache.Borrow>(M365FailureClass.Unavailable,
                "WinRT abandoned operation limit reached; restart ghcp");
        }

        if (providers.TryBorrow(ProviderKey) is { } cached)
        {
            return M365BrokerResults.Success(cached);
        }

        var completion = new WinRtAsyncCompletion<WinRtRef>(abi, abandonment, handle =>
        {
            if (handle == 0)
            {
                return M365BrokerResults.Fail<WinRtRef>(M365FailureClass.Unavailable, "WinRT provider not found");
            }

            abi.AddRef(handle);
            return M365BrokerResults.Success(new WinRtRef(abi, handle));
        }, static () => { });
        M365BrokerResult<WinRtRef> result = await completion.RunAsync(() =>
        {
            using var factory = Activate(WinRtIds.AuthenticationClass, WinRtIds.Statics);
            using var providerId = WinRtHString.Create(abi, "https://login.microsoft.com");
            using var authority = WinRtHString.Create(abi, M365BrokerParameters.Authority);
            return abi.TwoPointers(factory.Handle, WinRtIds.FindProvider, providerId.Handle, authority.Handle);
        }, WinRtIds.ProviderCompleted, callTimeout, time, ct);

        if (result.Failure is { } failure)
        {
            return M365BrokerResults.Fail<BrokerAccountCache.Borrow>(failure);
        }

        using WinRtRef provider = result.Value!;
        lock (cacheSync)
        {
            if (!disposed)
            {
                providers.Remember(ProviderKey, provider.Handle);
                if (providers.TryBorrow(ProviderKey) is { } borrowed)
                {
                    return M365BrokerResults.Success(borrowed);
                }
            }
        }

        return M365BrokerResults.Fail<BrokerAccountCache.Borrow>(M365FailureClass.Unavailable, "WinRT broker disposed");
    }

    private WinRtRef Activate(string className, Guid iid)
    {
        using var name = WinRtHString.Create(abi, className);
        return new WinRtRef(abi, abi.Activate(name.Handle, iid));
    }

    private WinRtRef BuildRequest(nint provider, BrokerAccountCache.Borrow? account, string? loginHint)
    {
        using var factory = Activate(WinRtIds.RequestClass, WinRtIds.RequestFactory);
        using var scope = WinRtHString.Create(abi, M365BrokerParameters.Scope);
        using var client = WinRtHString.Create(abi, M365BrokerParameters.ClientId);
        var request = new WinRtRef(abi, abi.Request(factory.Handle, provider, scope.Handle, client.Handle));
        try
        {
            using var properties = new WinRtRef(abi, abi.Pointer(request.Handle, WinRtIds.RequestProperties));
            Insert(properties.Handle, "authority", M365BrokerParameters.Authority);
            Insert(properties.Handle, "wam_compat", "2.0");
            if (account is not null)
            {
                Insert(properties.Handle, "prompt", "select_account");
            }
            else if (loginHint is not null)
            {
                Insert(properties.Handle, "LoginHint", loginHint);
            }

            return request;
        }
        catch
        {
            request.Dispose();
            throw;
        }
    }

    private void Insert(nint map, string key, string value)
    {
        using var nativeKey = WinRtHString.Create(abi, key);
        using var nativeValue = WinRtHString.Create(abi, value);
        abi.Insert(map, nativeKey.Handle, nativeValue.Handle);
    }

    private string Lookup(nint map, string key)
    {
        using var nativeKey = WinRtHString.Create(abi, key);
        using var nativeValue = new WinRtHString(abi, abi.Lookup(map, nativeKey.Handle));
        return nativeValue.Read();
    }

    private M365BrokerResult<WinRtAccountBatch> ReadAccounts(nint result)
    {
        int status = abi.Integer(result, WinRtIds.AccountsStatus);
        if (status != 0)
        {
            return M365BrokerResults.Fail<WinRtAccountBatch>(M365FailureClass.Backend, "WinRT account listing failed",
                ProviderCode(result, WinRtIds.AccountsError, status));
        }

        using var vector = new WinRtRef(abi, abi.Pointer(result, WinRtIds.Accounts));
        int size = abi.Integer(vector.Handle, WinRtIds.VectorSize);
        var batch = new WinRtAccountBatch();
        try
        {
            var identities = new HashSet<string>(StringComparer.Ordinal);
            for (uint index = 0; index < size; index++)
            {
                using var account = new WinRtRef(abi, abi.At(vector.Handle, WinRtIds.VectorGetAt, index));
                using var extended = new WinRtRef(abi, abi.Query(account.Handle, WinRtIds.WebAccount2));
                using var properties = new WinRtRef(abi, abi.Pointer(extended.Handle, WinRtIds.AccountProperties));
                string oid = Lookup(properties.Handle, "HomeOID");
                string tenant = Lookup(properties.Handle, "HomeTenantId");
                if (oid.Length == 0 || tenant.Length == 0)
                {
                    Interlocked.Increment(ref ignoredAccounts);
                    continue;
                }

                string home = oid + "." + tenant;
                if (identities.Add(home))
                {
                    string upn = Lookup(properties.Handle, "UPN");
                    string authority = Lookup(properties.Handle, "Authority");
                    string environment = Uri.TryCreate(authority, UriKind.Absolute, out Uri? uri) ? uri.Host : "";
                    abi.AddRef(account.Handle);
                    batch.Accounts.Add((new(home, upn, environment), new WinRtRef(abi, account.Handle)));
                }
            }

            return M365BrokerResults.Success(batch);
        }
        catch
        {
            batch.Dispose();
            throw;
        }
    }

    private M365BrokerResult<M365BrokerToken> ReadToken(nint result)
    {
        int status = abi.Integer(result, WinRtIds.TokenStatus);
        if (status != 0)
        {
            M365FailureClass kind = status switch
            {
                1 => M365FailureClass.Cancelled,
                2 or 3 => M365FailureClass.InteractionRequired,
                _ => M365FailureClass.Backend,
            };
            return M365BrokerResults.Fail<M365BrokerToken>(kind, "WinRT token request failed",
                status == 5 ? ProviderCode(result, WinRtIds.TokenError, status) : status);
        }

        using var responses = new WinRtRef(abi, abi.Pointer(result, WinRtIds.TokenResponses));
        if (responses.Handle == 0 || abi.Integer(responses.Handle, WinRtIds.VectorSize) == 0)
        {
            return M365BrokerResults.Fail<M365BrokerToken>(M365FailureClass.Backend, "WinRT returned no token response");
        }

        using var response = new WinRtRef(abi, abi.At(responses.Handle, WinRtIds.VectorGetAt, 0));
        using var token = new WinRtHString(abi, abi.Pointer(response.Handle, WinRtIds.TokenValue));
        string value = token.Read();
        if (value.Length == 0)
        {
            return M365BrokerResults.Fail<M365BrokerToken>(M365FailureClass.Backend, "WinRT returned an empty token");
        }

        using var properties = new WinRtRef(abi, abi.Pointer(response.Handle, WinRtIds.TokenProperties));
        DateTimeOffset expiry = ParseExpiry(Lookup(properties.Handle, "TokenExpiresOn"));
        return M365BrokerResults.Success(new M365BrokerToken(value, expiry));
    }

    internal static DateTimeOffset ParseExpiry(string value)
    {
        long maxSeconds = (DateTimeOffset.MaxValue.Ticks - FileTimeEpoch.Ticks) / TimeSpan.TicksPerSecond;
        return long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long seconds)
            && seconds > 0 && seconds <= maxSeconds
            ? FileTimeEpoch.AddTicks(seconds * TimeSpan.TicksPerSecond)
            : DateTimeOffset.MinValue;
    }

    private int ProviderCode(nint result, int slot, int fallback)
    {
        using var error = new WinRtRef(abi, abi.Pointer(result, slot));
        return error.Handle != 0 ? abi.Integer(error.Handle, WinRtIds.ProviderErrorCode) : fallback;
    }
}
