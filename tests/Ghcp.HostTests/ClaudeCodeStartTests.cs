using System.CommandLine;
using System.Globalization;
using System.Net;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.StartCommand;
using Ghcp.MockUpstream;
using Ghcp.Platform;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Ghcp.HostTests;

public sealed class ClaudeCodeStartTests
{
    private const string Primary = "z-main-4.6";
    private const string Small = "a-small-4.5";
    private const string MainQuestion = "Select a model to use with Claude Code\n";
    private const string SmallQuestion = "Select a small model to use with Claude Code\n";
    private const string Options = "  1) " + Primary + "\n  2) " + Small + "\n> ";
    private const string Heading = "Claude Code command:\n";
    private const string Banner = "ghcp v";
    private const string NoModelsWarning =
        "ghcp: warning: Skipping the Claude Code command: the default target has no models yet.";
    private const string Cancelled = "ghcp: Claude Code model selection was cancelled.";

    private const string PickerCatalog = """
        {"data":[
            {"id":"not-in-picker","model_picker_enabled":false},
            {"id":"z-main-4.6","model_picker_enabled":true},
            {"id":"absent-picker-field"},
            {"id":"a-small-4.5","model_picker_enabled":true}
        ]}
        """;

    [Test, Timeout(10_000)]
    [Arguments("--claude-code", "", false)]
    [Arguments("-c", "1\n", true)]
    public async Task CliSwitchesPromptAndExitOnEof(string flag, string script, bool reachedSmallPrompt, CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        mock.Control.SetModelsBody(PickerCatalog);
        string home = HostFixture.NewTempDirectory("ghcp-claude-cli");
        try
        {
            using var input = new StringReader(script);
            using var output = new ClaudeCodeSignalWriter();
            using var error = new StringWriter { NewLine = "\n" };
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var root = new RootCommand();
            root.Subcommands.Add(StartCommand.Create(
                output, error, AccountMigrationStartFixture.Environment(home), OutboundGuard.Configure,
                consoleIn: input, commandShellDetectorOverride: new FixedShellDetector(CommandShell.Bash)));
            Task<int> run = root.Parse([
                "start", flag, "--host", "127.0.0.1", "--port", HostFixture.FindFreePort().ToString(CultureInfo.InvariantCulture),
                "--github-token", MockCredentials.GitHubToken, "--github-api-base-url", mock.Url,
            ]).InvokeAsync(new InvocationConfiguration { Output = output, Error = error }, cancellation.Token);

            await Task.WhenAny(run, output.BannerWritten).WaitAsync(ct);
            cancellation.Cancel();
            await Assert.That(await run.WaitAsync(ct)).IsEqualTo(2).Because(error.ToString());
            await Assert.That(output.ToString()).IsEqualTo(
                MainQuestion + Options + (reachedSmallPrompt ? SmallQuestion + Options : ""));
            await Assert.That(error.ToString().Split('\n')).Contains(Cancelled);
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test, Timeout(10_000)]
    public async Task BashLaunchLineUsesLiveEphemeralUrlBeforeBanner(CancellationToken ct)
    {
        StartResult result = await RunAsync(PickerCatalog, "1\n2\n", ct);
        await AssertServingAsync(result);
        var bound = new Uri(result.BoundUrl!);
        await Assert.That(bound.Host).IsEqualTo("127.0.0.1");
        await Assert.That(bound.Port).IsGreaterThan(0);
        string expected = PosixLine(result.BoundUrl!, Primary, Small);
        await Assert.That(result.Output).StartsWith(MainQuestion + Options + SmallQuestion + Options + Heading + expected + "\n" + Banner);
        await Assert.That(result.Output + result.Error).DoesNotContain(MockCredentials.GitHubToken);
        await Assert.That(result.Output + result.Error).DoesNotContain(MockCredentials.CopilotBearer);
    }

    [Test, Timeout(10_000)]
    public async Task PickerModelsKeepCatalogOrderAndCanBeSelectedById(CancellationToken ct)
    {
        StartResult result = await RunAsync(PickerCatalog, Small + "\n" + Primary + "\n", ct);
        await AssertServingAsync(result);
        string expected = PosixLine(result.BoundUrl!, Small, Primary);
        await Assert.That(result.Output).StartsWith(MainQuestion + Options + SmallQuestion + Options + Heading + expected + "\n");
        await Assert.That(result.Output).DoesNotContain("not-in-picker");
        await Assert.That(result.Output).DoesNotContain("absent-picker-field");
    }

    [Test, Timeout(10_000)]
    public async Task CatalogWithoutPickerModelsOffersAllIds(CancellationToken ct)
    {
        const string catalog = """{"data":[{"id":"second","model_picker_enabled":false},{"id":"first"}]}""";
        const string allOptions = "  1) second\n  2) first\n> ";
        StartResult result = await RunAsync(catalog, "1\n2\n", ct);
        await AssertServingAsync(result);
        string expected = PosixLine(result.BoundUrl!, "second", "first");
        await Assert.That(result.Output).StartsWith(MainQuestion + allOptions + SmallQuestion + allOptions + Heading + expected + "\n");
    }

    [Test, Timeout(10_000)]
    public async Task M365OnlyWithoutModelsWarnsAndKeepsServing(CancellationToken ct)
    {
        StartResult result = await RunAsync("", "", ct, target: TargetMode.M365Only);
        await AssertSkippedAsync(result);
    }

    [Test, Timeout(10_000)]
    public async Task RoutedEmptyDefaultWarnsInsteadOfUsingAnotherAccountsCatalog(CancellationToken ct)
    {
        StartResult result = await RunAsync("""{"data":[]}""", "", ct, target: TargetMode.Routed);
        await AssertSkippedAsync(result);
    }

    [Test, Timeout(10_000)]
    public async Task NonRoutedEmptyCatalogExitsBeforePromptAndBanner(CancellationToken ct)
    {
        StartResult result = await RunAsync("""{"data":[]}""", "", ct);
        await Assert.That(result.ExitCode).IsEqualTo(1).Because(result.Error);
        await Assert.That(result.BoundUrl).IsNotNull();
        await Assert.That(result.Error.Split('\n')).Contains("ghcp: Models should be loaded by now");
        await Assert.That(result.Output).IsEmpty();
    }

    [Test, Timeout(10_000)]
    public async Task RoutedLaunchLineUsesDefaultCatalogAndBaseHostname(CancellationToken ct)
    {
        StartResult result = await RunAsync(PickerCatalog, "1\n2\n", ct, CommandShell.Zsh, TargetMode.Routed);
        await AssertServingAsync(result);
        var bound = new Uri(result.BoundUrl!);
        string expected = PosixLine($"http://base.localhost:{bound.Port}", Primary, Small);
        await Assert.That(result.Output).StartsWith(MainQuestion + Options + SmallQuestion + Options + Heading + expected + "\n");
        await Assert.That(bound.Host).IsEqualTo("base.localhost");
        await Assert.That(result.Output).DoesNotContain("different-account-model");
    }

    [Test, Timeout(10_000)]
    [Arguments(CommandShell.Cmd)]
    [Arguments(CommandShell.PowerShell)]
    public async Task InjectedWindowsShellChangesLaunchLine(CommandShell shell, CancellationToken ct)
    {
        StartResult result = await RunAsync(PickerCatalog, "1\n2\n", ct, shell);
        await AssertServingAsync(result);
        string line = shell == CommandShell.Cmd
            ? $"set \"ANTHROPIC_BASE_URL={result.BoundUrl}\" & set \"ANTHROPIC_AUTH_TOKEN=dummy\" & "
              + $"set \"ANTHROPIC_MODEL={Primary}\" & set \"ANTHROPIC_DEFAULT_SONNET_MODEL={Primary}\" & "
              + $"set \"ANTHROPIC_DEFAULT_HAIKU_MODEL={Small}\" & set \"CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC=1\" & claude"
            : $"$env:ANTHROPIC_BASE_URL = '{result.BoundUrl}'; $env:ANTHROPIC_AUTH_TOKEN = 'dummy'; "
              + $"$env:ANTHROPIC_MODEL = '{Primary}'; $env:ANTHROPIC_DEFAULT_SONNET_MODEL = '{Primary}'; "
              + $"$env:ANTHROPIC_DEFAULT_HAIKU_MODEL = '{Small}'; $env:CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC = '1' && claude";
        await Assert.That(result.Output).Contains(Heading + line + "\n" + Banner);
    }

    [Test, Timeout(10_000)]
    public async Task InvalidSelectionRepromptsBeforeFishLaunchLine(CancellationToken ct)
    {
        StartResult result = await RunAsync(PickerCatalog, "bad\n2\n1\n", ct, CommandShell.Fish);
        await AssertServingAsync(result);
        string line = $"set -gx ANTHROPIC_BASE_URL {result.BoundUrl}; set -gx ANTHROPIC_AUTH_TOKEN dummy; "
            + $"set -gx ANTHROPIC_MODEL {Small}; set -gx ANTHROPIC_DEFAULT_SONNET_MODEL {Small}; "
            + $"set -gx ANTHROPIC_DEFAULT_HAIKU_MODEL {Primary}; set -gx CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC 1 && claude";
        await Assert.That(result.Output).StartsWith(MainQuestion + Options + "Invalid selection.\n"
            + MainQuestion + Options + SmallQuestion + Options + Heading + line + "\n" + Banner);
    }

    private static async Task AssertServingAsync(StartResult result)
    {
        await Assert.That(result.ExitCode).IsEqualTo(0).Because(result.Error);
        await Assert.That(result.Health).IsEqualTo(HttpStatusCode.OK).Because(result.Output);
    }

    private static async Task AssertSkippedAsync(StartResult result)
    {
        await AssertServingAsync(result);
        await Assert.That(result.Error.Split('\n')).Contains(NoModelsWarning);
        await Assert.That(result.Output).StartsWith(Banner);
        await Assert.That(result.Output).DoesNotContain(Heading);
        await Assert.That(result.Output).DoesNotContain(MainQuestion);
    }

    private static string PosixLine(string url, string primary, string small) =>
        $"export ANTHROPIC_BASE_URL={url} ANTHROPIC_AUTH_TOKEN=dummy ANTHROPIC_MODEL={primary} "
        + $"ANTHROPIC_DEFAULT_SONNET_MODEL={primary} ANTHROPIC_DEFAULT_HAIKU_MODEL={small} "
        + "CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC=1 && claude";

    private static async Task<StartResult> RunAsync(
        string models, string script, CancellationToken ct, CommandShell shell = CommandShell.Bash,
        TargetMode target = TargetMode.Legacy)
    {
        await using HostMockServer? mock = target == TargetMode.M365Only ? null : await HostMockServer.StartAsync(
            accounts: target == TargetMode.Routed ?
            [
                new MockAccount { Name = "other", GitHubToken = "ghu_FAKE_other", CopilotToken = "fake-other", ModelsBody = """{"data":[{"id":"different-account-model"}]}""" },
                new MockAccount { Name = "primary", GitHubToken = "ghu_FAKE_primary", CopilotToken = "fake-primary", ModelsBody = models },
            ] : null);
        if (target == TargetMode.Legacy)
        {
            mock!.Control.SetModelsBody(models);
        }

        string home = HostFixture.NewTempDirectory("ghcp-claude-start");
        try
        {
            if (target == TargetMode.Routed)
            {
                await HostStoreFixture.WriteStoredCredentialAsync(home, "other", "ghu_FAKE_other", gheDomain: null);
                await HostStoreFixture.WriteStoredCredentialAsync(home, "primary", "ghu_FAKE_primary", gheDomain: null);
                await HostStoreFixture.WriteOwnerOnlyConfigAsync(home, """
                    {"accountRouting":{"baseHostname":"base.localhost","defaultAccount":"primary",
                     "hostnames":{"other.localhost":"other","primary.localhost":"primary"}}}
                    """);
            }

            using var input = new StringReader(script);
            using var output = new ClaudeCodeSignalWriter();
            using var error = new StringWriter { NewLine = "\n" };
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            string? bound = null;
            var options = new StartCommandOptions("127.0.0.1", null,
                target == TargetMode.Legacy ? MockCredentials.GitHubToken : null, mock?.Url)
            {
                ClaudeCode = true,
                BindEphemeralPort = url => bound = url,
                ConfigureSocketsHandler = OutboundGuard.Configure,
                Upstream = target == TargetMode.M365Only ? "m365" : null,
                ConfigureServices = target == TargetMode.M365Only ? ConfigureEmptyM365 : null,
            };
            Task<int> run = StartCommand.RunAsync(options, AccountMigrationStartFixture.Environment(home),
                TimeProvider.System, output, error, stop.Token, consoleIn: input,
                commandShellDetectorOverride: new FixedShellDetector(shell));
            HttpStatusCode? health = null;
            try
            {
                if (await Task.WhenAny(output.BannerWritten, run).WaitAsync(ct) == output.BannerWritten)
                {
                    var uri = new Uri(bound ?? throw new InvalidOperationException("No bound URL before the banner."));
                    using var request = new HttpRequestMessage(HttpMethod.Get, new UriBuilder(uri)
                    {
                        Host = "127.0.0.1",
                        Path = "/health",
                    }.Uri);
                    request.Headers.Host = uri.Authority;
                    using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false });
                    using HttpResponseMessage response = await client.SendAsync(request, ct);
                    health = response.StatusCode;
                }
            }
            finally
            {
                stop.Cancel();
                await run.WaitAsync(ct);
            }

            return new StartResult(await run, output.ToString(), error.ToString(), bound, health);
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    private static void ConfigureEmptyM365(IServiceCollection services)
    {
        services.RemoveAll<IM365TokenBroker>();
        services.AddSingleton<IM365TokenBroker>(new UnsupportedM365TokenBroker("winrt", "test broker unavailable"));
        services.AddSingleton<IM365TokenBroker>(new UnsupportedM365TokenBroker("msal", "test broker unavailable"));
        // M365 publishes a static fallback on upstream failure. Replace it at host startup to exercise
        // the no-models path without making M365 itself depend on the Claude Code CLI feature.
        services.AddHostedService<EmptyDefaultCatalog>();
    }

    private sealed class EmptyDefaultCatalog(AccountRuntimeTable table) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            table.DefaultRuntime.Catalog.Publish([]);
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class ClaudeCodeSignalWriter : StringWriter
    {
        private readonly TaskCompletionSource _bannerWritten = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ClaudeCodeSignalWriter() => NewLine = "\n";

        public Task BannerWritten => _bannerWritten.Task;

        public override void Write(string? value)
        {
            base.Write(value);
            if (value?.StartsWith(Banner, StringComparison.Ordinal) == true)
            {
                _bannerWritten.TrySetResult();
            }
        }
    }

    private sealed class FixedShellDetector(CommandShell shell) : ICommandShellDetector
    {
        public CommandShell Detect() => shell;
    }

    private enum TargetMode { Legacy, Routed, M365Only }

    private sealed record StartResult(int ExitCode, string Output, string Error, string? BoundUrl, HttpStatusCode? Health);
}
