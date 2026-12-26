namespace Ghcp.Features.AccountRouting;

/// <summary>
/// The immutable current runtime table. <see cref="Configure"/> mirrors ghc-proxy's
/// <c>configureAccountRuntimes</c> (<c>src/state/account-runtime.ts:96-124</c>): a new table is
/// published atomically and the old runtimes stay alive for in-flight requests. The table never
/// stops, disposes or resets a runtime.
/// </summary>
public sealed class AccountRuntimeTable
{
    private volatile State? _state;

    public bool RoutingEnabled => RequireState().RoutingEnabled;

    public CompiledAccountRouting? Routing => RequireState().Routing;

    public AccountRuntime DefaultRuntime => RequireState().DefaultRuntime;

    public IReadOnlyDictionary<string, AccountRuntime> Runtimes => RequireState().Runtimes;

    public void ConfigureLegacy(AccountRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        _state = new State(
            Routing: null,
            DefaultRuntime: runtime,
            Runtimes: new Dictionary<string, AccountRuntime>(StringComparer.Ordinal) { [runtime.Name] = runtime },
            RoutingEnabled: false);
    }

    public void Configure(CompiledAccountRouting routing, IEnumerable<AccountRuntime> runtimes)
    {
        ArgumentNullException.ThrowIfNull(routing);
        ArgumentNullException.ThrowIfNull(runtimes);

        var map = new Dictionary<string, AccountRuntime>(StringComparer.Ordinal);
        foreach (AccountRuntime runtime in runtimes)
        {
            map[runtime.Name] = runtime;
        }

        if (map.Count == 0)
        {
            throw new InvalidOperationException("At least one account runtime is required.");
        }

        if (!map.TryGetValue(routing.DefaultAccount, out AccountRuntime? defaultRuntime))
        {
            throw new InvalidOperationException(
                $"No runtime exists for default account {Quote(routing.DefaultAccount)}.");
        }

        foreach (string accountName in routing.Hostnames.Values)
        {
            if (!map.ContainsKey(accountName))
            {
                throw new InvalidOperationException($"No runtime exists for account {Quote(accountName)}.");
            }
        }

        _state = new State(routing, defaultRuntime, map, RoutingEnabled: true);
    }

    /// <summary>Selects the runtime for one canonicalized request authority host.</summary>
    public AccountRuntime? Resolve(string requestHostname)
    {
        State state = RequireState();
        if (!state.RoutingEnabled)
        {
            return state.DefaultRuntime;
        }

        string? accountName = AccountRoutingCompiler.ResolveAccountName(state.Routing!, requestHostname);
        return accountName is not null && state.Runtimes.TryGetValue(accountName, out AccountRuntime? runtime)
            ? runtime
            : null;
    }

    private State RequireState() =>
        _state ?? throw new InvalidOperationException("Account runtimes are not configured.");

    private static string Quote(string value) => AccountRoutingCompiler.Quote(value);

    private sealed record State(
        CompiledAccountRouting? Routing,
        AccountRuntime DefaultRuntime,
        IReadOnlyDictionary<string, AccountRuntime> Runtimes,
        bool RoutingEnabled);
}
