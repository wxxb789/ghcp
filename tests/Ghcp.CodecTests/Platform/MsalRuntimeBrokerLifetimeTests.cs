using System.Runtime.Versioning;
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
}
