using System.Net;
using System.Text.Json;
using Ghcp.Features.AuthCommand;
using Ghcp.HostTests.Platform;
using Ghcp.MockUpstream;

namespace Ghcp.HostTests;

public sealed class UpstreamTrustTlsTests
{
    private static TrustStoreSnapshot? _snapshot;

    [Before(Class)]
    public static void SnapshotStores() => _snapshot = TrustStoreSnapshot.Capture();

    [After(Class)]
    public static void VerifyStores() => _snapshot!.Verify();

    [Test]
    [Arguments("environment", true)]
    [Arguments("none", false)]
    [Arguments("unrelated", false)]
    [Arguments("wrongName", false)]
    [Arguments("nodeOnly", false)]
    [Arguments("file", true)]
    [Arguments("environmentWins", false)]
    [Arguments("connect", true)]
    [Arguments("socks", true)]
    [Timeout(10_000)]
    public async Task StartEnforcesTlsTrustAndSourcePrecedence(string input, bool accepted, CancellationToken ct)
    {
        await using var fixture = new UpstreamTransportFixture();
        await fixture.StartMockAsync(ct, tls: true, wrongName: input == "wrongName");
        await using MockConnectProxy? proxy = input is "connect" or "socks"
            ? MockConnectProxy.Start(0, fixture.ProxyLog) : null;
        var variables = new Dictionary<string, string>();
        if (input is "file" or "environmentWins")
        {
            string path = JsonEncodedText.Encode(fixture.RootA).ToString();
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(fixture.Home, $$"""{"extraCaCertsPath":"{{path}}"}""");
        }

        if (input is "environment" or "wrongName" or "connect" or "socks")
        {
            variables["GHCP_EXTRA_CA_CERTS"] = fixture.RootA;
        }
        else if (input is "unrelated" or "environmentWins")
        {
            variables["GHCP_EXTRA_CA_CERTS"] = fixture.RootB;
        }
        else if (input == "nodeOnly")
        {
            variables["NODE_EXTRA_CA_CERTS"] = fixture.RootA;
        }

        if (proxy is not null)
        {
            variables["GHCP_USE_ENV_PROXY"] = "1";
            string uri = "127.0.0.1:" + proxy.Port;
            if (input == "connect")
            {
                variables["HTTPS_PROXY"] = "http://" + uri;
            }
            else
            {
                variables["ALL_PROXY"] = "socks5://" + uri;
            }
        }

        var result = await fixture.RunStartAsync(variables, ct);
        await Assert.That(result.Exit).IsEqualTo(accepted ? 0 : 1);
        await Assert.That(result.Status).IsEqualTo(accepted ? HttpStatusCode.OK : (HttpStatusCode?)null);
        if (accepted)
        {
            byte[] expected = await File.ReadAllBytesAsync(UpstreamTransportFixture.ScenarioFile("response.json"), ct);
            await Assert.That(result.Body.SequenceEqual(expected)).IsTrue();
        }
        else
        {
            await Assert.That(result.Error.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Last()).IsEqualTo("ghcp: token exchange failed: GitHub API TLS validation failed");
        }

        if (proxy is not null)
        {
            var expected = (input == "connect" ? "CONNECT" : "SOCKS5", new Uri(fixture.MockUrl).Authority);
            await Assert.That(proxy.Entries.Select(entry => (entry.Method, entry.Authority)).Distinct().ToArray()
                .SequenceEqual(new[] { expected })).IsTrue();
        }

        foreach (string path in new[] { MockEndpointMap.TokenPath, MockEndpointMap.ModelsPath, MockEndpointMap.ChatPath })
        {
            await Assert.That(fixture.Control.GetPathCount(path)).IsEqualTo(accepted ? 1 : 0);
        }

        string console = result.Output + result.Error;
        await Assert.That(console.Contains("-----BEGIN", StringComparison.Ordinal)
            || console.Contains(MockCredentials.GitHubToken, StringComparison.Ordinal)
            || console.Contains("is not applied yet", StringComparison.Ordinal)).IsFalse();
        if (accepted)
        {
            string source = input == "file" ? "config.json" : "environment";
            string[] trustLines = result.Error.Split('\n', StringSplitOptions.TrimEntries)
                .Where(line => line.Contains("extraCaCertsPath=", StringComparison.Ordinal)).ToArray();
            await Assert.That(trustLines.SequenceEqual(
                new[] { $"ghcp: debug: extraCaCertsPath={fixture.RootA} ({source})" })).IsTrue();
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    [Timeout(10_000)]
    public async Task AuthUsesTheSameTlsTrust(bool trusted, CancellationToken ct)
    {
        await using var fixture = new UpstreamTransportFixture();
        await fixture.StartMockAsync(ct, tls: true);
        var variables = new Dictionary<string, string>();
        if (trusted)
        {
            variables["GHCP_EXTRA_CA_CERTS"] = fixture.RootA;
        }

        using var output = new StringWriter();
        using var error = new StringWriter();
        int exit = await AuthCommand.RunAsync(
            new AuthCommandOptions(null, false, false, fixture.MockUrl, fixture.MockUrl, Verbose: true),
            fixture.Environment(variables), TimeProvider.System, output, error,
            configureSocketsHandler: OutboundGuard.Configure, cancellationToken: ct);
        await Assert.That(exit).IsEqualTo(trusted ? 0 : 1);
        await Assert.That(File.Exists(Path.Combine(fixture.Home, "credentials.json"))).IsEqualTo(trusted);
        foreach (string path in new[] { MockEndpointMap.DeviceCodePath, MockEndpointMap.AccessTokenPath, MockEndpointMap.UserPath })
        {
            await Assert.That(fixture.Control.GetPathCount(path)).IsEqualTo(trusted ? 1 : 0);
        }

        string console = output.ToString() + error;
        await Assert.That(console.Contains(MockCredentials.DeviceFlowGitHubToken, StringComparison.Ordinal)
            || console.Contains("-----BEGIN", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    [Timeout(10_000)]
    public async Task InvalidTrustExitsOneBeforeEitherCommandMakesARequest(bool auth, CancellationToken ct)
    {
        await using var fixture = new UpstreamTransportFixture();
        await fixture.StartMockAsync(ct, tls: true);
        string path = JsonEncodedText.Encode(fixture.RootA).ToString();
        await HostStoreFixture.WriteOwnerOnlyConfigAsync(fixture.Home, $$"""{"extraCaCertsPath":"{{path}}"}""");
        var variables = new Dictionary<string, string> { ["GHCP_EXTRA_CA_CERTS"] = "relative-ca.pem" };
        int exit;
        string diagnostic;
        if (auth)
        {
            using var error = new StringWriter();
            exit = await AuthCommand.RunAsync(
                new AuthCommandOptions(null, false, false, fixture.MockUrl, fixture.MockUrl),
                fixture.Environment(variables), TimeProvider.System, TextWriter.Null, error,
                configureSocketsHandler: OutboundGuard.Configure, cancellationToken: ct);
            diagnostic = error.ToString();
        }
        else
        {
            var start = await fixture.RunStartAsync(variables, ct);
            exit = start.Exit;
            diagnostic = start.Error;
        }

        await Assert.That(exit).IsEqualTo(1);
        await Assert.That(diagnostic.Trim()).IsEqualTo("ghcp: GHCP_EXTRA_CA_CERTS is not an absolute path: relative-ca.pem");
        await Assert.That(fixture.Control.GetPathCount(MockEndpointMap.TokenPath)
            + fixture.Control.GetPathCount(MockEndpointMap.DeviceCodePath)).IsEqualTo(0);
    }
}
