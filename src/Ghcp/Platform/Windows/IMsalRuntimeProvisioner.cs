namespace Ghcp.Platform.Windows;

internal interface IMsalRuntimeProvisioner : IDisposable
{
    M365BackendInstallState GetInstallState();

    ValueTask<M365BrokerResult<MsalRuntimeModule>> AcquireModuleAsync(CancellationToken cancellationToken);

    ValueTask<M365BrokerResult<M365BackendInstallState>> InstallAsync(
        Action<string>? notice, CancellationToken cancellationToken);

    ValueTask<M365BrokerResult<M365BackendInstallState>> InstallInBackgroundAsync(
        Action<string>? notice, CancellationToken cancellationToken);
}
