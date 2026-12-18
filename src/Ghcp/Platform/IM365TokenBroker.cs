namespace Ghcp.Platform;

public interface IM365TokenBroker
{
    string Name { get; }
    ValueTask<M365BackendAvailability> GetAvailabilityAsync(CancellationToken cancellationToken);
    ValueTask<M365BrokerResult<IReadOnlyList<M365BrokerAccount>>> ListAccountsAsync(CancellationToken cancellationToken);
    ValueTask<M365BrokerResult<M365BrokerToken>> AcquireSilentAsync(string homeAccountId, CancellationToken cancellationToken);
    ValueTask<M365BrokerResult<M365BrokerToken>> SignInAsync(
        M365BrokerAccount? account, string? loginHint, CancellationToken cancellationToken);
    M365BackendInstallState GetInstallState();
    ValueTask<M365BrokerResult<M365BackendInstallState>> InstallAsync(
        Action<string>? notice, CancellationToken cancellationToken);
}
