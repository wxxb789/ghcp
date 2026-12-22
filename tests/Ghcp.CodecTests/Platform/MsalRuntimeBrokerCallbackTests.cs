using System.Reflection;
using System.Runtime.Versioning;
using Ghcp.Features.M365BrokerCredential;
using Ghcp.Platform;
using Ghcp.Platform.Windows;
using TUnit.Core.Enums;
using static Ghcp.CodecTests.Platform.FakeMsalRuntimeAbi;

namespace Ghcp.CodecTests.Platform;

[SupportedOSPlatform("windows")]
[NotInParallel]
public sealed class MsalRuntimeBrokerCallbackTests
{
    private static readonly TimeSpan Call = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SignIn = TimeSpan.FromSeconds(120);

    private static bool ShutdownDone(MsalRuntimeM365TokenBroker broker) =>
        (bool)typeof(MsalRuntimeM365TokenBroker)
            .GetField("shutdownDone", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(broker)!;

    [Test, Timeout(10_000)]
    public async Task CrossThreadDisposeWhileCallbackFrameUnwindsDefersShutdown(CancellationToken ct)
    {
        var abi = new FakeMsalRuntimeAbi();
        var provisioner = new FakeMsalRuntimeProvisioner();
        var clock = new TimerObservingClock();
        abi.Script(StartKind.DiscoverAccounts).Hold = true;
        var pendingAdded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        abi.PendingAdded = () => pendingAdded.TrySetResult();
        bool hookRan = false;
        MsalRuntimeM365TokenBroker? target = null;
        using var broker = new MsalRuntimeM365TokenBroker(
            abi, provisioner, clock, Call, SignIn, false, () =>
            {
                hookRan = true;
                Task dispose = Task.Run(target!.Dispose, ct);
                if (!dispose.Wait(TimeSpan.FromSeconds(5), ct))
                {
                    throw new TimeoutException("dispose did not complete while the callback frame was unwinding");
                }
            });
        target = broker;
        long sequence = clock.TimerSequence;
        Task<M365BrokerResult<IReadOnlyList<M365BrokerAccount>>> running = broker.ListAccountsAsync(ct).AsTask();
        await pendingAdded.Task.WaitAsync(ct);
        await clock.WaitForTimerAsync(Call, sequence).WaitAsync(ct);
        clock.Advance(Call);
        M365BrokerResult<IReadOnlyList<M365BrokerAccount>> result = await running.WaitAsync(ct);
        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Timeout);
        await Assert.That(abi.ShutdownCalls).IsEqualTo(0);
        Task callback = Task.Run(() => abi.CompletePending(StartKind.DiscoverAccounts), ct);
        await callback.WaitAsync(ct);
        await Assert.That(hookRan).IsTrue();
        await Assert.That(abi.ShutdownCalls).IsEqualTo(0);
        await Assert.That(abi.ShutdownInCallbackCalls).IsEqualTo(0);
        await Assert.That(ShutdownDone(broker)).IsTrue();
        await Assert.That(provisioner.Disposed).IsTrue();
        abi.AssertNoCallbackViolations();
    }
}
