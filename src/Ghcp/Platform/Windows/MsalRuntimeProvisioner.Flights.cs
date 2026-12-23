using System.Runtime.Versioning;

namespace Ghcp.Platform.Windows;

[SupportedOSPlatform("windows")]
internal sealed partial class MsalRuntimeProvisioner
{
    /// <summary>
    /// Waits on a flight the caller is already counted on. The cancellation registration was created
    /// under the same gate as that count, so this method only has to consume it.
    /// </summary>
    private async ValueTask<M365BrokerResult<M365BackendInstallState>> WaitFlightAsync(
        FlightWaiter waiter, CancellationTokenRegistration registration, CancellationToken cancellationToken)
    {
        using (registration)
        {
            try
            {
                // A waiter is only ever counted on a flight whose worker was started, so it has a completion.
                return await waiter.Flight.Completion!.WaitAsync(cancellationToken);
            }
            finally
            {
                // Last line of defence for a cancellation delivered while this waiter was resuming: the
                // last waiter that cancelled still decides that the final file is never placed.
                LeaveFlight(waiter, abandoned: cancellationToken.IsCancellationRequested);
            }
        }
    }

    /// <summary>
    /// One waiter leaves a flight, and the last cancelling waiter abandons it under the gate the final
    /// commit takes. A commit either happened before the flight was abandoned, or can no longer happen.
    /// </summary>
    private void LeaveFlight(FlightWaiter waiter, bool abandoned)
    {
        if (!waiter.Leave())
        {
            return;
        }

        InstallFlight? toCancel = null;
        lock (sync)
        {
            if (--waiter.Flight.Waiters != 0)
            {
                return;
            }

            // A flight that has not started yet has no worker to abandon: the caller that armed its
            // waiter before starting never starts one.
            if (!abandoned || waiter.Flight.Completion is not { IsCompleted: false })
            {
                return;
            }

            // Publish abandonment synchronously BEFORE detaching installFlight so no new TryCommit can
            // be admitted in the window between detaching and draining CommitSync below.
            waiter.Flight.RequestAbandon();
            if (ReferenceEquals(installFlight, waiter.Flight))
            {
                installFlight = null;
            }

            toCancel = waiter.Flight;
        }

        // Drain any already-admitted CommitSync OUTSIDE provisioner.sync so a slow file move/disposition
        // never blocks status queries or new flights, then cancel transport off-thread.
        if (toCancel is not null)
        {
            toCancel.DrainCommit();
            ThreadPool.UnsafeQueueUserWorkItem(
                static state => state.Cancel(),
                toCancel,
                preferLocal: false);
        }
    }

    private sealed class FlightWaiter(MsalRuntimeProvisioner owner, InstallFlight flight)
    {
        private int left;

        internal InstallFlight Flight { get; } = flight;

        internal bool Leave() => Interlocked.Exchange(ref left, 1) == 0;

        internal void OnWaiterCancelled() => owner.LeaveFlight(this, abandoned: true);
    }

    private sealed class InstallFlight(CancellationTokenSource cancellation)
    {
        private int abandoned;

        internal Task<M365BrokerResult<M365BackendInstallState>>? Completion { get; private set; }

        internal CancellationTokenSource Cancellation { get; } = cancellation;

        /// <summary>Gate between the final commit, the last waiter abandoning the flight and disposal.</summary>
        internal object CommitSync { get; } = new();

        internal int Waiters;

        internal bool Abandoned => Volatile.Read(ref abandoned) != 0;

        internal bool IsCancellationRequested => Abandoned || Cancellation.IsCancellationRequested;

        internal void Start(Func<Task<M365BrokerResult<M365BackendInstallState>>> operation) =>
            Completion = Task.Run(operation);

        /// <summary>Publishes flight abandonment synchronously so no new <see cref="TryCommit"/> can be admitted.</summary>
        internal void RequestAbandon() => Volatile.Write(ref abandoned, 1);

        /// <summary>
        /// Waits for any already-admitted <see cref="TryCommit"/> to finish after <see cref="RequestAbandon"/>
        /// has been published, without holding the provisioner lock.
        /// </summary>
        internal void DrainCommit()
        {
            RequestAbandon();
            lock (CommitSync)
            {
            }
        }

        /// <summary>Runs the final commit unless the flight was abandoned by a waiter or by disposal.</summary>
        internal bool TryCommit(Action commit)
        {
            lock (CommitSync)
            {
                if (Abandoned)
                {
                    return false;
                }

                commit();
                return true;
            }
        }

        /// <summary>Throws <see cref="OperationCanceledException"/> as soon as the flight is abandoned or its token is cancelled.</summary>
        internal void ThrowIfCancelled(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (Abandoned)
            {
                throw new OperationCanceledException(token);
            }
        }

        internal void Cancel()
        {
            try
            {
                Cancellation.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }
}
