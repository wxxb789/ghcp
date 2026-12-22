using System.Runtime.Versioning;

namespace Ghcp.Platform.Windows;

[SupportedOSPlatform("windows")]
internal sealed partial class MsalRuntimeProvisioner
{
    private async ValueTask<M365BrokerResult<M365BackendInstallState>> WaitFlightAsync(
        InstallFlight flight, CancellationToken cancellationToken)
    {
        var waiter = new FlightWaiter(this, flight);
        Task<M365BrokerResult<M365BackendInstallState>> waiting =
            flight.Completion.WaitAsync(cancellationToken);
        // Registered after the wait, and never through a synchronization context: this callback then
        // runs ahead of the wait's own cancellation in the same cancel pass, inline on the cancelling
        // thread and under the gate the final commit takes, so the commit either already happened or
        // can no longer happen when Cancel returns.
        using CancellationTokenRegistration registration = cancellationToken.Register(
            static state => ((FlightWaiter)state!).OnWaiterCancelled(),
            waiter,
            useSynchronizationContext: false);
        try
        {
            return await waiting;
        }
        finally
        {
            // Last line of defence for a cancellation delivered while this waiter was resuming: the
            // last waiter that cancelled still decides that the final file is never placed.
            LeaveFlight(waiter, abandoned: cancellationToken.IsCancellationRequested);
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

        lock (sync)
        {
            if (--waiter.Flight.Waiters != 0)
            {
                return;
            }

            if (!abandoned || waiter.Flight.Completion.IsCompleted)
            {
                return;
            }

            waiter.Flight.Abandon();
            if (ReferenceEquals(installFlight, waiter.Flight))
            {
                installFlight = null;
            }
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
        internal Task<M365BrokerResult<M365BackendInstallState>> Completion { get; private set; } = null!;

        internal CancellationTokenSource Cancellation { get; } = cancellation;

        /// <summary>Gate between the final commit, the last waiter abandoning the flight and disposal.</summary>
        internal object CommitSync { get; } = new();

        internal int Waiters;

        internal bool Abandoned { get; private set; }

        internal bool IsCancellationRequested => Cancellation.IsCancellationRequested;

        internal void Start(Func<Task<M365BrokerResult<M365BackendInstallState>>> operation) =>
            Completion = Task.Run(operation);

        /// <summary>Marks the flight abandoned under its commit gate, then cancels it synchronously.</summary>
        internal void Abandon()
        {
            lock (CommitSync)
            {
                Abandoned = true;
            }

            Cancel();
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
