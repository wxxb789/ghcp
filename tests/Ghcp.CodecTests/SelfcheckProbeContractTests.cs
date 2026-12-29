using System.Net.Sockets;
using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Features.SelfcheckCommand;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Features.UpstreamRecovery;
using Ghcp.Platform;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.CodecTests;

public sealed class SelfcheckProbeContractTests
{
    private const string IndexResource = "dashboard/index.html";
    private const string M365Probe = "m365-installed-runtime-contract";
    private const string ServerProbe = "server-lifecycle-contract";
    private const string TokenError = "tokenizer failed";
    private const string M365Error = "msal: verification failed";

    [Test, Timeout(10_000)]
    public async Task TokenProbeZeroTokensFails(CancellationToken ct)
    {
        SelfcheckResult.TokenProbe zero = SelfcheckProbes.TokenProbeResult("o200k_base", 0);
        await Assert.That(zero).IsEqualTo(new SelfcheckResult.TokenProbe("o200k_base", false,
            Error: "tokenizer returned zero tokens for non-empty probe text"));
        await Assert.That(SelfcheckProbes.TokenProbeResult("o200k_base", 3))
            .IsEqualTo(new SelfcheckResult.TokenProbe("o200k_base", true, 3));

        foreach (string encoding in SelfcheckProbes.ProbedEncodings)
        {
            ct.ThrowIfCancellationRequested();
            SelfcheckResult.TokenProbe real = SelfcheckProbes.Token(encoding);
            await Assert.That(real.Ok).IsTrue().Because(real.Error ?? encoding);
            await Assert.That(real.TokenCount.GetValueOrDefault()).IsGreaterThan(0L).Because(encoding);
            await Assert.That(real.Error).IsNull();
        }
    }

