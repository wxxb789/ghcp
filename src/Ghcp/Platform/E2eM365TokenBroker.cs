#if GHCP_E2E_SEAMS
namespace Ghcp.Platform;

/// <summary>
/// ui-e2e only: a deterministic M365 token broker that stands in for the Windows chain so the
/// published binary can be driven by the browser proof on any RID. The <c>winrt</c> instance always
/// fails silent acquisition, so the chain falls back to the serving <c>msal</c> instance and the
/// dashboard reports that backend without a reload. Compiled out of release builds (the
/// `GhcpE2eSeams` MSBuild property defines <c>GHCP_E2E_SEAMS</c>).
/// </summary>
internal sealed class E2eM365TokenBroker : IM365TokenBroker
{
    internal static readonly M365BrokerAccount First = new("ada.contoso", "ada@contoso.com", "contoso.com");
    internal static readonly M365BrokerAccount Second = new("grace.contoso", "grace@contoso.com", "contoso.com");

    private readonly bool serving;
    private readonly TimeProvider time;

    public E2eM365TokenBroker(string name, bool serving, TimeProvider time)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(time);
        Name = name;
        this.serving = serving;
        this.time = time;
    }

    public string Name { get; }

    public string? PinnedVersion => serving ? "1.2.3" : null;

    public ValueTask<M365BackendAvailability> GetAvailabilityAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult(serving
            ? new M365BackendAvailability(M365AvailabilityKind.Ready)
            : new M365BackendAvailability(M365AvailabilityKind.Unavailable, "fake winrt backend is unavailable"));

    public ValueTask<M365BrokerResult<IReadOnlyList<M365BrokerAccount>>> ListAccountsAsync(
        CancellationToken cancellationToken) =>
        serving
            ? ValueTask.FromResult(M365BrokerResults.Success<IReadOnlyList<M365BrokerAccount>>([First, Second]))
            : ValueTask.FromResult(
                M365BrokerResults.Fail<IReadOnlyList<M365BrokerAccount>>(M365FailureClass.Unavailable, "fake winrt backend failed"));

    public ValueTask<M365BrokerResult<M365BrokerToken>> AcquireSilentAsync(
        string homeAccountId, CancellationToken cancellationToken) =>
        serving
            ? ValueTask.FromResult(M365BrokerResults.Success(Token(Find(homeAccountId))))
            : ValueTask.FromResult(
                M365BrokerResults.Fail<M365BrokerToken>(M365FailureClass.Unavailable, "fake winrt backend failed"));

    public ValueTask<M365BrokerResult<M365BrokerToken>> SignInAsync(
        M365BrokerAccount? account, string? loginHint, CancellationToken cancellationToken) =>
        ValueTask.FromResult(
            M365BrokerResults.Success(Token(account ?? Hint(loginHint))));

    public M365BackendInstallState GetInstallState() =>
        serving
            ? new M365BackendInstallState(M365InstallKind.Installed, "/e2e/msalruntime", "1.2.3", true)
            : M365BackendInstallState.NotApplicable;

    public ValueTask<M365BrokerResult<M365BackendInstallState>> InstallAsync(
        Action<string>? notice, CancellationToken cancellationToken) =>
        ValueTask.FromResult(M365BrokerResults.Success(GetInstallState()));

    public ValueTask<M365BrokerResult<M365BackendInstallState>> InstallInBackgroundAsync(
        Action<string>? notice, CancellationToken cancellationToken) =>
        InstallAsync(notice, cancellationToken);

    private static M365BrokerAccount Find(string homeAccountId) =>
        homeAccountId == Second.HomeAccountId ? Second : First;

    private static M365BrokerAccount Hint(string? loginHint) =>
        string.IsNullOrWhiteSpace(loginHint) ? First : new M365BrokerAccount("hint.contoso", loginHint, "contoso.com");

    private M365BrokerToken Token(M365BrokerAccount account) =>
        new(
            "E2E-M365-FAKE-TOKEN",
            time.GetUtcNow().AddHours(1),
            servingBackend: Name,
            username: account.Username,
            homeAccountId: account.HomeAccountId,
            tenant: "contoso.onmicrosoft.com",
            environment: account.Environment);
}
#endif
