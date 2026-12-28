using Ghcp.Features.M365BrokerCredential;
using Ghcp.Features.M365Target;
using Ghcp.Platform;
using Microsoft.Extensions.Time.Testing;
using static Ghcp.HostTests.FakeM365Broker;

namespace Ghcp.HostTests;

public sealed class M365TargetInitializerTests
{
    [Test, Timeout(10_000)]
    public async Task ConsecutiveInitializeRetriesAfterSynchronousFailure(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var winrt = new FakeM365Broker("winrt", time)
        {
            Acquire = (_, _) => ValueTask.FromResult(
                M365BrokerResults.Fail<M365BrokerToken>(M365FailureClass.Backend, "offline")),
        };
        var credential = new M365BrokerCredential([winrt], new(["winrt"]), time);
        await using var target = new M365Target(
            credential, new Uri(M365HostSupport.DefaultEndpoint), M365HostSupport.Dispatcher(time));

        // First run fails through the broker and marks the backend unhealthy.
        await target.InitializeAsync(ct);
        await Assert.That(winrt.SilentCalls).IsEqualTo(1);
        await Assert.That(target.State.IsReady).IsFalse();

        // While unhealthy the initializer run completes synchronously without calling the broker.
        await target.InitializeAsync(ct);
        await Assert.That(winrt.SilentCalls).IsEqualTo(1);

        // After the unhealthy window the next call must start a new run, not reuse a completed task.
        time.Advance(TimeSpan.FromSeconds(61));
        await target.InitializeAsync(ct);
        await Assert.That(winrt.SilentCalls).IsEqualTo(2);
        await Assert.That(target.State.IsReady).IsFalse();
        await Assert.That(target.State.Cause).Contains("offline");
    }

    [Test, Timeout(10_000)]
    public async Task ConcurrentInitializeSharesOneRunAndRetriesAfterCompletion(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var winrt = new FakeM365Broker("winrt", time)
        {
            Acquire = async (_, _) =>
            {
                entered.TrySetResult();
                await release.Task;
                return M365BrokerResults.Fail<M365BrokerToken>(M365FailureClass.Unavailable, "offline");
            },
        };
        var credential = new M365BrokerCredential([winrt], new(["winrt"]), time);
        await using var target = new M365Target(
            credential, new Uri(M365HostSupport.DefaultEndpoint), M365HostSupport.Dispatcher(time));

        Task[] calls = [.. Enumerable.Range(0, 8).Select(_ => target.InitializeAsync(ct))];
        await entered.Task.WaitAsync(ct);
        await Assert.That(winrt.SilentCalls).IsEqualTo(1);
        release.SetResult();
        await Task.WhenAll(calls);

        await Assert.That(winrt.SilentCalls).IsEqualTo(1);
        await target.InitializeAsync(ct);
        await Assert.That(winrt.SilentCalls).IsEqualTo(2);
    }
}