    [Test, Timeout(10_000)]
    public async Task DefaultPlanListsTheSevenRuntimeProbesInContractOrder(CancellationToken ct)
    {
        using ServiceProvider services = BrokerServices(M365BackendInstallState.NotApplicable);
        using JsonDocument fixture = JsonDocument.Parse(await ReadFixtureAsync("probe-results-oracle.json", ct));
        SelfcheckProbePlan plan = SelfcheckProbePlan.Default(services);

        string[] expectedRuntime = Strings(fixture.RootElement.GetProperty("runtimeNames"));
        string[] expectedEncodings = Strings(fixture.RootElement.GetProperty("encodings"));
        await Assert.That(plan.RuntimeProbes.Count).IsEqualTo(7);
        await Assert.That(plan.RuntimeProbes.Select(static probe => probe.Name).SequenceEqual(expectedRuntime)).IsTrue();
        await Assert.That(SelfcheckProbes.ProbedEncodings.SequenceEqual(expectedEncodings)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task AggregatesTokenAndRuntimeFailuresWithoutSkippingLaterProbes(CancellationToken ct)
    {
        var calls = new List<string>();
        foreach (bool shouldFail in new[] { true, false })
        {
            calls.Clear();
            var handler = new SelfcheckCommandHandler(new SelfcheckProbePlan
            {
                TokenProbe = encoding =>
                {
                    calls.Add(encoding);
                    return shouldFail && encoding == "cl100k_base"
                        ? new SelfcheckResult.TokenProbe(encoding, false, Error: TokenError)
                        : new SelfcheckResult.TokenProbe(encoding, true, 12);
                },
                RuntimeProbes = [Runtime(M365Probe, shouldFail ? M365Error : null), Runtime(ServerProbe, null)],
            });

            SelfcheckResult result = await handler.RunAsync(ct);
            await Assert.That(result.FailedCount).IsEqualTo(shouldFail ? 2 : 0);
            await Assert.That(result.Ok).IsEqualTo(!shouldFail);
            await Assert.That(calls.SequenceEqual(new[] { "o200k_base", "cl100k_base", M365Probe, ServerProbe })).IsTrue();
            await Assert.That(result.RuntimeProbes[^1]).IsEqualTo(new SelfcheckResult.RuntimeProbe(ServerProbe, true));
        }

        SelfcheckProbe Runtime(string name, string? error) => new(name, _ =>
        {
            calls.Add(name);
            return ValueTask.FromResult(new SelfcheckResult.RuntimeProbe(name, error is null, error));
        });
    }

    [Test, Timeout(10_000)]
    public async Task JsonShapeOmitsAbsentFieldsAndIncludesFailureErrors(CancellationToken ct)
    {
        using JsonDocument fixture = JsonDocument.Parse(await ReadFixtureAsync("probe-results-oracle.json", ct));
        var result = new SelfcheckResult(false,
            [new("o200k_base", true, 12), new("cl100k_base", false, Error: TokenError)],
            [new(ServerProbe, true), new(M365Probe, false, M365Error)], 2);
        using var output = new StringWriter { NewLine = "\r\n" };

        SelfcheckCommandWriter.Write(result, json: true, output);

        string text = output.ToString();
        using JsonDocument actual = JsonDocument.Parse(text);
        await Assert.That(JsonElement.DeepEquals(actual.RootElement, fixture.RootElement.GetProperty("failureSample"))).IsTrue();
        await Assert.That(text.StartsWith("{\n  \"ok\": false,\n", StringComparison.Ordinal)).IsTrue();
        await Assert.That(text.EndsWith("\n}\n", StringComparison.Ordinal) && !text.Contains('\r')).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task TokenAndRuntimeErrorsAreBoundedAndKeepTheirDiagnosticPrefix(CancellationToken ct)
    {
        string tokenError = "tokenizer: " + new string('x', 800);
        string runtimeError = "runtime: " + new string('y', 800);
        var handler = new SelfcheckCommandHandler(new SelfcheckProbePlan
        {
            TokenProbe = _ => throw new InvalidOperationException(tokenError),
            RuntimeProbes = [new(ServerProbe, _ => ValueTask.FromResult(new SelfcheckResult.RuntimeProbe(ServerProbe, false, runtimeError)))],
        });

        SelfcheckResult result = await handler.RunAsync(ct);
        await Assert.That(result.FailedCount).IsEqualTo(3);
        await Assert.That(result.Probes[0].Error).IsEqualTo(tokenError[..400]);
        await Assert.That(result.RuntimeProbes[0].Error).IsEqualTo(runtimeError[..400]);
    }

    [Test, Timeout(10_000)]
    public async Task DashboardProbeAcceptsPackagedOrAbsentBundleAndRejectsIncompleteManifests(CancellationToken ct)
    {
        SelfcheckResult.RuntimeProbe packaged = await SelfcheckProbes.DashboardBundleAsync(ct);
        await Assert.That(packaged.Ok).IsTrue().Because(packaged.Error ?? "absence of an embedded manifest is allowed");

        await Assert.That(await VerifyDashboardAsync("valid", ct)).IsEqualTo((true, (string?)null));
        foreach ((string fixture, string error) in new[]
        {
            ("unlisted-file", "embedded dashboard resource is not listed: dashboard/index.html"),
            ("missing-file", "dashboard manifest lists a missing resource: dashboard/missing.html"),
            ("malformed", "dashboard/manifest.json file entry is malformed"),
        })
        {
            await Assert.That(await VerifyDashboardAsync(fixture, ct)).IsEqualTo((false, (string?)error)).Because(fixture);
        }
    }

    [Test, Timeout(10_000)]
    public async Task DashboardManifestHashMismatchFails(CancellationToken ct)
    {
        (bool ok, string? error) = await VerifyDashboardAsync("hash-mismatch", ct);

        await Assert.That(ok).IsFalse();
        await Assert.That(error).IsEqualTo("dashboard manifest hash mismatch: dashboard/index.html");
    }

    [Test, Timeout(10_000)]
    public async Task DashboardProbeAcceptsWindowsResourceSeparators(CancellationToken ct)
    {
        (bool ok, string? error) = SelfcheckProbes.VerifyDashboardBundle(
            await ReadFixtureAsync("manifest-valid.json", ct),
            new Dictionary<string, byte[]> { ["dashboard\\index.html"] = "dashboard"u8.ToArray() });

        await Assert.That(ok).IsTrue().Because(error ?? "a Windows build embeds dashboard\\index.html");
    }

    [Test, Timeout(10_000)]
    public async Task M365ProbePassesWhenRuntimeIsInapplicableNotInstalledOrVerified(CancellationToken ct)
    {
        foreach (M365BackendInstallState state in new M365BackendInstallState[]
        {
            M365BackendInstallState.NotApplicable,
            new(M365InstallKind.NotInstalled),
            new(M365InstallKind.Installed, Verified: true),
        })
        {
            using ServiceProvider services = BrokerServices(state);
            SelfcheckResult.RuntimeProbe result = await SelfcheckProbes.M365InstalledRuntimeAsync(services, ct);
            await Assert.That(result).IsEqualTo(new SelfcheckResult.RuntimeProbe(M365Probe, true)).Because(state.ToString());
        }
    }

    [Test, Timeout(10_000)]
    public async Task M365VerifiedFalseFailsProbe(CancellationToken ct)
    {
        foreach ((M365BackendInstallState state, string error) in new (M365BackendInstallState, string)[]
        {
            (new(M365InstallKind.Installed, Verified: false, Cause: "SHA-256 mismatch"), "msal: SHA-256 mismatch"),
            (new(M365InstallKind.Installed), "msal: installed runtime is not verified"),
            (new(M365InstallKind.Failed, Cause: "verification failed"), M365Error),
        })
        {
            using ServiceProvider services = BrokerServices(state);
            SelfcheckResult.RuntimeProbe result = await SelfcheckProbes.M365InstalledRuntimeAsync(services, ct);
            await Assert.That(result).IsEqualTo(new SelfcheckResult.RuntimeProbe(M365Probe, false, error)).Because(state.ToString());
        }
    }

    [Test, Timeout(10_000)]
    public async Task ClassifiesConnectionEstablishmentButDisqualifiesTimeouts(CancellationToken ct)
    {
        var dns = new SocketException((int)SocketError.HostNotFound);
        var refused = new SocketException((int)SocketError.ConnectionRefused);
        foreach ((Exception error, string? expected) in new (Exception, string?)[]
        {
            (dns, "dns"),
            (refused, "connection-refused"),
            (new SocketException((int)SocketError.TimedOut), null),
            (new TimeoutException(), null),
            (new AggregateException(new InvalidOperationException(), new InvalidOperationException("wrapped", refused), dns), "connection-refused"),
            (new AggregateException(refused, new TimeoutException()), null),
        })
        {
            await Assert.That(ConnectionEstablishmentClassifier.Classify(error)).IsEqualTo(expected).Because(error.Message);
        }

        await Assert.That(await SelfcheckProbes.ConnectionClassificationAsync(ct))
            .IsEqualTo(new SelfcheckResult.RuntimeProbe("connection-error-classification", true));
    }

    [Test, Timeout(10_000)]
    public async Task CallerCancellationIsObservedBeforeTheDeadline(CancellationToken ct)
    {
        using var caller = new CancellationTokenSource();
        caller.Cancel();
        using var timeout = new UpstreamTimeoutPolicy(new FakeTimeProvider(), TimeSpan.FromSeconds(30), caller.Token);

        await Assert.That(timeout.Token.IsCancellationRequested).IsTrue();
        OperationCanceledException? error = await Assert.ThrowsAsync<OperationCanceledException>(() =>
        {
            timeout.Token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        });
        await Assert.That(error!.CancellationToken).IsEqualTo(caller.Token);
        await Assert.That(await SelfcheckProbes.CallerCancellationAsync(ct))
            .IsEqualTo(new SelfcheckResult.RuntimeProbe("caller-cancellation", true));
    }

    [Test, Timeout(10_000)]
    public async Task ProtocolProbeCoversValidAndMalformedChatResponsesAndMessages(CancellationToken ct)
    {
        const string json = "application/json";
        byte[] malformed = """{"model":"""u8.ToArray();
        byte[] chat = """{"model":"gpt-4o","messages":[{"role":"user","content":"hi"}]}"""u8.ToArray();
        byte[] responses = """{"model":"gpt-4.1","input":"hi"}"""u8.ToArray();
        byte[] messages = """{"model":"claude-sonnet-4","max_tokens":16,"messages":[{"role":"user","content":"hi"}]}"""u8.ToArray();

        await Assert.That(OpenAiChatRequestValidator.Validate(chat, json).Error).IsNull();
        await Assert.That(OpenAiChatRequestValidator.Validate(malformed, json).Error).IsNotNull();
        await Assert.That(OpenAiResponsesRequestValidator.Validate(responses, json, false, false).Error).IsNull();
        await Assert.That(OpenAiResponsesRequestValidator.Validate(malformed, json, false, false).Error).IsNotNull();
        await Assert.That(AnthropicMessagesRequestValidator.Validate(messages, json, acceptToolReference: false).Error).IsNull();
        await Assert.That(AnthropicMessagesRequestValidator.Validate(malformed, json, acceptToolReference: false).Error).IsNotNull();
        await Assert.That(await SelfcheckProbes.ProtocolPayloadAsync(ct))
            .IsEqualTo(new SelfcheckResult.RuntimeProbe("protocol-payload-contract", true));
    }

    private static async Task<(bool Ok, string? Error)> VerifyDashboardAsync(string fixture, CancellationToken ct) =>
        SelfcheckProbes.VerifyDashboardBundle(await ReadFixtureAsync($"manifest-{fixture}.json", ct),
            new Dictionary<string, byte[]> { [IndexResource] = "dashboard"u8.ToArray() });

    private static Task<string> ReadFixtureAsync(string name, CancellationToken ct) =>
        File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "SelfcheckCommand", name), ct);

    private static string[] Strings(JsonElement array) => [.. array.EnumerateArray().Select(static item => item.GetString()!)];

    private static ServiceProvider BrokerServices(M365BackendInstallState msalState) => new ServiceCollection()
        .AddSingleton<TimeProvider>(new FakeTimeProvider())
        .AddSingleton<IM365TokenBroker>(new FakeBroker("winrt", M365BackendInstallState.NotApplicable))
        .AddSingleton<IM365TokenBroker>(new FakeBroker("msal", msalState))
        .BuildServiceProvider();

    private sealed class FakeBroker(string name, M365BackendInstallState state) : IM365TokenBroker
    {
        public string Name { get; } = name;
        public M365BackendInstallState GetInstallState() => state;
        public ValueTask<M365BackendAvailability> GetAvailabilityAsync(CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<M365BrokerResult<IReadOnlyList<M365BrokerAccount>>> ListAccountsAsync(CancellationToken ct) =>
            throw new NotSupportedException();
        public ValueTask<M365BrokerResult<M365BrokerToken>> AcquireSilentAsync(string homeAccountId, CancellationToken ct) =>
            throw new NotSupportedException();
        public ValueTask<M365BrokerResult<M365BrokerToken>> SignInAsync(M365BrokerAccount? account, string? loginHint, CancellationToken ct) =>
            throw new NotSupportedException();
        public ValueTask<M365BrokerResult<M365BackendInstallState>> InstallAsync(Action<string>? notice, CancellationToken ct) =>
            throw new NotSupportedException();
        public ValueTask<M365BrokerResult<M365BackendInstallState>> InstallInBackgroundAsync(Action<string>? notice, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
