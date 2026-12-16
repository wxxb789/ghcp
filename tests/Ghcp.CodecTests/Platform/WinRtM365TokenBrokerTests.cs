using System.Runtime.Versioning;
using Ghcp.Platform;
using Ghcp.Platform.Windows;
using Microsoft.Extensions.Time.Testing;
using TUnit.Core.Enums;

namespace Ghcp.CodecTests.Platform;

[RunOn(OS.Windows)]
[SupportedOSPlatform("windows")]
public sealed class WinRtM365TokenBrokerTests
{
    private const string Home = "oid.72f988bf-86f1-41af-91ab-2d7cd011db47";
    private static readonly TimeSpan Call = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SignIn = TimeSpan.FromSeconds(120);

    [Test, Timeout(10_000)]
    [Arguments(0, 0, M365AvailabilityKind.Ready)]
    [Arguments(unchecked((int)0x80040154), 0, M365AvailabilityKind.Unavailable)]
    [Arguments(0, unchecked((int)0x80004002), M365AvailabilityKind.Unavailable)]
    public async Task AvailabilityOnlyActivatesAndQueriesInterop(int activation, int interop, M365AvailabilityKind expected, CancellationToken ct)
    {
        var layer = new FakeWinRt { ActivationError = activation, InteropError = interop };
        using var broker = new WinRtM365TokenBroker(layer, new FakeTimeProvider(), Call, SignIn);

        M365BackendAvailability state = await broker.GetAvailabilityAsync(ct);
        await Assert.That(state.Kind).IsEqualTo(expected);
        await Assert.That(state.Code).IsEqualTo(activation != 0 ? activation : interop != 0 ? interop : null);
        await Assert.That(layer.ProviderStarts + layer.AccountStarts + layer.TokenStarts).IsEqualTo(0);
        await Assert.That(layer.OutstandingStrings + layer.LiveCount).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    [Arguments(0, 1, true, null, 0)]
    [Arguments(0, 1, false, M365FailureClass.Backend, 0)]
    [Arguments(1, 1, true, M365FailureClass.Cancelled, 1)]
    [Arguments(2, 1, true, M365FailureClass.InteractionRequired, 2)]
    [Arguments(3, 1, true, M365FailureClass.InteractionRequired, 3)]
    [Arguments(4, 1, true, M365FailureClass.Backend, 4)]
    [Arguments(5, 1, true, M365FailureClass.Backend, 0x123)]
    [Arguments(6, 1, true, M365FailureClass.Backend, 6)]
    [Arguments(0, 2, true, M365FailureClass.Cancelled, 0)]
    [Arguments(0, 3, true, M365FailureClass.Backend, unchecked((int)0x81234567))]
    [Arguments(0, 4, true, M365FailureClass.Backend, 4)]
    public async Task NativeCompletionMapsStatusAndReleasesAllOwnedResources(
        int status, int asyncStatus, bool hasToken, M365FailureClass? expected, int code, CancellationToken ct)
    {
        var layer = new FakeWinRt { TokenStatus = status, AsyncStatus = asyncStatus, TokenText = hasToken ? "FAKE-WINRT-TOKEN" : "" };
        using (var broker = new WinRtM365TokenBroker(layer, new FakeTimeProvider(), Call, SignIn))
        {
            M365BrokerResult<M365BrokerToken> result = await broker.AcquireSilentAsync(Home, ct);
            await Assert.That(result.Failure?.Class).IsEqualTo(expected);
            await Assert.That(result.Failure?.Code).IsEqualTo(code == 0 ? null : code);
            await Assert.That(result.Value?.Value).IsEqualTo(expected is null ? layer.TokenText : null);
            await Assert.That(layer.RequestProperties["wam_compat"]).IsEqualTo("2.0");
            await Assert.That(layer.RequestProperties["authority"]).IsEqualTo("https://login.microsoftonline.com/72f988bf-86f1-41af-91ab-2d7cd011db47");
            await Assert.That(layer.Closes).IsEqualTo(3);
            await Assert.That(layer.LiveCount).IsEqualTo(2);
        }

        await Assert.That(layer.StringsCreated).IsEqualTo(layer.StringsDeleted);
        await Assert.That(layer.LiveCount + layer.AfterRelease).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task NullProviderIsUnavailableAtAcquireNotActivation(CancellationToken ct)
    {
        var layer = new FakeWinRt { NullProvider = true };
        using var broker = new WinRtM365TokenBroker(layer, new FakeTimeProvider(), Call, SignIn);

        await Assert.That((await broker.GetAvailabilityAsync(ct)).Kind).IsEqualTo(M365AvailabilityKind.Ready);
        await Assert.That((await broker.AcquireSilentAsync(Home, ct)).Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
        await Assert.That(layer.ProviderStarts).IsEqualTo(1);
        await Assert.That(layer.TokenStarts).IsEqualTo(0);
        await Assert.That(layer.LiveCount + layer.OutstandingStrings).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task DuplicateWinRtAccountsKeepFirstHandleAndMissingIdentityIsCounted(CancellationToken ct)
    {
        const string tenant = "72f988bf-86f1-41af-91ab-2d7cd011db47";
        var layer = new FakeWinRt
        {
            Accounts = [
                FakeWinRt.Account("first", "oid", tenant),
                FakeWinRt.Account("duplicate", "oid", tenant),
                FakeWinRt.Account("second", "other", "different"),
                FakeWinRt.Account("no-oid", "", tenant),
                FakeWinRt.Account("no-tenant", "oid", ""),
            ],
        };
        using (var broker = new WinRtM365TokenBroker(layer, new FakeTimeProvider(), Call, SignIn))
        {
            IReadOnlyList<M365BrokerAccount> accounts = (await broker.ListAccountsAsync(ct)).Value!;
            await Assert.That(accounts.Count).IsEqualTo(2);
            await Assert.That(accounts[0]).IsEqualTo(new M365BrokerAccount(Home, "first@example.test", "login.example.test"));
            await Assert.That(broker.IgnoredAccounts).IsEqualTo(2);
            var credential = new Features.M365BrokerCredential.M365BrokerCredential([broker], new(["winrt"]), new FakeTimeProvider());
            await Assert.That((await credential.TokenAsync(ct)).Value?.ServingBackend).IsEqualTo("winrt");
            await Assert.That(layer.UsedAccount).IsEqualTo("first");
        }

        await Assert.That(layer.LiveCount + layer.OutstandingStrings + layer.AfterRelease).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    [Arguments("0", 0L)]
    [Arguments("13441883768", 621355968000000000L + 1797410168L * TimeSpan.TicksPerSecond)]
    [Arguments("9223372036854775807", 0L)]
    [Arguments("-1", 0L)]
    [Arguments("malformed", 0L)]
    public async Task ExpiryUsesSecondsFrom1601AndRejectsInvalidValues(string expiry, long ticks, CancellationToken ct)
    {
        var layer = new FakeWinRt { Expiry = expiry };
        using var broker = new WinRtM365TokenBroker(layer, new FakeTimeProvider(), Call, SignIn);
        M365BrokerResult<M365BrokerToken> result = await broker.AcquireSilentAsync(Home, ct);
        await Assert.That(result.Value?.ExpiresAt.Ticks).IsEqualTo(ticks);
    }

    [Test, Timeout(10_000)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    public async Task InteractivePassesWindowAndAccountOrLoginHint(bool selected, bool noConsole, CancellationToken ct)
    {
        var layer = new FakeWinRt { Window = noConsole ? 0 : 234 };
        using var broker = new WinRtM365TokenBroker(layer, new FakeTimeProvider(), Call, SignIn);

        M365BrokerResult<M365BrokerToken> result = await broker.SignInAsync(
            selected ? new(Home, "one@example.test", "example.test") : null,
            selected ? null : "hint@example.test", ct);
        await Assert.That(result.Value?.Value).IsEqualTo(layer.TokenText);
        await Assert.That(layer.UsedWindow).IsEqualTo(noConsole ? layer.Foreground : layer.Window);
        await Assert.That(layer.ForegroundCalls).IsEqualTo(noConsole ? 1 : 0);
        await Assert.That(layer.UsedAccountOverload).IsEqualTo(selected);
        await Assert.That(layer.UsedAccount).IsEqualTo(selected ? "one" : null);
        await Assert.That(layer.RequestProperties.GetValueOrDefault("prompt")).IsEqualTo(selected ? "select_account" : null);
        await Assert.That(layer.RequestProperties.GetValueOrDefault("LoginHint")).IsEqualTo(selected ? null : "hint@example.test");
    }

    [Test, Timeout(10_000)]
    [Arguments(false, false, false)]
    [Arguments(false, false, true)]
    [Arguments(true, false, false)]
    [Arguments(true, true, false)]
    [Arguments(true, true, true)]
    public async Task SynchronousStartFailuresReleaseInputsWithoutAbandoning(
        bool interactive, bool selected, bool putCompleted, CancellationToken ct)
    {
        const int denied = unchecked((int)0x80070005);
        var layer = new FakeWinRt();
        var clock = new FakeTimeProvider();
        using (var broker = new WinRtM365TokenBroker(layer, clock, Call, SignIn))
        {
            M365BrokerAccount account = (await broker.ListAccountsAsync(ct)).Value!.Single();
            if (putCompleted)
            {
                layer.CompletionRegistrationError = denied;
            }
            else
            {
                layer.TokenStartError = denied;
            }

            for (int index = 0; index < 4; index++)
            {
                M365BrokerResult<M365BrokerToken> result = interactive
                    ? await broker.SignInAsync(selected ? account : null, null, ct)
                    : await broker.AcquireSilentAsync(Home, ct);
                await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Backend);
                await Assert.That(result.Failure?.Code).IsEqualTo(denied);
                await Assert.That(layer.LiveCount).IsEqualTo(2);
            }

            await Assert.That(layer.Cancels).IsEqualTo(0);
            await Assert.That((await broker.GetAvailabilityAsync(ct)).Kind).IsEqualTo(M365AvailabilityKind.Ready);
            await Assert.That(layer.StringsCreated).IsEqualTo(layer.StringsDeleted);
        }

        await Assert.That(layer.LiveCount + layer.AfterRelease).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task FourProviderDeadlinesDisableUntilRestartAndLateInvokeDoesCleanup(CancellationToken ct)
    {
        var layer = new FakeWinRt { HoldProvider = true };
        var time = new FakeTimeProvider();
        using var broker = new WinRtM365TokenBroker(layer, time, Call, SignIn);

        for (int index = 0; index < 4; index++)
        {
            Task<M365BrokerResult<M365BrokerToken>> pending = broker.AcquireSilentAsync(Home, ct).AsTask();
            time.Advance(Call - TimeSpan.FromMilliseconds(1));
            await Assert.That(pending.IsCompleted).IsFalse();
            time.Advance(TimeSpan.FromMilliseconds(1));

            await Assert.That((await pending.WaitAsync(ct)).Failure?.Class).IsEqualTo(M365FailureClass.Timeout);
            await Assert.That(layer.Cancels).IsEqualTo(index + 1);
            await Assert.That(layer.Closes).IsEqualTo(0);
            await Assert.That((await broker.GetAvailabilityAsync(ct)).Kind)
                .IsEqualTo(index < 3 ? M365AvailabilityKind.Ready : M365AvailabilityKind.Unavailable);
        }

        while (layer.Pending.TryDequeue(out Action<int>? complete))
        {
            complete(1);
        }

        await Assert.That(layer.Closes).IsEqualTo(4);
        await Assert.That(layer.LiveCount + layer.OutstandingStrings + layer.AfterRelease).IsEqualTo(0);
        await Assert.That((await broker.GetAvailabilityAsync(ct)).Kind).IsEqualTo(M365AvailabilityKind.Unavailable);
    }

    [Test, Timeout(10_000)]
    public async Task InvokeDuringCancelCannotReleaseTheActiveCancelBorrow(CancellationToken ct)
    {
        var layer = new FakeWinRt { HoldToken = true };
        var time = new FakeTimeProvider();
        using var added = new ManualResetEventSlim();
        using var resumeAfterAdd = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        using var proceed = new ManualResetEventSlim();
        layer.OperationAddRef = () =>
        {
            added.Set();
            resumeAfterAdd.Wait(ct);
        };
        layer.CancelEntered = () =>
        {
            entered.Set();
            proceed.Wait(ct);
        };
        using (var broker = new WinRtM365TokenBroker(layer, time, Call, SignIn))
        {
            Task<M365BrokerResult<M365BrokerToken>> pending = broker.AcquireSilentAsync(Home, ct).AsTask();
            bool hasCompletion = layer.Pending.TryDequeue(out Action<int>? complete);
            await Assert.That(hasCompletion).IsTrue();
            Task fire = Task.Run(() => time.Advance(Call), ct);

            try
            {
                added.Wait(ct);
                resumeAfterAdd.Set();
                entered.Wait(ct);
                complete!(1);
                await Assert.That(layer.Closes).IsEqualTo(2);
                await Assert.That(layer.AfterRelease).IsEqualTo(0);
            }
            finally
            {
                resumeAfterAdd.Set();
                proceed.Set();
                await fire.WaitAsync(ct);
            }

            await Assert.That((await pending.WaitAsync(ct)).Failure?.Class).IsEqualTo(M365FailureClass.Timeout);
            await Assert.That(layer.Cancels).IsEqualTo(1);
            await Assert.That(layer.Closes).IsEqualTo(3);
            await Assert.That(layer.LiveCount).IsEqualTo(2);
        }

        await Assert.That(layer.LiveCount + layer.OutstandingStrings + layer.AfterRelease).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task CompletionBetweenCountReadAndCasMakesCancelAMiss(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        using var observed = new ManualResetEventSlim();
        using var proceed = new ManualResetEventSlim();
        var layer = new FakeWinRt
        {
            HoldToken = true,
            BorrowObserved = () =>
            {
                observed.Set();
                proceed.Wait(ct);
            },
        };
        using var broker = new WinRtM365TokenBroker(layer, time, Call, SignIn);

        Task<M365BrokerResult<M365BrokerToken>> pending = broker.AcquireSilentAsync(Home, ct).AsTask();
        bool hasCompletion = layer.Pending.TryDequeue(out Action<int>? complete);
        await Assert.That(hasCompletion).IsTrue();
        Task fire = Task.Run(() => time.Advance(Call), ct);
        try
        {
            observed.Wait(ct);
            complete!(1);
            await Assert.That(layer.Closes).IsEqualTo(3);
        }
        finally
        {
            proceed.Set();
            await fire.WaitAsync(ct);
        }

        await Assert.That((await pending.WaitAsync(ct)).Failure?.Class).IsEqualTo(M365FailureClass.Timeout);
        await Assert.That(layer.Cancels + layer.OutstandingStrings + layer.AfterRelease).IsEqualTo(0);
        await Assert.That(layer.LiveCount).IsEqualTo(2);
    }
}
