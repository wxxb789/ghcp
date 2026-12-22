using System.Runtime.Versioning;

namespace Ghcp.Platform.Windows;

[SupportedOSPlatform("windows")]
internal sealed partial class MsalRuntimeProvisioner
{
    public async ValueTask<M365BrokerResult<MsalRuntimeModule>> AcquireModuleAsync(CancellationToken cancellationToken)
    {
        long generation;
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (module is { } loaded)
            {
                return M365BrokerResults.Success(loaded);
            }

            if (RunningFlight() is not null)
            {
                return M365BrokerResults.Fail<MsalRuntimeModule>(M365FailureClass.Installable, "installation in progress");
            }

            if (lastFailure is { } backoffFailure && IsBackoffActive())
            {
                return M365BrokerResults.Fail<MsalRuntimeModule>(M365FailureClass.Unavailable, backoffFailure);
            }

            generation = stateGeneration;
        }

        string finalPath = FinalPath;
        if (!File.Exists(finalPath))
        {
            return M365BrokerResults.Fail<MsalRuntimeModule>(M365FailureClass.Installable, "native library is not installed");
        }

        MsalRuntimeModule? probed = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            VerifyExisting(finalPath, removeRejected: true, cancellationToken);
            probed = Load(finalPath, removeRejected: true, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            MsalRuntimeModule? published = PublishColdProbe(probed, generation, cancellationToken);
            if (published is null)
            {
                // A peer probe or an install changed the state under this probe: report what is really
                // there now instead of guessing that an installation is in progress.
                return CurrentState();
            }

            if (!ReferenceEquals(published, probed))
            {
                // A peer probe or an install published first: discard this duplicate image and its handles.
                ReleaseModule(probed);
            }

            probed = null;
            return M365BrokerResults.Success(published);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ColdProbeFailure(ex.Message, generation, cancellationToken);
        }
        finally
        {
            // A cancelled probe, or one whose publication was rejected, closes exactly its own handles.
            if (probed is not null)
            {
                ReleaseModule(probed);
            }
        }
    }

    /// <summary>
    /// Records a cold probe failure only while no newer publication or flight happened, and otherwise
    /// reports the state that actually won, so a stale probe never reports a timeout-style backoff.
    /// </summary>
    private M365BrokerResult<MsalRuntimeModule> ColdProbeFailure(
        string cause, long generation, CancellationToken cancellationToken)
    {
        lock (sync)
        {
            if (generation != stateGeneration)
            {
                return CurrentStateCore();
            }

            // A probe the caller cancelled reports the state that won and never starts a backoff: its
            // verifier may surface a non-cancellation exception while the caller is already gone.
            if (cancellationToken.IsCancellationRequested)
            {
                return CurrentStateCore();
            }

            lastFailure = cause;
            lastFailureTimestamp = time.GetTimestamp();
            return M365BrokerResults.Fail<MsalRuntimeModule>(M365FailureClass.Unavailable, cause);
        }
    }

    private M365BrokerResult<MsalRuntimeModule> CurrentState()
    {
        lock (sync)
        {
            return CurrentStateCore();
        }
    }

    /// <summary>Caller holds <see cref="sync"/>.</summary>
    private M365BrokerResult<MsalRuntimeModule> CurrentStateCore()
    {
        if (disposed)
        {
            return M365BrokerResults.Fail<MsalRuntimeModule>(
                M365FailureClass.Unavailable, "MSALRuntime provisioner disposed");
        }

        if (module is { } loaded)
        {
            return M365BrokerResults.Success(loaded);
        }

        if (RunningFlight() is not null)
        {
            return M365BrokerResults.Fail<MsalRuntimeModule>(
                M365FailureClass.Installable, "installation in progress");
        }

        if (lastFailure is { } failure && IsBackoffActive())
        {
            return M365BrokerResults.Fail<MsalRuntimeModule>(M365FailureClass.Unavailable, failure);
        }

        return M365BrokerResults.Fail<MsalRuntimeModule>(
            M365FailureClass.Installable, "native library is not installed");
    }
}
