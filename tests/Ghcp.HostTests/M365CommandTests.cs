using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using Ghcp.Features.M365BrokerCredential;
using Ghcp.Features.M365Command;
using Ghcp.Hosting;
using Ghcp.Platform;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.HostTests;

public sealed class M365CommandTests
{
    [Test, Timeout(10_000)]
    [Arguments("")]
    [Arguments("winrt,winrt")]
    [Arguments("wam")]
    [Arguments("WinRT")]
    [Arguments(" winrt")]
    [Arguments("winrt,")]
    public async Task InvalidBackendsExitWithOptionError(string names, CancellationToken cancellationToken)
    {
        int exitCode = await GhcpCli.InvokeAsync(["m365", "status", "--auth-backends", names]).WaitAsync(cancellationToken);

        await Assert.That(exitCode).IsEqualTo(2);
    }

    [Test, Timeout(10_000)]
    public async Task RemovedHelperAndUnknownM365OptionsAreNormalParseErrors(CancellationToken cancellationToken)
    {
        int expected = await GhcpCli.InvokeAsync(["start", "--unknown-x"]).WaitAsync(cancellationToken);

        await Assert.That(await GhcpCli.InvokeAsync(["start", "--msc-auth-exe", "x"])).IsEqualTo(expected);
        await Assert.That(await GhcpCli.InvokeAsync(["m365", "token", "--show-token"])).IsEqualTo(expected);
    }

