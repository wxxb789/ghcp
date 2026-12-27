using Microsoft.AspNetCore.Http;

namespace Ghcp.Features.AccountRouting;

/// <summary>
/// Resolves the selected runtime once per request (ambient scope plus the request feature); direct
/// startup initialization and unit harnesses fall back to the table's default runtime. A handler
/// captures <see cref="Current"/> at entry so retries and streaming stay on one runtime.
/// </summary>
public sealed class AccountRuntimeAccessor
{
    private readonly AccountRuntimeTable _table;
    private readonly IHttpContextAccessor? _httpContextAccessor;
    private readonly AsyncLocal<AccountRuntime?> _ambient = new();

    public AccountRuntimeAccessor(AccountRuntimeTable table, IHttpContextAccessor? httpContextAccessor = null)
    {
        ArgumentNullException.ThrowIfNull(table);
        _table = table;
        _httpContextAccessor = httpContextAccessor;
    }

    public AccountRuntime Current =>
        _ambient.Value
        ?? _httpContextAccessor?.HttpContext?.Features.Get<AccountRuntimeFeature>()?.Runtime
        ?? _table.DefaultRuntime;

    /// <summary>Binds a runtime for an in-process scope (startup initialization, direct harness calls).</summary>
    public IDisposable Bind(AccountRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        AccountRuntime? previous = _ambient.Value;
        _ambient.Value = runtime;
        return new RuntimeAmbientScope(_ambient, previous);
    }

    private sealed class RuntimeAmbientScope(AsyncLocal<AccountRuntime?> ambient, AccountRuntime? previous) : IDisposable
    {
        public void Dispose() => ambient.Value = previous;
    }
}
