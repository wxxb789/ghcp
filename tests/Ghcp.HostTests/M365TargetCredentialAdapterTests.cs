using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.M365BrokerCredential;
using Ghcp.Features.M365Target;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.UpstreamCredentials;
using Ghcp.Platform;
using Microsoft.Extensions.Time.Testing;
using static Ghcp.HostTests.FakeM365Broker;

namespace Ghcp.HostTests;

public sealed class M365TargetCredentialAdapterTests
{
    private const string Hint = "the selected account could not obtain a gateway token; pick another account";

    [Test, Timeout(10_000)]
    public async Task TokenSuccessReturnsM365Bearer(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var winrt = new FakeM365Broker("winrt", time);
        var credential = new M365BrokerCredential([winrt], new(["winrt"]), time);
        var target = new M365Target(credential, new Uri(M365HostSupport.DefaultEndpoint), M365HostSupport.Dispatcher(time));

        UpstreamBearer bearer = await target.GetBearerAsync(ct);

        await Assert.That(bearer.Token).IsEqualTo(FakeToken);
        await Assert.That(bearer.Profile).IsEqualTo(UpstreamHeaderProfile.M365);
        await Assert.That(bearer.ExpiresAt).IsEqualTo(time.GetUtcNow().AddHours(1));
        await Assert.That(bearer.ApiBase).IsEqualTo(new Uri(M365HostSupport.DefaultEndpoint + "/"));
    }

    [Test, Timeout(10_000)]
    public async Task ApiBaseIsTheSelectedEndpoint(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var winrt = new FakeM365Broker("winrt", time);
        var credential = new M365BrokerCredential([winrt], new(["winrt"]), time);
        var endpoint = new Uri(M365HostSupport.SecondEndpoint + "/");
        var target = new M365Target(credential, endpoint, M365HostSupport.Dispatcher(time));

        UpstreamBearer bearer = await target.GetBearerAsync(ct);

        await Assert.That(target.ApiBase).IsEqualTo(endpoint);
        await Assert.That(credential.ApiBase).IsEqualTo(endpoint);
        await Assert.That(bearer.ApiBase).IsEqualTo(endpoint);
    }

    [Test, Timeout(10_000)]
    public async Task BearerCarriesM365Profile(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var winrt = new FakeM365Broker("winrt", time);
        var credential = new M365BrokerCredential([winrt], new(["winrt"]), time);
        var target = new M365Target(credential, new Uri(M365HostSupport.DefaultEndpoint), M365HostSupport.Dispatcher(time));

        UpstreamBearer bearer = await credential.GetBearerAsync(ct);

        await Assert.That(bearer.Profile).IsEqualTo(UpstreamHeaderProfile.M365);
        await Assert.That((await target.GetBearerAsync(ct)).Profile).IsEqualTo(UpstreamHeaderProfile.M365);
    }

    [Test, Timeout(10_000)]
    public async Task CurrentTokenDoesNotTriggerAcquisition(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var winrt = new FakeM365Broker("winrt", time);
        var credential = new M365BrokerCredential([winrt], new(["winrt"]), time);
        var target = new M365Target(credential, new Uri(M365HostSupport.DefaultEndpoint), M365HostSupport.Dispatcher(time));

        await Assert.That(target.CurrentToken).IsNull();
        await Assert.That(winrt.AvailabilityCalls).IsEqualTo(0);
        await Assert.That(winrt.ListCalls).IsEqualTo(0);
        await Assert.That(winrt.SilentCalls).IsEqualTo(0);
        await target.GetBearerAsync(ct);
        await Assert.That(target.CurrentToken).IsEqualTo(FakeToken);
        int silent = winrt.SilentCalls;
        await Assert.That(target.CurrentToken).IsEqualTo(FakeToken);
        await Assert.That(winrt.SilentCalls).IsEqualTo(silent);
    }

