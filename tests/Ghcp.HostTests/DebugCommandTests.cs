using System.Runtime.InteropServices;
using System.Text.Json;
using Ghcp.Hosting;
using Ghcp.Kernel.GhcpVersion;
using Ghcp.Platform;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.HostTests;

public sealed class DebugCommandTests
{
    private const string FakeToken = "ghu_FAKE_debug_test_0001";
    private const string FakeCiphertext = "debug-test-ciphertext";
    private static readonly bool IsWindowsHost = Path.DirectorySeparatorChar == '\\';

    [Test, Timeout(10_000)]
    public async Task JsonOutputMatchesContractShapeAndOrder(CancellationToken ct)
    {
        using var home = new DebugHome();
        await HostStoreFixture.WriteOwnerOnlyConfigAsync(home.Path, """{"gheDomain":"corp.ghe.com"}""");
        await File.WriteAllTextAsync(home.CredentialsPath, "{malformed", ct);
        var run = await home.InvokeAsync("--json");
        await Assert.That(run.Exit).IsEqualTo(0);
        await Assert.That(run.Output).StartsWith("{\n  \"version\": ");
        await Assert.That(run.Output).EndsWith("\n}\n");
        await Assert.That(run.Output).DoesNotContain("\r");
        using JsonDocument document = JsonDocument.Parse(run.Output);
        JsonElement root = document.RootElement;
        await AssertKeysAsync(root, "version", "runtime", "paths", "configExists", "credentialError",
            "credentialMigrationPending", "tokenExists", "gheDomain", "m365");
        await Assert.That(root.GetProperty("version").GetString()).IsEqualTo(GhcpVersion.Informational);
        await Assert.That(root.GetProperty("configExists").GetBoolean()).IsTrue();
        await Assert.That(root.GetProperty("credentialError").GetString()).Contains("not valid JSON");
        await Assert.That(root.GetProperty("credentialMigrationPending").GetBoolean()).IsFalse();
        await Assert.That(root.GetProperty("tokenExists").GetBoolean()).IsFalse();
        await Assert.That(root.GetProperty("gheDomain").GetString()).IsEqualTo("corp.ghe.com");

        JsonElement runtime = root.GetProperty("runtime");
        await AssertKeysAsync(runtime, "name", "version", "rid");
        await Assert.That(runtime.GetProperty("name").GetString()).IsEqualTo("ghcp");
        await Assert.That(runtime.GetProperty("version").GetString()).IsEqualTo(GhcpVersion.Informational);
        await Assert.That(runtime.GetProperty("rid").GetString()).IsEqualTo(RuntimeIdentity.CurrentRid);

        JsonElement paths = root.GetProperty("paths");
        await AssertKeysAsync(paths, "APP_DIR", "CONFIG_PATH", "CREDENTIALS_PATH");
        foreach (JsonProperty path in paths.EnumerateObject())
        {
            await Assert.That(path.Value.ValueKind).IsEqualTo(JsonValueKind.String);
        }

        JsonElement m365 = root.GetProperty("m365");
        await AssertKeysAsync(m365, "configuredOrder", "lastServingBackend", "backends");
        foreach (JsonElement backend in m365.GetProperty("backends").EnumerateArray())
        {
            await AssertKeysAsync(backend, "name", "availability", "pinnedVersion", "install", "cause");
            await AssertKeysAsync(backend.GetProperty("install"), "kind", "path", "version", "verified", "cause");
        }
    }

    [Test, Timeout(10_000)]
    public async Task PlainOutputMatchesExactContractLines(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var home = new DebugHome();
        var time = new FakeTimeProvider();
        var winrt = new FakeM365Broker("winrt", time);
        var msal = new FakeM365Broker("msal", time)
        {
            Availability = new(M365AvailabilityKind.Unavailable, "runtime unavailable"),
            InstallStateOverride = new(M365InstallKind.Installed, Verified: false, Cause: "hash mismatch"),
        };

        var run = await home.InvokeAsync([], Brokers(msal, winrt));
        await Assert.That(run.Exit).IsEqualTo(0);
        await Assert.That(run.Error).IsEqualTo(string.Empty);
        await Assert.That(run.Output).IsEqualTo(string.Join("\n",
        [
            "ghcp debug", "", $"Version: {GhcpVersion.Informational}",
            $"Runtime: ghcp {GhcpVersion.Informational} ({RuntimeIdentity.CurrentRid})", "",
            "Paths:", $"- APP_DIR: {home.Path}", $"- CONFIG_PATH: {home.ConfigPath}",
            $"- CREDENTIALS_PATH: {home.CredentialsPath}", "", "Config exists: No", "Token exists: No",
            "Credential migration pending: No", "Credential error: none", "GHE Domain: none", "", "M365:",
            "- configured order: winrt, msal", "- last serving backend: none",
            "- winrt: availability=ready, pinned=none, install=notApplicable, cause=none",
            "- msal: availability=unavailable, pinned=none, install=installed/verified=false, installCause=hash mismatch, cause=runtime unavailable",
            "",
        ]));
    }

