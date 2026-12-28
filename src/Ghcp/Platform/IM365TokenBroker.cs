namespace Ghcp.Platform;

public interface IM365TokenBroker
{
    string Name { get; }

    /// <summary>False when this platform has no M365 broker implementation (Linux/macOS).</summary>
    bool PlatformSupported => true;

    ValueTask<M365BackendAvailability> GetAvailabilityAsync(CancellationToken cancellationToken);
    ValueTask<M365BrokerResult<IReadOnlyList<M365BrokerAccount>>> ListAccountsAsync(CancellationToken cancellationToken);
    ValueTask<M365BrokerResult<M365BrokerToken>> AcquireSilentAsync(string homeAccountId, CancellationToken cancellationToken);
    ValueTask<M365BrokerResult<M365BrokerToken>> SignInAsync(
        M365BrokerAccount? account, string? loginHint, CancellationToken cancellationToken);
    M365BackendInstallState GetInstallState();
    ValueTask<M365BrokerResult<M365BackendInstallState>> InstallAsync(
        Action<string>? notice, CancellationToken cancellationToken);

    /// <summary>
    /// Automatic install started from a failed pass. Unlike an explicit install it honors the failure
    /// backoff, so a backend that just failed is never downloaded again from a stale availability probe.
    /// </summary>
    ValueTask<M365BrokerResult<M365BackendInstallState>> InstallInBackgroundAsync(
        Action<string>? notice, CancellationToken cancellationToken);
}
