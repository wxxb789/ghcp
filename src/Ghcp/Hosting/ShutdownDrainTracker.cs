using System.Globalization;

namespace Ghcp.Hosting;

/// <summary>
/// Observes request cancellation during application shutdown: the drain-cap warning is printed only when an
/// in-flight request is actually aborted after stopping begins, never inferred from elapsed time.
/// </summary>
public sealed class ShutdownDrainTracker
{
    private readonly string _timeoutText;
    private readonly TextWriter _error;
    private int _stopping;
    private int _warned;

    public ShutdownDrainTracker(TimeSpan shutdownTimeout, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(error);
        _timeoutText = shutdownTimeout.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
        _error = error;
    }

    public void MarkStopping() => Volatile.Write(ref _stopping, 1);

    public IDisposable TrackRequest(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.RequestAborted.Register(OnRequestAborted);
    }

    private void OnRequestAborted()
    {
        if (Volatile.Read(ref _stopping) == 0 || Interlocked.Exchange(ref _warned, 1) != 0)
        {
            return;
        }

        _error.WriteLine(
            "ghcp: warning: shutdown timed out after " + _timeoutText + " s; aborted in-flight requests.");
    }
}
