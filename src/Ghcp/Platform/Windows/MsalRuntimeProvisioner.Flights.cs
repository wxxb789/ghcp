using System.Runtime.Versioning;

namespace Ghcp.Platform.Windows;

[SupportedOSPlatform("windows")]
internal sealed partial class MsalRuntimeProvisioner
{
    private async ValueTask<M365BrokerResult<M365BackendInstallState>> WaitFlightAsync(
        InstallFlight flight, CancellationToken cancellationToken)
    {
        var waiter = new FlightWaiter(flight);
        try
        {
            return await flight.Completion.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Abandoned before the cancellation becomes observable to this caller: the flight's token
            // cancellation callbacks run in an order this waiter cannot control, so the abandonment is
            // recorded here, synchronously, and never after this method returns.
            LeaveFlight(waiter, abandoned: true);
            throw new OperationCanceledException(cancellationToken);
        }
        finally
        {
            LeaveFlight(waiter, abandoned: false);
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

    private sealed class FlightWaiter(InstallFlight flight)
    {
        private int left;

        internal InstallFlight Flight { get; } = flight;

        internal bool Leave() => Interlocked.Exchange(ref left, 1) == 0;
    }

    private sealed class InstallFlight(CancellationTokenSource cancellation)
    {
        internal Task<M365BrokerResult<M365BackendInstallState>> Completion { get; private set; } = null!;

        internal CancellationTokenSource Cancellation { get; } = cancellation;

        /// <summary>Gate between the final commit and the last waiter abandoning the flight.</summary>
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

        /// <summary>Runs the final commit unless the last waiter already abandoned this flight.</summary>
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
