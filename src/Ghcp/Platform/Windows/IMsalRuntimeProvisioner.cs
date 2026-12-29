namespace Ghcp.Platform.Windows;

internal interface IMsalRuntimeProvisioner : IDisposable
{
    M365BackendInstallState GetInstallState();

    /// <summary>
    /// Read-only verification of the pinned installed image: no load, no startup, no install, no removal.
    /// </summary>
    M365BackendInstallState VerifyInstalled(CancellationToken cancellationToken);

    /// <summary>
    /// Active probe used before an operation: a cached image that fails verification is removed so an
    /// install can repair it, and a failure records the install backoff.
    /// </summary>
    ValueTask<M365BrokerResult<MsalRuntimeModule>> AcquireModuleAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Read-only probe for availability reporting: nothing on disk or in the recorded state changes, so
    /// reporting the state never removes an image or starts a backoff.
    /// </summary>
    ValueTask<M365BrokerResult<MsalRuntimeModule>> CheckModuleAsync(CancellationToken cancellationToken);

    ValueTask<M365BrokerResult<M365BackendInstallState>> InstallAsync(
        Action<string>? notice, CancellationToken cancellationToken);

    ValueTask<M365BrokerResult<M365BackendInstallState>> InstallInBackgroundAsync(
        Action<string>? notice, CancellationToken cancellationToken);
}
