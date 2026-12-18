using System.Diagnostics;

namespace Ghcp.TestEgress.Canary;

/// <summary>
/// Starts a test-owned activity on the runtime's socket source and never stops it. The detector filters by
/// source name, so this proves the pending rule without sending a packet, identically on every RID. Without
/// a detector no listener samples the source, so <c>StartActivity</c> returns null and the test still passes;
/// only the hook can fail it.
/// </summary>
public sealed class PendingCanaryTests
{
    [Test]
    [Explicit]
    public Task ConnectActivityIsNeverStopped()
    {
        var previous = Activity.Current;

        using var source = new ActivitySource(EgressClassifier.SocketsSource);

        var activity = source.StartActivity(EgressClassifier.ConnectOperation);

        Activity.Current = previous;
        GC.KeepAlive(activity);
        return Task.CompletedTask;
    }
}
