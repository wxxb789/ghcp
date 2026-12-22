using Ghcp.Platform;

namespace Ghcp.CodecTests.Platform;

internal sealed class FakeDelayedM365Broker(string name, TimeProvider time, TimeSpan? availabilityDelay = null) : IM365TokenBroker
{
    private readonly TimeSpan delay = availabilityDelay ?? TimeSpan.FromSeconds(29);
    internal int AvailabilityCalls { get; private set; }
    internal int ListCalls { get; private set; }
    internal int SilentCalls { get; private set; }

    public string Name => name;

    public async ValueTask<M365BackendAvailability> GetAvailabilityAsync(CancellationToken cancellationToken)
    {
        AvailabilityCalls++;
        await Task.Delay(delay, time, cancellationToken);
        return new M365BackendAvailability(M365AvailabilityKind.Ready);
    }

    public async ValueTask<M365BrokerResult<IReadOnlyList<M365BrokerAccount>>> ListAccountsAsync(
        CancellationToken cancellationToken)
    {
        ListCalls++;
        await Task.Delay(delay, time, cancellationToken);
        return M365BrokerResults.Success<IReadOnlyList<M365BrokerAccount>>(
            [new("oid.tenant", "fake@example.test", "login.microsoftonline.com")]);
    }

    public async ValueTask<M365BrokerResult<M365BrokerToken>> AcquireSilentAsync(
        string homeAccountId, CancellationToken cancellationToken)
    {
        SilentCalls++;
        await Task.Delay(delay, time, cancellationToken);
        return M365BrokerResults.Fail<M365BrokerToken>(M365FailureClass.Backend, "fake B could not acquire");
    }

    public ValueTask<M365BrokerResult<M365BrokerToken>> SignInAsync(
        M365BrokerAccount? account, string? loginHint, CancellationToken cancellationToken) =>
        ValueTask.FromResult(M365BrokerResults.Fail<M365BrokerToken>(M365FailureClass.Backend, "not used"));

    public M365BackendInstallState GetInstallState() => new(M365InstallKind.NotApplicable);

    public ValueTask<M365BrokerResult<M365BackendInstallState>> InstallAsync(
        Action<string>? notice, CancellationToken cancellationToken) =>
        ValueTask.FromResult(M365BrokerResults.Success(new M365BackendInstallState(M365InstallKind.NotApplicable)));

    public ValueTask<M365BrokerResult<M365BackendInstallState>> InstallInBackgroundAsync(
        Action<string>? notice, CancellationToken cancellationToken) => InstallAsync(notice, cancellationToken);
}