    [Test, Timeout(10_000)]
    public async Task UnknownArgumentIsUsageError(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var home = new DebugHome();
        var run = await home.InvokeAsync("--bogus");
        await Assert.That(run.Exit).IsEqualTo(2);
        await Assert.That(run.Output).IsEqualTo(string.Empty);
        await Assert.That(run.Error).Contains("--bogus");
    }

    [Test, Timeout(10_000)]
    public async Task HelpShowsJsonOption(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var home = new DebugHome();
        var run = await home.InvokeAsync("--help");
        await Assert.That(run.Exit).IsEqualTo(0);
        await Assert.That(run.Output).Contains("--json");
        await Assert.That(run.Error).IsEqualTo(string.Empty);
    }

    [Test, Timeout(10_000)]
    public async Task ConfigExistsRequiresNonWhitespaceRegularFile(CancellationToken ct)
    {
        using var home = new DebugHome();
        await CheckAsync(false, "missing");
        Directory.CreateDirectory(home.ConfigPath);
        await CheckAsync(false, "directory");
        Directory.Delete(home.ConfigPath);
        foreach ((string text, bool expected) in new[] { (string.Empty, false), (" \t\r\n", false), ("{}", true) })
        {
            ct.ThrowIfCancellationRequested();
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(home.Path, text);
            await CheckAsync(expected, $"config with {text.Length} bytes");
        }

        async Task CheckAsync(bool expected, string scenario)
        {
            using JsonDocument document = await home.ReadJsonAsync();
            await Assert.That(document.RootElement.GetProperty("configExists").GetBoolean()).IsEqualTo(expected).Because(scenario);
        }
    }

    [Test, Timeout(10_000)]
    public async Task HardConfigFailureLeavesStdoutEmpty(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var home = new DebugHome();
        await HostStoreFixture.WriteOwnerOnlyConfigAsync(home.Path, """{"accountRouting":42}""");
        var run = await home.InvokeAsync("--json");
        await Assert.That(run.Exit).IsEqualTo(1);
        await Assert.That(run.Output).IsEqualTo(string.Empty);
        await Assert.That(run.Error).StartsWith("ghcp: ");
        await Assert.That(run.Error).Contains("accountRouting");
    }

