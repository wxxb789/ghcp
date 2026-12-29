using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Ghcp.Features.SelfcheckCommand;
using Ghcp.Hosting;
using Ghcp.Platform;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.HostTests;

public sealed class SelfcheckCommandTests
{
    private const string FirstEncoding = "o200k_base";
    private const string SecondEncoding = "cl100k_base";
    private static readonly string[] RuntimeNames =
    [
        "server-lifecycle-contract", "http-error-response-contract", "protocol-payload-contract",
        "connection-error-classification", "caller-cancellation", "dashboard-bundle-integrity",
        "m365-installed-runtime-contract",
    ];

    [Test, Timeout(10_000)]
    public async Task JsonReportsAllNineRealProbesPassing(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var run = await InvokeAsync("--json");
        await Assert.That(run.Exit).IsEqualTo(0).Because(run.Output + run.Error);
        await Assert.That(run.Error).IsEqualTo(string.Empty);
        await Assert.That(run.Output).StartsWith("{\n  \"ok\": true,");
        await Assert.That(run.Output).EndsWith("\n}\n");
        await Assert.That(run.Output).DoesNotContain("\r");
        using JsonDocument document = JsonDocument.Parse(run.Output);
        JsonElement root = document.RootElement;
        await AssertKeysAsync(root, "ok", "probes", "runtimeProbes", "failedCount");
        await Assert.That(root.GetProperty("ok").GetBoolean()).IsTrue();
        await Assert.That(root.GetProperty("failedCount").GetInt32()).IsEqualTo(0);

        JsonElement probes = root.GetProperty("probes");
        await Assert.That(probes.GetArrayLength()).IsEqualTo(2);
        await Assert.That(probes[0].GetProperty("encoding").GetString()).IsEqualTo(FirstEncoding);
        await Assert.That(probes[1].GetProperty("encoding").GetString()).IsEqualTo(SecondEncoding);
        foreach (JsonElement probe in probes.EnumerateArray())
        {
            await AssertKeysAsync(probe, "encoding", "ok", "tokenCount");
            await Assert.That(probe.GetProperty("ok").GetBoolean()).IsTrue();
            await Assert.That(probe.GetProperty("tokenCount").GetInt64()).IsGreaterThan(0L);
        }

        JsonElement runtime = root.GetProperty("runtimeProbes");
        await Assert.That(runtime.GetArrayLength()).IsEqualTo(RuntimeNames.Length);
        for (int index = 0; index < RuntimeNames.Length; index++)
        {
            await AssertKeysAsync(runtime[index], "name", "ok");
            await Assert.That(runtime[index].GetProperty("name").GetString()).IsEqualTo(RuntimeNames[index]);
            await Assert.That(runtime[index].GetProperty("ok").GetBoolean()).IsTrue();
        }
    }

    [Test, Timeout(10_000)]
    public async Task RuntimeProbeFailureMakesExitOneAndFailedCount(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var run = await InvokeAsync(["--json"], services =>
        {
            services.RemoveAll<IM365TokenBroker>();
            var time = new FakeTimeProvider();
            services.AddSingleton<IM365TokenBroker>(new FakeM365Broker("winrt", time));
            services.AddSingleton<IM365TokenBroker>(UnverifiedBroker(time));
        });
        await Assert.That(run.Exit).IsEqualTo(1);
        await Assert.That(run.Error).IsEqualTo(string.Empty);
        using JsonDocument document = JsonDocument.Parse(run.Output);
        JsonElement root = document.RootElement;
        await Assert.That(root.GetProperty("ok").GetBoolean()).IsFalse();
        await Assert.That(root.GetProperty("failedCount").GetInt32()).IsEqualTo(1);
        JsonElement runtime = root.GetProperty("runtimeProbes")[RuntimeNames.Length - 1];
        await Assert.That(runtime.GetProperty("name").GetString()).IsEqualTo("m365-installed-runtime-contract");
        await Assert.That(runtime.GetProperty("error").GetString()).IsEqualTo("msal: hash mismatch");
    }

