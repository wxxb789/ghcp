using System.Runtime.Versioning;

namespace Ghcp.Platform.Windows;

[SupportedOSPlatform("windows")]
internal sealed partial class MsalRuntimeProvisioner
{
    /// <summary>
    /// Active probe used before an operation: a cached image that fails verification is removed, so a
    /// later install can repair it, and a failure starts the backoff that keeps a broken host from
    /// re-verifying the same bytes on every request.
    /// </summary>
    public ValueTask<M365BrokerResult<MsalRuntimeModule>> AcquireModuleAsync(
        CancellationToken cancellationToken) =>
        ValueTask.FromResult(Probe(removeRejected: true, cancellationToken));

    /// <summary>
    /// Read-only probe for availability reporting: a rejected image is reported instead of deleted and
    /// no backoff is recorded, so merely reporting the state (`m365 status`) never changes what a later
    /// request observes.
    /// </summary>
    public ValueTask<M365BrokerResult<MsalRuntimeModule>> CheckModuleAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult(Probe(removeRejected: false, cancellationToken));

    private M365BrokerResult<MsalRuntimeModule> Probe(bool removeRejected, CancellationToken cancellationToken)
    {
        long generation;
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (cancellationToken.IsCancellationRequested)
            {
                return M365BrokerResults.Fail<MsalRuntimeModule>(
                    M365FailureClass.Cancelled, "MSALRuntime availability check cancelled");
            }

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
        // Checked before the on-disk state is read: a probe the caller already cancelled reports that
        // cancellation, never the install a missing image would suggest.
        if (cancellationToken.IsCancellationRequested)
        {
            return M365BrokerResults.Fail<MsalRuntimeModule>(
                M365FailureClass.Cancelled, "MSALRuntime availability check cancelled");
        }

        if (!File.Exists(finalPath))
        {
            return M365BrokerResults.Fail<MsalRuntimeModule>(M365FailureClass.Installable, "native library is not installed");
        }

        // A probe that must not delete a rejected image is the read-only probe (`m365 status`): it also
        // never repairs the native directory DACL.
        bool readOnly = !removeRejected;
        MsalRuntimeModule? probed = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            VerifyExisting(finalPath, removeRejected, readOnly, isAbandoned: null, commitRemoval: null, cancellationToken);
            probed = Load(finalPath, removeRejected, readOnly, isAbandoned: null, commitRemoval: null, cancellationToken);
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
            // Only an install can repair a rejected image, so the read-only probe reports it as
            // installable and leaves the bytes for the install to replace.
            M365FailureClass kind = !removeRejected && ex is MsalRuntimeImageRejectedException
                ? M365FailureClass.Installable
                : M365FailureClass.Unavailable;
            return ProbeFailure(kind, ex.Message, generation, writeBackoff: removeRejected, cancellationToken);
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
    /// Reports a cold probe failure, touching the recorded state only for an active probe: a failure of
    /// a read-only report is returned without starting a backoff, and a probe the caller cancelled is
    /// never reported as the on-disk state that would start an install.
    /// </summary>
    private M365BrokerResult<MsalRuntimeModule> ProbeFailure(
        M365FailureClass kind,
        string cause,
        long generation,
        bool writeBackoff,
        CancellationToken cancellationToken)
    {
        lock (sync)
        {
            // A probe the caller cancelled reports a cancellation and never starts a backoff: its
            // verifier may surface a non-cancellation exception while the caller is already gone, and a
            // peer install may have bumped the generation in the same window.
            if (cancellationToken.IsCancellationRequested)
            {
                return M365BrokerResults.Fail<MsalRuntimeModule>(
                    M365FailureClass.Cancelled, "MSALRuntime availability check cancelled");
            }

            if (generation != stateGeneration)
            {
                return CurrentStateCore();
            }

            if (!writeBackoff)
            {
                return M365BrokerResults.Fail<MsalRuntimeModule>(kind, cause);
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