    [Test, Timeout(10_000)]
    public async Task StatusShowsConfiguredOrderWithoutTokenListOrInstallCalls(CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        var winrt = new FakeM365Broker("winrt", clock);
        var msal = new FakeM365Broker("msal", clock) { Availability = new(M365AvailabilityKind.Installable, "download needed") };
        (int exit, string output, string error) = await InvokeAsync(
            options => new([winrt, msal], options, clock), ct, "status", "--auth-backends", "msal,winrt", "--json");

        await Assert.That(exit).IsEqualTo(0);
        using var doc = JsonDocument.Parse(output);
        await Assert.That(doc.RootElement[0].GetProperty("backend").GetString()).IsEqualTo("msal");
        await Assert.That(doc.RootElement[0].GetProperty("availability").GetString()).IsEqualTo("Installable");
        await Assert.That(doc.RootElement[0].GetProperty("cause").GetString()).IsEqualTo("download needed");
        await Assert.That(doc.RootElement[0].GetProperty("installState").GetProperty("kind").GetString()).IsEqualTo("NotInstalled");
        await Assert.That(doc.RootElement[1].GetProperty("backend").GetString()).IsEqualTo("winrt");
        await Assert.That(error.Length + msal.InstallCalls + winrt.ListCalls + winrt.SilentCalls).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    [Arguments(true, true)]
    [Arguments(true, false)]
    [Arguments(false, false)]
    public async Task AccountsUsesFirstReadyBackendAndDeduplicatesIncludingEmptySuccess(bool ready, bool withAccounts, CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        var winrt = new FakeM365Broker("winrt", clock)
        {
            Availability = new(ready ? M365AvailabilityKind.Ready : M365AvailabilityKind.Unavailable),
            Accounts = withAccounts ? [FakeM365Broker.First, FakeM365Broker.First with { Username = "duplicate" }] : [],
        };
        var msal = new FakeM365Broker("msal", clock) { Availability = new(M365AvailabilityKind.Unavailable) };
        (int exit, string output, _) = await InvokeAsync(
            options => new([winrt, msal], options, clock), ct, "accounts", "--json");

        await Assert.That(exit).IsEqualTo(ready ? 0 : 1);
        using var doc = JsonDocument.Parse(output);
        if (ready)
        {
            await Assert.That(doc.RootElement.GetArrayLength()).IsEqualTo(withAccounts ? 1 : 0);
            if (withAccounts)
            {
                await Assert.That(doc.RootElement[0].GetProperty("username").GetString()).IsEqualTo(FakeM365Broker.First.Username);
            }
        }
        else
        {
            await Assert.That(doc.RootElement.GetProperty("class").GetString()).IsEqualTo("Unavailable");
        }

        await Assert.That(msal.ListCalls + winrt.SilentCalls).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    [Arguments("login", true)]
    [Arguments("login", false)]
    [Arguments("token", true)]
    [Arguments("token", false)]
    public async Task TokenAndLoginPrintMetadataOnly(string action, bool json, CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        var broker = new FakeM365Broker("winrt", clock);
        string[] args = json ? [action, "--auth-backends", "winrt", "--account", FakeM365Broker.First.Username, "--json"]
            : [action, "--auth-backends", "winrt", "--account", FakeM365Broker.First.Username];
        (int exit, string output, string error) = await InvokeAsync(options => new([broker], options, clock), ct, args);

        await Assert.That(exit).IsEqualTo(0);
        await Assert.That(output.Contains(FakeM365Broker.FakeToken, StringComparison.Ordinal)).IsFalse();
        await Assert.That(output.Contains(FakeM365Broker.First.Username, StringComparison.Ordinal)).IsFalse();
        await Assert.That(error).IsEqualTo("");
        if (json)
        {
            using var doc = JsonDocument.Parse(output);
            await Assert.That(doc.RootElement.EnumerateObject().Count()).IsEqualTo(3);
            await Assert.That(doc.RootElement.GetProperty("backend").GetString()).IsEqualTo("winrt");
            await Assert.That(doc.RootElement.GetProperty("tokenLength").GetInt32()).IsEqualTo(FakeM365Broker.FakeToken.Length);
            await Assert.That(doc.RootElement.GetProperty("expiresAt").GetDateTimeOffset()).IsEqualTo(clock.GetUtcNow().AddHours(1));
        }
        else
        {
            await Assert.That(output.Contains("winrt: token length ", StringComparison.Ordinal)).IsTrue();
        }
    }

    [Test, Timeout(10_000)]
    [Arguments(M365FailureClass.NoUniqueAccount, 2, "no broker account matched; run ghcp m365 accounts or ghcp m365 login once")]
    [Arguments(M365FailureClass.Backend, 3, "the selected account could not obtain a gateway token; pick another account")]
    public async Task FailureHintsAreBoundedAndCarryExitClassInBothConsoleFormats(
        M365FailureClass kind, int exitClass, string hint, CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        var fake = new FakeM365Broker("winrt", clock);
        var failure = M365BrokerResults.Fail<M365BrokerToken>(kind, "Bearer " + FakeM365Broker.FakeToken + " " + new string('x', 700), 123);
        fake.Acquire = (_, _) => ValueTask.FromResult(failure);
        fake.SignIn = (_, _, _) => ValueTask.FromResult(failure);
        M365BrokerCredential Create(M365BrokerOptions options) => new([fake], options, clock);

        M365BrokerFailure direct = (await Create(new(["winrt"])).TokenAsync(ct)).Failure!;
        await Assert.That(direct.ExitClass).IsEqualTo(exitClass);
        await Assert.That(direct.Cause.StartsWith(hint, StringComparison.Ordinal)).IsTrue();
        await Assert.That(direct.Cause.Length).IsEqualTo(600);
        await Assert.That(direct.Entries!.Single().Cause.Length).IsEqualTo(600);

        (int tokenExit, string output, _) = await InvokeAsync(Create, ct, "token", "--auth-backends", "winrt", "--json");
        await Assert.That(tokenExit).IsEqualTo(1);
        using var doc = JsonDocument.Parse(output);
        await Assert.That(doc.RootElement.GetProperty("class").GetString()).IsEqualTo(kind.ToString());
        await Assert.That(doc.RootElement.GetProperty("exitClass").GetInt32()).IsEqualTo(exitClass);
        await Assert.That(doc.RootElement.GetProperty("cause").GetString()).IsEqualTo(direct.Cause);
        await Assert.That(doc.RootElement.GetProperty("entries")[0].GetProperty("code").GetInt32()).IsEqualTo(123);
        (int loginExit, _, string error) = await InvokeAsync(Create, ct, "login", "--auth-backends", "winrt");
        await Assert.That(loginExit).IsEqualTo(1);
        await Assert.That(error.Contains(hint, StringComparison.Ordinal)).IsTrue();
        await Assert.That((output + error).Contains(FakeM365Broker.FakeToken, StringComparison.Ordinal)).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FullScenarioDoesNotEmitTokensOrAccountNamesToLogs(CancellationToken ct)
    {
        var clock = new ObservingFakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
        var broker = new FakeM365Broker("winrt", clock);
        using var logs = new CapturingLoggerProvider();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton<IM365TokenBroker>(broker);
        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        await using ServiceProvider provider = services.BuildServiceProvider();
        M365BrokerCredential credential = M365BrokerCredential.Create(
            provider, new(["winrt"]), stopping: CancellationToken.None);

        async Task<(int Exit, string Output, string Error)> Run(string command) =>
            await InvokeAsync(_ => credential, ct, command, "--auth-backends", "winrt", "--json");

        (int accountsExit, string accounts, _) = await Run("accounts");
        (int tokenExit, string token, _) = await Run("token");
        clock.Advance(TimeSpan.FromMinutes(55) + TimeSpan.FromSeconds(1));
        (int reacquiredExit, string reacquired, _) = await Run("token");
        clock.Advance(TimeSpan.FromMinutes(55) + TimeSpan.FromSeconds(1));
        var never = new TaskCompletionSource<M365BrokerResult<M365BrokerToken>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        broker.Acquire = (_, _) =>
        {
            entered.SetResult();
            return new(never.Task);
        };
        Task<(int Exit, string Output, string Error)> waiting = Run("token");
        await entered.Task.WaitAsync(ct);
        clock.Advance(TimeSpan.FromSeconds(30));
        (int timeoutExit, string timeout, _) = await waiting.WaitAsync(ct);
        never.TrySetResult(FakeM365Broker.Token(clock.GetUtcNow()));
        (int loginExit, string login, _) = await Run("login");

        await Assert.That(new[] { accountsExit, tokenExit, reacquiredExit, timeoutExit, loginExit })
            .IsEquivalentTo([0, 0, 0, 1, 0]);
        await Assert.That(accounts.Contains(FakeM365Broker.First.Username, StringComparison.Ordinal)).IsTrue();
        await Assert.That(timeout.Contains("\"class\":\"Timeout\"", StringComparison.Ordinal)).IsTrue();
        await Assert.That((token + reacquired + timeout + login).Contains(FakeM365Broker.First.Username, StringComparison.Ordinal)).IsFalse();
        await Assert.That((accounts + token + reacquired + timeout + login).Contains(FakeM365Broker.FakeToken, StringComparison.Ordinal)).IsFalse();
        await Assert.That(logs.Messages.Any(message => message.Contains(FakeM365Broker.First.Username, StringComparison.Ordinal)
            || message.Contains(FakeM365Broker.FakeToken, StringComparison.Ordinal))).IsFalse();
        await Assert.That(broker.SilentCalls).IsEqualTo(3);
        await Assert.That(broker.SignInCalls).IsEqualTo(1);
    }

    private static async Task<(int Exit, string Output, string Error)> InvokeAsync(
        Func<M365BrokerOptions, M365BrokerCredential> create, CancellationToken ct, params string[] options)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var root = new RootCommand();
        root.Subcommands.Add(M365Command.Create(create, output, error));
        int exit = await root.Parse(["m365", .. options]).InvokeAsync().WaitAsync(ct);
        return (exit, output.ToString(), error.ToString());
    }
}
