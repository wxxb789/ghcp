using Ghcp.Features.M365BrokerCredential;
using Ghcp.Platform;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.HostTests;

public sealed class M365BrokerDeadlineTests
{
    [Test, Timeout(10_000)]
    public async Task CommittedCancellationWithoutTheDeadlineStaysCancelled(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        M365BrokerResult<object> result = await M365BrokerDeadline.RunAsync(
            _ => ValueTask.FromResult(
                M365BrokerResults.Fail<object>(M365FailureClass.Cancelled, "backend cancelled itself")),
            TimeSpan.FromSeconds(30),
            time,
            ct);

        // Only the per-call timer may turn a backend's own cancellation into a deadline failure.
        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Cancelled);
    }

    [Test, Timeout(10_000)]
    public async Task SynchronousOperationIsBoundedByDeadline(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        ValueTask<M365BrokerResult<object>> call = M365BrokerDeadline.RunAsync(
            token =>
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(5), ct);
                token.ThrowIfCancellationRequested();
                return ValueTask.FromResult(M365BrokerResults.Success(new object()));
            },
            TimeSpan.FromSeconds(30),
            time,
            ct);
        try
        {
            await Task.Run(() => entered.Wait(TimeSpan.FromSeconds(5)), ct);
            time.Advance(TimeSpan.FromSeconds(30));
            M365BrokerResult<object> result = await call.AsTask().WaitAsync(ct);
            await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Timeout);
        }
        finally
        {
            release.Set();
        }
    }
}