    [Test, Timeout(10_000)]
    public async Task InvalidOrdinaryConfigWarnsAndContinues(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var home = new DebugHome();
        await HostStoreFixture.WriteOwnerOnlyConfigAsync(home.Path, """{"upstreamQueueConcurrency":0}""");
        var run = await home.InvokeAsync("--json");
        await Assert.That(run.Exit).IsEqualTo(0);
        await Assert.That(run.Error).StartsWith("ghcp: warning: ");
        await Assert.That(run.Error).Contains("upstreamQueueConcurrency");
        using JsonDocument document = JsonDocument.Parse(run.Output);
        await Assert.That(document.RootElement.GetProperty("configExists").GetBoolean()).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task CredentialErrorReportedAndSanitized(CancellationToken ct)
    {
        using var home = new DebugHome();
        using (JsonDocument missing = await home.ReadJsonAsync())
        {
            await Assert.That(missing.RootElement.TryGetProperty("credentialError", out _)).IsFalse();
            await Assert.That(missing.RootElement.GetProperty("tokenExists").GetBoolean()).IsFalse();
        }

        await File.WriteAllTextAsync(home.CredentialsPath, "{\"githubToken\":\"" + FakeToken, ct);
        await Assert.That(await ReadErrorAsync()).Contains("not valid JSON");

        await File.WriteAllTextAsync(home.CredentialsPath, "{\"version\":\"" + new string('x', 500) + "\"}", ct);
        await Assert.That((await ReadErrorAsync()).Length).IsEqualTo(400);

        await File.WriteAllTextAsync(home.CredentialsPath,
            $$"""{"version":1,"activeAccount":"default","accounts":{"default":{"githubToken":"{{FakeCiphertext}}"} } }""", ct);
        await Assert.That(await ReadErrorAsync(services =>
        {
            services.RemoveAll<ICredentialProtector>();
            services.AddSingleton<ICredentialProtector, RejectedCiphertextProtector>();
        })).IsEqualTo("credential could not be decrypted");

        async Task<string> ReadErrorAsync(Action<IServiceCollection>? services = null)
        {
            var run = await home.InvokeAsync(["--json"], services);
            await Assert.That(run.Exit).IsEqualTo(0);
            await Assert.That(run.Output + run.Error).DoesNotContain(FakeToken);
            await Assert.That(run.Output + run.Error).DoesNotContain(FakeCiphertext);
            using JsonDocument document = JsonDocument.Parse(run.Output);
            await Assert.That(document.RootElement.GetProperty("tokenExists").GetBoolean()).IsFalse();
            string error = document.RootElement.GetProperty("credentialError").GetString()!;
            await Assert.That(error.Length).IsGreaterThan(0);
            await Assert.That(error.Length <= 400).IsTrue();
            return error;
        }
    }

    [Test, Timeout(10_000)]
    public async Task TokenExistsReportsStoredCredentialAndNeverToken(CancellationToken ct)
    {
        using var home = new DebugHome();
        await HostStoreFixture.WriteStoredCredentialAsync(home.Path, FakeToken);
        using JsonDocument stored = JsonDocument.Parse(await File.ReadAllTextAsync(home.CredentialsPath, ct));
        string account = stored.RootElement.GetProperty("activeAccount").GetString()!;
        string ciphertext = stored.RootElement.GetProperty("accounts").GetProperty(account).GetProperty("githubToken").GetString()!;
        var json = await home.InvokeAsync("--json");
        await Assert.That(json.Exit).IsEqualTo(0);
        using JsonDocument document = JsonDocument.Parse(json.Output);
        await Assert.That(document.RootElement.GetProperty("tokenExists").GetBoolean()).IsTrue();
        var plain = await home.InvokeAsync();
        await Assert.That(plain.Exit).IsEqualTo(0);
        await Assert.That(plain.Output).Contains("Token exists: Yes\n");
        string diagnostics = json.Output + json.Error + plain.Output + plain.Error;
        await Assert.That(diagnostics).DoesNotContain(FakeToken);
        await Assert.That(diagnostics).DoesNotContain(ciphertext);
    }

    [Test, Timeout(10_000)]
    public async Task JsonOmitsNullCredentialErrorAndGheDomain(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var home = new DebugHome();
        using JsonDocument document = await home.ReadJsonAsync();
        await Assert.That(document.RootElement.TryGetProperty("credentialError", out _)).IsFalse();
        await Assert.That(document.RootElement.TryGetProperty("gheDomain", out _)).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task GheDomainReportsConfiguredValue(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var home = new DebugHome();
        await HostStoreFixture.WriteOwnerOnlyConfigAsync(home.Path, """{"gheDomain":"enterprise.ghe.com"}""");
        using JsonDocument document = await home.ReadJsonAsync();
        await Assert.That(document.RootElement.GetProperty("gheDomain").GetString()).IsEqualTo("enterprise.ghe.com");
    }

    [Test, Timeout(10_000)]
    public async Task M365DefaultBlockReportsPlatformBackendState(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var home = new DebugHome();
        using JsonDocument document = await home.ReadJsonAsync();
        JsonElement m365 = document.RootElement.GetProperty("m365");
        await AssertBackendOrderAsync(m365, ["winrt", "msal"]);
        JsonElement backends = m365.GetProperty("backends");
        await Assert.That(backends[0].GetProperty("pinnedVersion").ValueKind).IsEqualTo(JsonValueKind.Null);
        await Assert.That(backends[1].GetProperty("pinnedVersion").GetString())
            .IsEqualTo(IsWindowsHost ? "0.20.7" : null);
        await Assert.That(backends[0].GetProperty("install").GetProperty("kind").GetString()).IsEqualTo("notApplicable");
        await Assert.That(backends[1].GetProperty("install").GetProperty("kind").GetString())
            .IsEqualTo(IsWindowsHost ? "notInstalled" : "notApplicable");
        foreach (JsonElement backend in backends.EnumerateArray())
        {
            string? availability = backend.GetProperty("availability").GetString();
            string? cause = backend.GetProperty("cause").GetString();
            await Assert.That(availability is "ready" or "installable" or "unavailable").IsTrue();
            await Assert.That(availability == "ready" ? cause is null : !string.IsNullOrWhiteSpace(cause)).IsTrue();
            if (!IsWindowsHost)
            {
                await Assert.That(availability).IsEqualTo("unavailable");
                await Assert.That(cause).IsEqualTo("M365 requires the Windows token broker");
            }
        }
    }

    [Test, Timeout(10_000)]
    public async Task M365BackendsFollowConfiguredOrder(CancellationToken ct)
    {
        using var home = new DebugHome();
        var time = new FakeTimeProvider();
        var winrt = new FakeM365Broker("winrt", time);
        var msal = new FakeM365Broker("msal", time);
        foreach (string[] order in new[] { new[] { "msal", "winrt" }, new[] { "winrt", "msal" } })
        {
            ct.ThrowIfCancellationRequested();
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(home.Path,
                $$"""{"m365":{"authBackends":["{{order[0]}}","{{order[1]}}"]} }""");
            using JsonDocument document = await home.ReadJsonAsync(Brokers(winrt, msal));
            await AssertBackendOrderAsync(document.RootElement.GetProperty("m365"), order);
        }
    }

    [Test, Timeout(10_000)]
    public async Task FreshBackendIsNullAndPathsAreUnderAppDirectory(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var home = new DebugHome();
        using JsonDocument document = await home.ReadJsonAsync();
        JsonElement root = document.RootElement;
        await Assert.That(root.GetProperty("m365").GetProperty("lastServingBackend").ValueKind).IsEqualTo(JsonValueKind.Null);
        JsonElement paths = root.GetProperty("paths");
        await Assert.That(paths.GetProperty("APP_DIR").GetString()).IsEqualTo(home.Path);
        await Assert.That(paths.GetProperty("CONFIG_PATH").GetString()).IsEqualTo(home.ConfigPath);
        await Assert.That(paths.GetProperty("CREDENTIALS_PATH").GetString()).IsEqualTo(home.CredentialsPath);
    }

    private static async Task AssertKeysAsync(JsonElement element, params string[] expected) =>
        await Assert.That(string.Join(',', element.EnumerateObject().Select(static property => property.Name)))
            .IsEqualTo(string.Join(',', expected));

    private static async Task AssertBackendOrderAsync(JsonElement m365, string[] order)
    {
        string configured = string.Join(',', m365.GetProperty("configuredOrder").EnumerateArray().Select(static name => name.GetString()));
        string reported = string.Join(',', m365.GetProperty("backends").EnumerateArray().Select(static backend => backend.GetProperty("name").GetString()));
        string expected = string.Join(',', order);
        await Assert.That(configured).IsEqualTo(expected);
        await Assert.That(reported).IsEqualTo(expected);
    }

    private static Action<IServiceCollection> Brokers(params IM365TokenBroker[] brokers) => services =>
    {
        services.RemoveAll<IM365TokenBroker>();
        foreach (IM365TokenBroker broker in brokers)
        {
            services.AddSingleton(broker);
        }
    };

    private sealed class RejectedCiphertextProtector : ICredentialProtector
    {
        public string Protect(string canonicalBase64, string accountName) => throw new NotSupportedException();

        public string Unprotect(string storedValue, string accountName, string credentialsPath) =>
            throw new CredentialProtectionException($"Could not decrypt {storedValue} for {FakeToken}");
    }

    private sealed class DebugHome : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("ghcp-debug-").FullName;

        public string ConfigPath => System.IO.Path.Combine(Path, "config.json");

        public string CredentialsPath => System.IO.Path.Combine(Path, "credentials.json");

        public Task<(int Exit, string Output, string Error)> InvokeAsync(params string[] args) => InvokeAsync(args, null);

        public async Task<(int Exit, string Output, string Error)> InvokeAsync(
            string[] args, Action<IServiceCollection>? services)
        {
            using var output = new StringWriter { NewLine = "\n" };
            using var error = new StringWriter();
            int exit = await GhcpCli.InvokeAsync(["debug", .. args], output, error,
                AccountMigrationStartFixture.Environment(Path), configureServices: services);
            return (exit, output.ToString(), error.ToString());
        }

        public async Task<JsonDocument> ReadJsonAsync(Action<IServiceCollection>? services = null)
        {
            var run = await InvokeAsync(["--json"], services);
            await Assert.That(run.Exit).IsEqualTo(0).Because(run.Error);
            return JsonDocument.Parse(run.Output);
        }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