    [Test, Timeout(10_000)]
    public async Task ConcurrentAcquireIsSingleFlight(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var winrt = new FakeM365Broker("winrt", time)
        {
            Acquire = async (_, _) =>
            {
                entered.TrySetResult();
                await release.Task;
                return Token(time.GetUtcNow().AddHours(1));
            },
        };
        var credential = new M365BrokerCredential([winrt], new(["winrt"]), time);

        Task<UpstreamBearer>[] calls = [.. Enumerable.Range(0, 8).Select(_ => credential.GetBearerAsync(ct).AsTask())];
        await entered.Task.WaitAsync(ct);
        await Assert.That(winrt.SilentCalls).IsEqualTo(1);
        release.SetResult();
        UpstreamBearer[] bearers = await Task.WhenAll(calls);

        await Assert.That(winrt.SilentCalls).IsEqualTo(1);
        await Assert.That(bearers.All(bearer => bearer.Token == FakeToken && bearer.Profile == UpstreamHeaderProfile.M365)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task CachedTokenReusedOutsideSkew(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var winrt = new FakeM365Broker("winrt", time);
        var credential = new M365BrokerCredential([winrt], new(["winrt"]), time);

        await credential.GetBearerAsync(ct);
        time.Advance(TimeSpan.FromMinutes(54) + TimeSpan.FromSeconds(59));
        UpstreamBearer second = await credential.GetBearerAsync(ct);

        await Assert.That(second.Token).IsEqualTo(FakeToken);
        await Assert.That(winrt.SilentCalls).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task TokenReacquiredInsideFiveMinuteSkew(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var winrt = new FakeM365Broker("winrt", time);
        var credential = new M365BrokerCredential([winrt], new(["winrt"]), time);

        await credential.GetBearerAsync(ct);
        time.Advance(TimeSpan.FromMinutes(55) + TimeSpan.FromSeconds(1));
        await credential.GetBearerAsync(ct);

        await Assert.That(winrt.SilentCalls).IsEqualTo(2);
    }

    [Test, Timeout(10_000)]
    public async Task UnavailableCauseIsBoundedTo400KeepingFullHint(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        string detail = string.Join(' ', Enumerable.Repeat("failure-detail", 80));
        var winrt = new FakeM365Broker("winrt", time)
        {
            Acquire = (_, _) => ValueTask.FromResult(M365BrokerResults.Fail<M365BrokerToken>(M365FailureClass.Backend, detail)),
        };
        var credential = new M365BrokerCredential([winrt], new(["winrt"]), time);

        UpstreamTargetUnavailableException error = (await Assert.ThrowsAsync<UpstreamTargetUnavailableException>(
            async () => await credential.GetBearerAsync(ct)))!;

        await Assert.That(error.Cause.StartsWith(Hint, StringComparison.Ordinal)).IsTrue().Because(error.Cause);
        await Assert.That(error.Cause.Length <= 400).IsTrue();
        await Assert.That(error.Cause.Length).IsEqualTo(400);
    }

    [Test, Timeout(10_000)]
    public async Task UnavailableCauseKeepsFullHintWithTwo600CharacterEntries(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        string first = new('a', 600);
        string second = new('b', 600);
        var winrt = new FakeM365Broker("winrt", time)
        {
            Acquire = (_, _) => ValueTask.FromResult(M365BrokerResults.Fail<M365BrokerToken>(M365FailureClass.Backend, first)),
        };
        var msal = new FakeM365Broker("msal", time)
        {
            Acquire = (_, _) => ValueTask.FromResult(M365BrokerResults.Fail<M365BrokerToken>(M365FailureClass.Backend, second)),
        };
        var credential = new M365BrokerCredential([msal, winrt], new(["winrt", "msal"]), time);

        UpstreamTargetUnavailableException error = (await Assert.ThrowsAsync<UpstreamTargetUnavailableException>(
            async () => await credential.GetBearerAsync(ct)))!;

        await Assert.That(error.Cause.StartsWith(Hint, StringComparison.Ordinal)).IsTrue().Because(error.Cause);
        await Assert.That(error.Cause.Length <= 400).IsTrue();
        await Assert.That(error.Cause.Length).IsEqualTo(400);
    }

    [Test, Timeout(10_000)]
    public async Task UnavailableCauseRedactsBearerAndJwtValues(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        const string secret = "SUPER-SECRET-BEARER-VALUE";
        const string jwt = "eyJhbGciOiJub25lIn0.eyJzdWIiOiJ1c2VyIn0.signature";
        var winrt = new FakeM365Broker("winrt", time)
        {
            Acquire = (_, _) => ValueTask.FromResult(
                M365BrokerResults.Fail<M365BrokerToken>(M365FailureClass.Backend, $"Bearer {secret} {jwt}")),
        };
        var credential = new M365BrokerCredential([winrt], new(["winrt"]), time);

        UpstreamTargetUnavailableException error = (await Assert.ThrowsAsync<UpstreamTargetUnavailableException>(
            async () => await credential.GetBearerAsync(ct)))!;

        await Assert.That(error.Cause).Contains("[redacted]");
        await Assert.That(error.Cause).DoesNotContain(secret);
        await Assert.That(error.Cause).DoesNotContain(jwt);
        await Assert.That(error.Cause).DoesNotContain("eyJ");
    }

    [Test, Timeout(10_000)]
    public async Task RefreshAfterUnauthorizedReturnsNullWithoutAcquire(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var winrt = new FakeM365Broker("winrt", time);
        var credential = new M365BrokerCredential([winrt], new(["winrt"]), time);
        var target = new M365Target(credential, new Uri(M365HostSupport.DefaultEndpoint), M365HostSupport.Dispatcher(time));

        await Assert.That(await target.RefreshAfterUnauthorizedAsync(ct)).IsNull();
        await Assert.That(winrt.SilentCalls).IsEqualTo(0);
        await target.GetBearerAsync(ct);
        await Assert.That(await target.RefreshAfterUnauthorizedAsync(ct)).IsNull();
        await Assert.That(winrt.SilentCalls).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task SelectorChangeUpdatesOptionsAndRepins(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var winrt = new FakeM365Broker("winrt", time) { Accounts = [First, Second] };
        var credential = new M365BrokerCredential([winrt], new(["winrt"], Account: First.Username), time);

        await credential.GetBearerAsync(ct);
        await Assert.That(winrt.LastSilentId).IsEqualTo(First.HomeAccountId);
        credential.UpdateOptions(new(["winrt"], Account: Second.Username));
        await credential.GetBearerAsync(ct);

        await Assert.That(winrt.LastSilentId).IsEqualTo(Second.HomeAccountId);
        await Assert.That(winrt.SilentCalls).IsEqualTo(2);
    }

    [Test, Timeout(10_000)]
    public async Task AuthBackendsChangeUpdatesNextPassOrder(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var winrt = new FakeM365Broker("winrt", time);
        var msal = new FakeM365Broker("msal", time);
        var credential = new M365BrokerCredential([winrt, msal], new(["winrt", "msal"]), time);

        await credential.GetBearerAsync(ct);
        await Assert.That(credential.LastServingBackend).IsEqualTo("winrt");
        time.Advance(TimeSpan.FromHours(1));
        credential.UpdateOptions(new(["msal", "winrt"]));
        await credential.GetBearerAsync(ct);

        await Assert.That(credential.LastServingBackend).IsEqualTo("msal");
        await Assert.That(msal.SilentCalls).IsEqualTo(1);
        await Assert.That(winrt.SilentCalls).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task AccountUpnAndFlagBindOptionsWithPrecedence(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var winrt = new FakeM365Broker("winrt", time) { Accounts = [First, Second] };
        var config = new M365Config(First.Username, Second.Username, null, null, new Dictionary<string, System.Text.Json.JsonElement>());

        M365BrokerOptions configured = M365TargetConfiguration.BrokerOptionsFor(config);
        var first = new M365BrokerCredential([winrt], configured, time);
        await first.GetBearerAsync(ct);
        await Assert.That(winrt.LastSilentId).IsEqualTo(First.HomeAccountId);

        M365BrokerOptions flagged = M365TargetConfiguration.BrokerOptionsFor(config, Second.HomeAccountId);
        var second = new M365BrokerCredential([winrt], flagged, time);
        await second.GetBearerAsync(ct);
        await Assert.That(winrt.LastSilentId).IsEqualTo(Second.HomeAccountId);
    }

    [Test, Timeout(10_000)]
    public async Task NonWindowsBackendUnavailableCauseIsPreserved(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        const string cause = "M365 requires the Windows token broker";
        var winrt = new UnsupportedM365TokenBroker("winrt", cause);
        var msal = new UnsupportedM365TokenBroker("msal", cause);
        var credential = new M365BrokerCredential([winrt, msal], new(["winrt", "msal"]), time);

        UpstreamTargetUnavailableException error = (await Assert.ThrowsAsync<UpstreamTargetUnavailableException>(
            async () => await credential.GetBearerAsync(ct)))!;

        await Assert.That(error.Cause).Contains(cause);
        await Assert.That(error.Cause.Length <= 400).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task LastServingBackendReportsRule7Backend(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var winrt = new FakeM365Broker("winrt", time)
        {
            Acquire = (_, _) => ValueTask.FromResult(M365BrokerResults.Fail<M365BrokerToken>(M365FailureClass.Backend, "failed")),
        };
        var msal = new FakeM365Broker("msal", time);
        var credential = new M365BrokerCredential([winrt, msal], new(["winrt", "msal"]), time);

        await credential.GetBearerAsync(ct);

        await Assert.That(credential.LastServingBackend).IsEqualTo("msal");
        await Assert.That(msal.SilentCalls).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task InstallStateReadsThroughCredentialWithoutAcquiringToken(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var winrt = new FakeM365Broker("winrt", time);
        var msal = new FakeM365Broker("msal", time) { Availability = new(M365AvailabilityKind.Installable, "not installed") };
        var credential = new M365BrokerCredential([msal, winrt], new(["msal", "winrt"]), time);

        M365BackendInstallState state = credential.GetInstallState();
        IReadOnlyList<M365BackendStatus> statuses = await credential.StatusAsync(ct);

        await Assert.That(state.Kind).IsEqualTo(M365InstallKind.NotInstalled);
        await Assert.That(statuses.Count).IsEqualTo(2);
        await Assert.That(statuses[0].Backend).IsEqualTo("msal");
        await Assert.That(statuses[0].InstallState.Kind).IsEqualTo(M365InstallKind.NotInstalled);
        await Assert.That(winrt.SilentCalls).IsEqualTo(0);
        await Assert.That(msal.SilentCalls).IsEqualTo(0);
        await Assert.That(winrt.ListCalls).IsEqualTo(0);
        await Assert.That(msal.ListCalls).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task DisposeCancelsBackgroundInstallAndFlight(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var installStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var installCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var msal = new FakeM365Broker("msal", time)
        {
            Availability = new(M365AvailabilityKind.Installable, "not installed"),
            Install = async token =>
            {
                installStarted.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, time, token);
                }
                catch (OperationCanceledException)
                {
                    installCancelled.TrySetResult();
                    throw;
                }

                return M365BrokerResults.Success(new M365BackendInstallState(M365InstallKind.Installed));
            },
        };
        var installCredential = new M365BrokerCredential([msal], new(["msal"]), time);
        _ = await installCredential.TokenAsync(ct);
        await installStarted.Task.WaitAsync(ct);
        installCredential.Dispose();
        await installCancelled.Task.WaitAsync(ct);

        var flightStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var flightCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var winrt = new FakeM365Broker("winrt", time)
        {
            Acquire = async (_, token) =>
            {
                flightStarted.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, time, token);
                }
                catch (OperationCanceledException)
                {
                    flightCancelled.TrySetResult();
                    throw;
                }

                return Token(time.GetUtcNow().AddHours(1));
            },
        };
        var flightCredential = new M365BrokerCredential([winrt], new(["winrt"]), time);
        Task<UpstreamBearer> pending = flightCredential.GetBearerAsync(ct).AsTask();
        await flightStarted.Task.WaitAsync(ct);
        flightCredential.Dispose();
        await flightCancelled.Task.WaitAsync(ct);
        await Assert.ThrowsAsync<UpstreamTargetUnavailableException>(async () => await pending);
        await Assert.That(msal.InstallCalls).IsEqualTo(1);
    }
}
