using System.Runtime.Versioning;
using Ghcp.Features.M365BrokerCredential;
using Ghcp.Platform;
using Ghcp.Platform.Windows;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.CodecTests.Platform;

[SupportedOSPlatform("windows")]
[NotInParallel]
public sealed class MsalRuntimeBrokerLifetimeTests
{
    private static readonly TimeSpan Call = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SignIn = TimeSpan.FromSeconds(120);

    private static MsalRuntimeM365TokenBroker NewBroker(
        FakeMsalRuntimeAbi abi, FakeMsalRuntimeProvisioner provisioner, FakeTimeProvider time) =>
        new(abi, provisioner, time, Call, SignIn);

    [Test, Timeout(10_000)]
    public async Task NonInsufficientBufferStringProbeErrorPreservesStatus(CancellationToken ct)
    {
        var abi = new FakeMsalRuntimeAbi { StringProbeErrorStatus = 6 };
        using var broker = NewBroker(abi, new FakeMsalRuntimeProvisioner(), new FakeTimeProvider());
        M365BrokerResult<IReadOnlyList<M365BrokerAccount>> result = await broker.ListAccountsAsync(ct);
        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Backend);
        await Assert.That(result.Failure?.Code).IsEqualTo(6);
        await Assert.That(result.Failure?.Cause).Contains("MSALRuntime error status 6");
        await Assert.That(abi.LiveErrors).IsEqualTo(0);
        abi.AssertNoCallbackViolations();
    }

    [Test, Timeout(10_000)]
    public async Task TwoBrokersShareOneProcessStartupAndShutdownAfterLastDispose(CancellationToken ct)
    {
        var abi = new FakeMsalRuntimeAbi();
        var provisionerA = new FakeMsalRuntimeProvisioner();
        var provisionerB = new FakeMsalRuntimeProvisioner();
        var clock = new FakeTimeProvider();
        using var brokerA = NewBroker(abi, provisionerA, clock);
        using var brokerB = NewBroker(abi, provisionerB, clock);
        await Assert.That((await brokerA.GetAvailabilityAsync(ct)).Kind).IsEqualTo(M365AvailabilityKind.Ready);
        await Assert.That((await brokerB.GetAvailabilityAsync(ct)).Kind).IsEqualTo(M365AvailabilityKind.Ready);
        await Assert.That(abi.StartupCalls).IsEqualTo(1);
        await Assert.That(abi.LastPiiEnabled).IsEqualTo(0);

        brokerA.Dispose();
        await Assert.That(abi.ShutdownCalls).IsEqualTo(0);
        await Assert.That((await brokerB.GetAvailabilityAsync(ct)).Kind).IsEqualTo(M365AvailabilityKind.Ready);
        await Assert.That(abi.StartupCalls).IsEqualTo(1);

        brokerB.Dispose();
        await Assert.That(abi.ShutdownCalls).IsEqualTo(1);
        abi.AssertNoCallbackViolations();
    }

    [Test, Timeout(10_000)]
    public async Task SequentialBrokersRestartNativeRuntimeAfterShutdown(CancellationToken ct)
    {
        var abi = new FakeMsalRuntimeAbi();
        using (var brokerA = NewBroker(abi, new FakeMsalRuntimeProvisioner(), new FakeTimeProvider()))
        {
            await Assert.That((await brokerA.GetAvailabilityAsync(ct)).Kind).IsEqualTo(M365AvailabilityKind.Ready);
            await Assert.That(abi.StartupCalls).IsEqualTo(1);
        }

        await Assert.That(abi.ShutdownCalls).IsEqualTo(1);
        using (var brokerB = NewBroker(abi, new FakeMsalRuntimeProvisioner(), new FakeTimeProvider()))
        {
            await Assert.That((await brokerB.GetAvailabilityAsync(ct)).Kind).IsEqualTo(M365AvailabilityKind.Ready);
            await Assert.That(abi.StartupCalls).IsEqualTo(2);
        }

        await Assert.That(abi.ShutdownCalls).IsEqualTo(2);
        abi.AssertNoCallbackViolations();
    }

    [Test, Timeout(10_000)]
    public async Task OpenBrokerProbeFailureCompletesShutdownDeferredByDisposedStartedPeer(CancellationToken ct)
    {
        var abi = new FakeMsalRuntimeAbi();
        var clock = new FakeTimeProvider();
        using var brokerA = NewBroker(abi, new FakeMsalRuntimeProvisioner(), clock);
        await Assert.That((await brokerA.GetAvailabilityAsync(ct)).Kind).IsEqualTo(M365AvailabilityKind.Ready);
        await Assert.That(abi.StartupCalls).IsEqualTo(1);

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probe = new TaskCompletionSource<M365BrokerResult<MsalRuntimeModule>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var provisionerB = new FakeMsalRuntimeProvisioner();
        int probes = 0;
        provisionerB.Check = token =>
        {
            if (Interlocked.Increment(ref probes) == 1)
            {
                entered.TrySetResult();
                return new ValueTask<M365BrokerResult<MsalRuntimeModule>>(probe.Task.WaitAsync(token));
            }

            return ValueTask.FromResult(provisionerB.ModuleResult);
        };
        using var brokerB = NewBroker(abi, provisionerB, clock);
        Task<M365BackendAvailability> probing = brokerB.GetAvailabilityAsync(ct).AsTask();
        await entered.Task.WaitAsync(ct);

        brokerA.Dispose();
        await Assert.That(abi.ShutdownCalls).IsEqualTo(0);

        probe.SetResult(M365BrokerResults.Fail<MsalRuntimeModule>(M365FailureClass.Unavailable, "probe failed"));
        await Assert.That((await probing.WaitAsync(ct)).Kind).IsEqualTo(M365AvailabilityKind.Unavailable);
        await Assert.That(abi.ShutdownCalls).IsEqualTo(1);
        await Assert.That(provisionerB.Disposed).IsFalse();
        await Assert.That((await brokerB.GetAvailabilityAsync(ct)).Kind).IsEqualTo(M365AvailabilityKind.Ready);
        await Assert.That(abi.StartupCalls).IsEqualTo(2);
        abi.AssertNoCallbackViolations();
    }

    [Test, Timeout(10_000)]
    public async Task StalledStartupTimesOutAndDisposeReturnsWithoutWaitingForIt(CancellationToken ct)
    {
        var abi = new FakeMsalRuntimeAbi();
        var clock = new TimerObservingClock();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        abi.StartupEntered = entered.Set;
        abi.StartupRelease = () => release.Wait(ct);
        var provisioner = new FakeMsalRuntimeProvisioner();
        var admissionReleased = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        MsalRuntimeM365TokenBroker broker = new(
            abi, provisioner, clock, Call, SignIn, false, () => admissionReleased.TrySetResult());
        try
        {
            TimeSpan deadline = TimeSpan.FromSeconds(5);
            long sequence = clock.TimerSequence;
            ValueTask<M365BrokerResult<IReadOnlyList<M365BrokerAccount>>> operation = M365BrokerDeadline.RunAsync(
                broker.ListAccountsAsync, deadline, clock, ct);
            await Task.Run(() => entered.Wait(ct), ct);
            await clock.WaitForTimerAsync(deadline, sequence).WaitAsync(ct);
            clock.Advance(deadline);

            M365BrokerResult<IReadOnlyList<M365BrokerAccount>> result = await operation;
            await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Timeout);

            Task dispose = Task.Run(broker.Dispose, ct);
            await dispose.WaitAsync(TimeSpan.FromSeconds(1), TimeProvider.System, ct);
            await Assert.That(abi.ShutdownCalls).IsEqualTo(0);

            release.Set();
            await admissionReleased.Task.WaitAsync(ct);
            await Assert.That(abi.StartupCalls).IsEqualTo(1);
            await Assert.That(abi.ShutdownCalls).IsEqualTo(1);
        }
        finally
        {
            release.Set();
            broker.Dispose();
        }

        abi.AssertNoCallbackViolations();
    }

    [Test, Timeout(10_000)]
    public async Task DisposalBetweenAdmissionAndModuleAcquireReturnsUnavailableInsteadOfThrowing(CancellationToken ct)
    {
        var abi = new FakeMsalRuntimeAbi();
        var provisioner = new FakeMsalRuntimeProvisioner { ThrowWhenDisposed = true };
        using var broker = NewBroker(abi, provisioner, new FakeTimeProvider());
        provisioner.BeforeAcquire = broker.Dispose;

        M365BackendAvailability availability = await broker.GetAvailabilityAsync(ct);

        await Assert.That(availability.Kind).IsEqualTo(M365AvailabilityKind.Unavailable);
        await Assert.That(availability.Cause).IsEqualTo("MSALRuntime broker disposed");
        await Assert.That(provisioner.Disposed).IsTrue();
    }
}