    [Test, Timeout(10_000)]
    public async Task JsonShapeMatchesReferenceWithFailures(CancellationToken ct)
    {
        string output = await RunPlanAsync(new SelfcheckProbePlan
        {
            TokenProbe = encoding => encoding == FirstEncoding
                ? new(encoding, false, Error: "rank data unreadable")
                : PassingToken(encoding),
            RuntimeProbes = [Runtime("ready-runtime"), Runtime("broken-runtime", "runtime unavailable")],
        }, json: true, ct);
        const string expected = """
            {
              "ok": false,
              "probes": [
                {
                  "encoding": "o200k_base",
                  "ok": false,
                  "error": "rank data unreadable"
                },
                {
                  "encoding": "cl100k_base",
                  "ok": true,
                  "tokenCount": 12
                }
              ],
              "runtimeProbes": [
                {
                  "name": "ready-runtime",
                  "ok": true
                },
                {
                  "name": "broken-runtime",
                  "ok": false,
                  "error": "runtime unavailable"
                }
              ],
              "failedCount": 2
            }
            """;
        await Assert.That(output).IsEqualTo(expected.ReplaceLineEndings("\n") + "\n");
    }

    [Test, Timeout(10_000)]
    public async Task PlainOutputPrintsPassAndBothProbeSections(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var run = await InvokeAsync();
        await Assert.That(run.Exit).IsEqualTo(0).Because(run.Output + run.Error);
        await Assert.That(run.Error).IsEqualTo(string.Empty);
        string[] lines = run.Output.Split('\n');
        await Assert.That(lines[0]).IsEqualTo("ghcp selfcheck — tokenizer dynamic-chunk load");
        await AssertTokenLineAsync(lines[1], FirstEncoding);
        await AssertTokenLineAsync(lines[2], SecondEncoding);
        string expectedTail = string.Join('\n', RuntimeNames.Select(static name => "  [ok ] " + name))
            + "\n\nPASS — 9/9 probes passed\n";
        await Assert.That(string.Join('\n', lines[3..])).IsEqualTo("\nghcp runtime probes\n" + expectedTail);
    }

    [Test, Timeout(10_000)]
    public async Task PlainFailureReportsBoundedErrorAndFailedTotals(CancellationToken ct)
    {
        string longError = new('x', 400);
        string suffix = "not-for-diagnostics";
        string output = await RunPlanAsync(new SelfcheckProbePlan
        {
            TokenProbe = PassingToken,
            RuntimeProbes = [Runtime("broken-runtime", longError + suffix)],
        }, json: false, ct);
        await Assert.That(output).Contains("  [FAIL] broken-runtime error=" + longError + "\n");
        await Assert.That(output).DoesNotContain(suffix);
        await Assert.That(output).EndsWith("\nFAIL — 2/3 probes passed\n");
    }

    [Test, Timeout(10_000)]
    public async Task HelpShowsJsonOptionAndUnknownArgumentIsUsageError(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var help = await InvokeAsync("--help");
        await Assert.That(help.Exit).IsEqualTo(0);
        await Assert.That(help.Output).Contains("--json");
        await Assert.That(help.Error).IsEqualTo(string.Empty);

        var unknown = await InvokeAsync("--bogus");
        await Assert.That(unknown.Exit).IsEqualTo(2);
        await Assert.That(unknown.Output).IsEqualTo(string.Empty);
        await Assert.That(unknown.Error).Contains("--bogus");
    }

    [Test, Timeout(10_000)]
    public async Task DashboardBundleProbePassesOnBuildWithoutManifest(CancellationToken ct)
    {
        var probe = await SelfcheckProbes.DashboardBundleAsync(ct);
        await Assert.That(probe.Ok).IsTrue().Because(probe.Error ?? "dashboard manifest is optional");
        await Assert.That(probe.Error).IsNull();
    }

    [Test, Timeout(10_000)]
    public async Task ServerLifecycleProbeLeavesNoListener(CancellationToken ct)
    {
        Uri? address = null;
        var probe = await SelfcheckProbes.ServerLifecycleAsync(bound => address = bound, ct);
        await Assert.That(probe.Ok).IsTrue().Because(probe.Error ?? "loopback request failed");
        await Assert.That(address).IsNotNull();
        await Assert.That(address!.Host).IsEqualTo("127.0.0.1");
        using var socket = new TcpClient();
        SocketError? error = null;
        try
        {
            await socket.ConnectAsync(IPAddress.Loopback, address.Port, ct);
        }
        catch (SocketException exception)
        {
            error = exception.SocketErrorCode;
        }

        await Assert.That(error).IsEqualTo(SocketError.ConnectionRefused);
    }

