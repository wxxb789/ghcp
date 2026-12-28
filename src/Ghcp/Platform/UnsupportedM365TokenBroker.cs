namespace Ghcp.Platform;

public sealed class UnsupportedM365TokenBroker(string name, string cause) : IM365TokenBroker
{
    public string Name => name;

    public bool PlatformSupported => false;

    public ValueTask<M365BackendAvailability> GetAvailabilityAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult(new M365BackendAvailability(M365AvailabilityKind.Unavailable, cause));

    public ValueTask<M365BrokerResult<IReadOnlyList<M365BrokerAccount>>> ListAccountsAsync(CancellationToken cancellationToken) =>
        Unavailable<IReadOnlyList<M365BrokerAccount>>();

    public ValueTask<M365BrokerResult<M365BrokerToken>> AcquireSilentAsync(string homeAccountId, CancellationToken cancellationToken) =>
        Unavailable<M365BrokerToken>();

    public ValueTask<M365BrokerResult<M365BrokerToken>> SignInAsync(
        M365BrokerAccount? account, string? loginHint, CancellationToken cancellationToken) => Unavailable<M365BrokerToken>();

    public M365BackendInstallState GetInstallState() => M365BackendInstallState.NotApplicable;

    public ValueTask<M365BrokerResult<M365BackendInstallState>> InstallAsync(
        Action<string>? notice, CancellationToken cancellationToken) =>
        ValueTask.FromResult(M365BrokerResults.Success<M365BackendInstallState>(GetInstallState()));

    public ValueTask<M365BrokerResult<M365BackendInstallState>> InstallInBackgroundAsync(
        Action<string>? notice, CancellationToken cancellationToken) => InstallAsync(notice, cancellationToken);

    private ValueTask<M365BrokerResult<T>> Unavailable<T>() where T : class =>
        ValueTask.FromResult(M365BrokerResults.Fail<T>(M365FailureClass.Unavailable, cause));
}
