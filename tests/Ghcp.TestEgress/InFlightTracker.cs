using System.Diagnostics;

namespace Ghcp.TestEgress;

/// <summary>
/// Bookkeeping for started-but-not-stopped activity. The only bound is <see cref="PendingBound"/>, a
/// fail-closed infrastructure limit: hitting it turns the activity into a <c>pending</c> violation.
/// </summary>
public sealed class InFlightTracker
{
    public static readonly TimeSpan PendingBound = TimeSpan.FromMilliseconds(250.0);

    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly List<Tracked> _inFlight = [];
    private TaskCompletionSource _empty = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public InFlightTracker(TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        _time = time;
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _inFlight.Count;
            }
        }
    }

    public void Begin(Activity activity, string test)
    {
        ArgumentNullException.ThrowIfNull(activity);
        ArgumentNullException.ThrowIfNull(test);

        lock (_gate)
        {
            if (_inFlight.Count == 0)
            {
                _empty = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            _inFlight.Add(new Tracked(activity, test, _time.GetTimestamp()));
        }
    }

    /// <summary>Removes a stopped activity and classifies its stop tags. Null when it was never tracked.</summary>
    public EgressViolation? Complete(Activity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);

        Tracked? tracked = null;

        lock (_gate)
        {
            var index = _inFlight.FindIndex(entry => ReferenceEquals(entry.Activity, activity));

            if (index >= 0)
            {
                tracked = _inFlight[index];
                _inFlight.RemoveAt(index);

                if (_inFlight.Count == 0)
                {
                    _empty.TrySetResult();
                }
            }
        }

        return tracked is null
            ? null
            : EgressClassifier.Stopped(activity, tracked.Test, _time.GetElapsedTime(tracked.StartedAt).TotalMilliseconds);
    }

    /// <summary>
    /// Waits for the in-flight set to empty, bounded by <see cref="PendingBound"/>. A stop during the wait
    /// is classified normally; whatever remains is pending and is read with <see cref="PendingViolations"/>.
    /// </summary>
    public async Task WaitForEmptyAsync()
    {
        Task empty;

        lock (_gate)
        {
            empty = _empty.Task;
        }

        try
        {
            await empty.WaitAsync(PendingBound, _time).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }
    }

    public IReadOnlyList<EgressViolation> PendingViolations()
    {
        Tracked[] snapshot;

        lock (_gate)
        {
            snapshot = [.. _inFlight];
        }

        var violations = new List<EgressViolation>(snapshot.Length);

        foreach (var entry in snapshot)
        {
            violations.Add(
                new EgressViolation(
                    entry.Test,
                    EgressKind.Pending,
                    "pending",
                    "unknown, never completed",
                    0,
                    null,
                    null,
                    _time.GetElapsedTime(entry.StartedAt).TotalMilliseconds
                )
            );
        }

        return violations;
    }

    private sealed record Tracked(Activity Activity, string Test, long StartedAt);
}
