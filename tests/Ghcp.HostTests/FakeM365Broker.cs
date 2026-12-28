using Ghcp.Platform;

namespace Ghcp.HostTests;

internal sealed class FakeM365Broker(string name, TimeProvider time) : IM365TokenBroker
{
    internal const string FakeToken = "FAKE-M365-TEST-TOKEN";
    internal static readonly M365BrokerAccount First = new("first.tenant", "first@example.test", "example.test");
    internal static readonly M365BrokerAccount Second = new("second.tenant", "second@example.test", "example.test");

    private int availabilityCalls;
    private int listCalls;
    private int silentCalls;
    private int signInCalls;
    private int installCalls;
    private int backgroundInstallCalls;
    internal int AvailabilityCalls => Volatile.Read(ref availabilityCalls);
    internal int ListCalls => Volatile.Read(ref listCalls);
    internal int SilentCalls => Volatile.Read(ref silentCalls);
    internal int SignInCalls => Volatile.Read(ref signInCalls);
    internal int InstallCalls => Volatile.Read(ref installCalls);
    internal int BackgroundInstallCalls => Volatile.Read(ref backgroundInstallCalls);
    internal M365BackendAvailability Availability { get; set; } = new(M365AvailabilityKind.Ready);
    internal M365BackendInstallState? InstallStateOverride { get; set; }
    internal IReadOnlyList<M365BrokerAccount> Accounts { get; set; } = [First];
    internal Func<CancellationToken, ValueTask<M365BackendAvailability>>? Check { get; set; }
    internal Func<CancellationToken, ValueTask<M365BrokerResult<IReadOnlyList<M365BrokerAccount>>>>? List { get; set; }
    internal Func<string, CancellationToken, ValueTask<M365BrokerResult<M365BrokerToken>>>? Acquire { get; set; }
    internal Func<M365BrokerAccount?, string?, CancellationToken, ValueTask<M365BrokerResult<M365BrokerToken>>>? SignIn { get; set; }
    internal Func<CancellationToken, ValueTask<M365BrokerResult<M365BackendInstallState>>>? Install { get; set; }
    internal string? LastSilentId { get; private set; }
    internal string? LastHint { get; private set; }
    internal M365BrokerAccount? LastSignInAccount { get; private set; }

    public string Name => name;

    public ValueTask<M365BackendAvailability> GetAvailabilityAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref availabilityCalls);
        return Check?.Invoke(cancellationToken) ?? ValueTask.FromResult(Availability);
    }

    public ValueTask<M365BrokerResult<IReadOnlyList<M365BrokerAccount>>> ListAccountsAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref listCalls);
        return List?.Invoke(cancellationToken) ?? ValueTask.FromResult(M365BrokerResults.Success(Accounts));
    }

    public ValueTask<M365BrokerResult<M365BrokerToken>> AcquireSilentAsync(string homeAccountId, CancellationToken cancellationToken)
    {
        LastSilentId = homeAccountId;
        Interlocked.Increment(ref silentCalls);
        return Acquire?.Invoke(homeAccountId, cancellationToken) ?? ValueTask.FromResult(
            Accounts.Any(account => account.HomeAccountId == homeAccountId)
                ? Token(time.GetUtcNow().AddHours(1))
                : M365BrokerResults.Fail<M365BrokerToken>(M365FailureClass.NoUniqueAccount, "account absent"));
    }

    public ValueTask<M365BrokerResult<M365BrokerToken>> SignInAsync(
        M365BrokerAccount? account, string? loginHint, CancellationToken cancellationToken)
    {
        LastSignInAccount = account;
        LastHint = loginHint;
        Interlocked.Increment(ref signInCalls);
        return SignIn?.Invoke(account, loginHint, cancellationToken)
            ?? ValueTask.FromResult(Token(time.GetUtcNow().AddHours(1)));
    }

    public M365BackendInstallState GetInstallState() =>
        InstallStateOverride
        ?? new(Availability.Kind == M365AvailabilityKind.Installable ? M365InstallKind.NotInstalled : M365InstallKind.NotApplicable);

    public ValueTask<M365BrokerResult<M365BackendInstallState>> InstallAsync(
        Action<string>? notice, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref installCalls);
        return Install?.Invoke(cancellationToken)
            ?? ValueTask.FromResult(M365BrokerResults.Success(M365BackendInstallState.NotApplicable));
    }

    public ValueTask<M365BrokerResult<M365BackendInstallState>> InstallInBackgroundAsync(
        Action<string>? notice, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref backgroundInstallCalls);
        return InstallAsync(notice, cancellationToken);
    }

    internal static M365BrokerResult<M365BrokerToken> Token(DateTimeOffset expires) =>
        M365BrokerResults.Success(new M365BrokerToken(FakeToken, expires));
}
