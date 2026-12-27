namespace Ghcp.Features.AccountRegistry;

/// <summary>Hosting accessor for the attached routed registry; detached (legacy unmanaged) has no registry.</summary>
public sealed class AccountRegistryAccessor
{
    private readonly Lock _gate = new();
    private AccountRegistry? _current;

    public AccountRegistry? Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public AccountSnapshot Snapshot() => Current?.GetSnapshot() ?? AccountSnapshot.Empty;

    public void Attach(AccountRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        lock (_gate)
        {
            _current = registry;
        }
    }
}
