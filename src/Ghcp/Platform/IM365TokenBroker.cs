namespace Ghcp.Platform;

public interface IM365TokenBroker
{
    string Name { get; }

    /// <summary>False when this platform has no M365 broker implementation (Linux/macOS).</summary>
    bool PlatformSupported => true;

    /// <summary>The runtime version this backend pins, or null when it ships no native runtime.</summary>
    string? PinnedVersion => null;

    /// <summary>
    /// Read-only on-disk install verification: never downloads, loads, starts or removes anything.
    /// The default is the cached install state; only a backend with a verifiable runtime overrides it.
    /// </summary>
    ValueTask<M365BackendInstallState> VerifyInstalledAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult(GetInstallState());

    ValueTask<M365BackendAvailability> GetAvailabilityAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Load-free availability for diagnostics: the default is the regular probe; a backend that owns a
    /// native runtime reports from its on-disk state instead, so a status read never loads or starts it.
    /// </summary>
    ValueTask<M365BackendAvailability> InspectAvailabilityAsync(CancellationToken cancellationToken) =>
        GetAvailabilityAsync(cancellationToken);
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