    [Test, Timeout(10_000)]
    public async Task ZeroTokenProbeMakesSelfcheckFail(CancellationToken ct)
    {
        string output = await RunPlanAsync(new SelfcheckProbePlan
        {
            TokenProbe = encoding => SelfcheckProbes.TokenProbeResult(encoding, encoding == FirstEncoding ? 0 : 12),
            RuntimeProbes = [],
        }, json: true, ct);
        using JsonDocument document = JsonDocument.Parse(output);
        JsonElement root = document.RootElement;
        await Assert.That(root.GetProperty("ok").GetBoolean()).IsFalse();
        await Assert.That(root.GetProperty("failedCount").GetInt32()).IsEqualTo(1);
        JsonElement probe = root.GetProperty("probes")[0];
        await Assert.That(probe.GetProperty("ok").GetBoolean()).IsFalse();
        await Assert.That(probe.TryGetProperty("tokenCount", out _)).IsFalse();
        await Assert.That(probe.GetProperty("error").GetString()).Contains("zero tokens");
    }

    [Test, Timeout(10_000)]
    public async Task M365InstalledButUnverifiedFailsTheProbe(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        FakeM365Broker msal = UnverifiedBroker(time);
        using ServiceProvider provider = new ServiceCollection().AddSingleton<TimeProvider>(time)
            .AddSingleton<IM365TokenBroker>(new FakeM365Broker("winrt", time))
            .AddSingleton<IM365TokenBroker>(msal)
            .BuildServiceProvider();
        var probe = await SelfcheckProbes.M365InstalledRuntimeAsync(provider, ct);
        await Assert.That(probe.Name).IsEqualTo("m365-installed-runtime-contract");
        await Assert.That(probe.Ok).IsFalse();
        await Assert.That(probe.Error).IsEqualTo("msal: hash mismatch");
        await Assert.That(msal.InstallCalls).IsEqualTo(0);
        await Assert.That(msal.SilentCalls).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task ProbesRunInListedOrderEvenAfterFailure(CancellationToken ct)
    {
        var order = new List<string>();
        var handler = new SelfcheckCommandHandler(new SelfcheckProbePlan
        {
            TokenProbe = encoding =>
            {
                order.Add(encoding);
                return PassingToken(encoding);
            },
            RuntimeProbes = RuntimeNames.Select(name => new SelfcheckProbe(name, _ =>
            {
                order.Add(name);
                var probe = name == RuntimeNames[0]
                    ? new SelfcheckResult.RuntimeProbe(name, false, "server did not bind")
                    : new SelfcheckResult.RuntimeProbe(name, true);
                return ValueTask.FromResult(probe);
            })).ToArray(),
        });

        var result = await handler.RunAsync(ct);
        await Assert.That(result.FailedCount).IsEqualTo(1);
        string[] expected = [FirstEncoding, SecondEncoding, .. RuntimeNames];
        await Assert.That(string.Join(',', order)).IsEqualTo(string.Join(',', expected));
    }

    private static SelfcheckResult.TokenProbe PassingToken(string encoding) => new(encoding, true, 12);

    private static SelfcheckProbe Runtime(string name, string? error = null) =>
        new(name, _ => ValueTask.FromResult(new SelfcheckResult.RuntimeProbe(name, error is null, error)));

    private static FakeM365Broker UnverifiedBroker(TimeProvider time) => new("msal", time)
    {
        InstallStateOverride = new(M365InstallKind.Installed, Verified: false, Cause: "hash mismatch"),
    };

    private static async Task<string> RunPlanAsync(SelfcheckProbePlan plan, bool json, CancellationToken ct)
    {
        SelfcheckResult result = await new SelfcheckCommandHandler(plan).RunAsync(ct);
        using var output = new StringWriter { NewLine = "\n" };
        SelfcheckCommandWriter.Write(result, json, output);
        return output.ToString();
    }

    private static Task<(int Exit, string Output, string Error)> InvokeAsync(params string[] args) => InvokeAsync(args, null);

    private static async Task<(int Exit, string Output, string Error)> InvokeAsync(
        string[] args, Action<IServiceCollection>? services)
    {
        string home = Directory.CreateTempSubdirectory("ghcp-selfcheck-").FullName;
        try
        {
            using var output = new StringWriter { NewLine = "\n" };
            using var error = new StringWriter();
            int exit = await GhcpCli.InvokeAsync(["selfcheck", .. args], output, error,
                AccountMigrationStartFixture.Environment(home), configureServices: services);
            return (exit, output.ToString(), error.ToString());
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    private static async Task AssertKeysAsync(JsonElement element, params string[] expected) =>
        await Assert.That(string.Join(',', element.EnumerateObject().Select(static property => property.Name)))
            .IsEqualTo(string.Join(',', expected));

    private static async Task AssertTokenLineAsync(string line, string encoding)
    {
        string prefix = $"  [ok ] {encoding} tokens=";
        await Assert.That(line).StartsWith(prefix);
        bool positive = long.TryParse(line.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out long count) && count > 0;
        await Assert.That(positive).IsTrue().Because(line);
    }
}
