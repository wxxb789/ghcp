using System.Runtime.Versioning;

namespace Ghcp.Platform.Windows;

[SupportedOSPlatform("windows")]
internal sealed partial class MsalRuntimeProvisioner
{
    /// <summary>
    /// The read-only installed-runtime probe used by diagnostics: an on-disk pinned image is hashed and
    /// Authenticode-verified through one held handle without loading it; absent stays <c>NotInstalled</c>.
    /// It never downloads, installs, removes or records a backoff.
    /// </summary>
    public M365BackendInstallState VerifyInstalled(CancellationToken cancellationToken)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            if (module is { } loaded)
            {
                return new M365BackendInstallState(
                    M365InstallKind.Installed, loaded.Path, loaded.Version, Verified: true);
            }

            if (RunningFlight() is not null)
            {
                return new M365BackendInstallState(M365InstallKind.Installing);
            }

            string path = FinalPath;
            if (!File.Exists(path))
            {
                return new M365BackendInstallState(M365InstallKind.NotInstalled);
            }

            try
            {
                VerifyFile(path, load: false, removeRejected: false, readOnly: true,
                    cancellationToken: cancellationToken);
                return new M365BackendInstallState(
                    M365InstallKind.Installed, path, MsalRuntimePins.Version, Verified: true);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                string cause = exception.Message;
                return new M365BackendInstallState(
                    M365InstallKind.Installed, path, MsalRuntimePins.Version, Verified: false,
                    Cause: cause.Length <= 400 ? cause : cause[..400]);
            }
        }
    }
}
