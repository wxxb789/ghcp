using System.Globalization;

namespace Ghcp.Hosting;

/// <summary>
/// Observes request cancellation during application shutdown: the drain-cap warning is printed only when an
/// in-flight request is aborted at or after the drain cap, so a client that disconnects during the drain
/// prints nothing.
/// </summary>
public sealed class ShutdownDrainTracker : IDisposable
{
    private readonly string _timeoutText;
    private readonly TimeSpan _shutdownTimeout;
    private readonly TimeProvider _timeProvider;
    private readonly TextWriter _error;
    private ITimer? _capTimer;
    private long _stoppingTimestamp;
    private int _stopping;
    private int _capElapsed;
    private int _warned;

    public ShutdownDrainTracker(TimeSpan shutdownTimeout, TimeProvider timeProvider, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(error);
        _shutdownTimeout = shutdownTimeout;
        _timeProvider = timeProvider;
        _timeoutText = shutdownTimeout.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
        _error = error;
    }

    public void MarkStopping()
    {
        _stoppingTimestamp = _timeProvider.GetTimestamp();
        Volatile.Write(ref _stopping, 1);

        if (_shutdownTimeout != Timeout.InfiniteTimeSpan)
        {
            _capTimer = _timeProvider.CreateTimer(
                static state => Volatile.Write(ref ((ShutdownDrainTracker)state!)._capElapsed, 1),
                this,
                _shutdownTimeout,
                Timeout.InfiniteTimeSpan);
        }
    }

    public IDisposable TrackRequest(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.RequestAborted.Register(OnRequestAborted);
    }

    public void Dispose() => _capTimer?.Dispose();

    private void OnRequestAborted()
    {
        if (Volatile.Read(ref _stopping) == 0 || !DrainCapElapsed())
        {
            return;
        }

        if (Interlocked.Exchange(ref _warned, 1) != 0)
        {
            return;
        }

        _error.WriteLine(
            "ghcp: warning: shutdown timed out after " + _timeoutText + " s; aborted in-flight requests.");
    }

    private bool DrainCapElapsed()
    {
        if (_shutdownTimeout == Timeout.InfiniteTimeSpan)
        {
            return false;
        }

        return Volatile.Read(ref _capElapsed) != 0
            || _timeProvider.GetElapsedTime(_stoppingTimestamp) >= _shutdownTimeout;
    }
}
