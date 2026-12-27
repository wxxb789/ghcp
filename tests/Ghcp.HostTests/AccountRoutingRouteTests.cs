using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.CopilotTokenExchange;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Hosting;
using Ghcp.MockUpstream;
using Ghcp.Platform;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed class AccountRoutingRouteTests
{
    private const string UnknownMessage =
        "No account is configured for hostname \"unknown.localhost\".";

    private const string OpenAiBody =
        "{\"error\":{\"message\":\"No account is configured for hostname \\\"unknown.localhost\\\".\",\"type\":\"invalid_request_error\"}}";

    private const string AnthropicBody =
        "{\"type\":\"error\",\"error\":{\"message\":\"No account is configured for hostname \\\"unknown.localhost\\\".\",\"type\":\"invalid_request_error\"}}";

    private static IReadOnlyList<MockAccount> Accounts() =>
    [
        RoutedHostApp.Account("a"),
        RoutedHostApp.Account("b"),
    ];

    private static async Task<RoutedHostApp> StartAsync(
        Action<Microsoft.AspNetCore.Builder.WebApplicationBuilder>? configureBuilder = null,
        bool manual = false)
    {
        return await RoutedHostApp.StartAsync(Accounts(), configureBuilder: configureBuilder, manual: manual);
    }

    private static HttpRequestMessage Request(
        HttpMethod method,
        string path,
        string host,
        string? forwardedHost = null,
        HttpContent? content = null)
    {
        var request = new HttpRequestMessage(method, "http://localhost" + path) { Content = content };
        request.Headers.TryAddWithoutValidation("Host", host);
        if (forwardedHost is not null)
        {
            request.Headers.TryAddWithoutValidation("X-Forwarded-Host", forwardedHost);
        }

        return request;
    }

    private static async Task<RouteResult> SendAsync(
        RoutedHostApp app,
        HttpMethod method,
        string path,
        string host,
        string? forwardedHost = null,
        HttpContent? content = null)
    {
        using HttpResponseMessage response = await app.Client.SendAsync(
            Request(method, path, host, forwardedHost, content),
            HttpCompletionOption.ResponseContentRead);
        string body = await response.Content.ReadAsStringAsync();
        return new RouteResult(
            (int)response.StatusCode,
            body,
            response.Content.Headers.ContentType?.MediaType,
            response.Headers.RetryAfter is not null);
    }

    private static async Task<string?> SelectedTokenAsync(RoutedHostApp app, string host)
    {
        RouteResult result = await SendAsync(app, HttpMethod.Get, "/token", host);
        await Assert.That(result.Status).IsEqualTo(200).Because(host + ": " + result.Body);
        using JsonDocument document = JsonDocument.Parse(result.Body);
        return document.RootElement.GetProperty("token").GetString();
    }

    [Test]
    public async Task LoopbackAliasSelectsDefaultAccount(CancellationToken ct)
    {
        await using RoutedHostApp app = await StartAsync();
        await Assert.That(await SelectedTokenAsync(app, "127.0.0.1")).IsEqualTo("mock-copilot-a");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task BaseHostnameSelectsDefaultAccount(CancellationToken ct)
    {
        await using RoutedHostApp app = await StartAsync();
        await Assert.That(await SelectedTokenAsync(app, "base.localhost")).IsEqualTo("mock-copilot-a");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task DedicatedHostnameSelectsAccount(CancellationToken ct)
    {
        await using RoutedHostApp app = await StartAsync();
        await Assert.That(await SelectedTokenAsync(app, "b.localhost")).IsEqualTo("mock-copilot-b");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task UnknownHostnameAnswersOpenAi421(CancellationToken ct)
    {
        await using RoutedHostApp app = await StartAsync();
        foreach (string path in new[] { "/", "/health" })
        {
            RouteResult result = await SendAsync(app, HttpMethod.Get, path, "unknown.localhost");
            await Assert.That(result.Status).IsEqualTo(421).Because(path);
            await Assert.That(result.Body).IsEqualTo(OpenAiBody).Because(path);
            await Assert.That(result.ContentType).IsEqualTo("application/json");
            await Assert.That(result.HasRetryAfter).IsFalse();
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task UnknownHostOnMessagesAnswersAnthropic421(CancellationToken ct)
    {
        await using RoutedHostApp app = await StartAsync();
        RouteResult result =
            await SendAsync(app, HttpMethod.Post, "/v1/messages", "unknown.localhost", content: JsonContent("{}"));
        await Assert.That(result.Status).IsEqualTo(421);
        await Assert.That(result.Body).IsEqualTo(AnthropicBody);
        await Assert.That(result.ContentType).IsEqualTo("application/json");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task UnknownHostOnCountTokensAnswersAnthropic421(CancellationToken ct)
    {
        await using RoutedHostApp app = await StartAsync();
        RouteResult result = await SendAsync(
            app, HttpMethod.Post, "/v1/messages/count_tokens", "unknown.localhost", content: JsonContent("{}"));
        await Assert.That(result.Status).IsEqualTo(421);
        await Assert.That(result.Body).IsEqualTo(AnthropicBody);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task TrailingSlashMessagesPathAnswersAnthropic421(CancellationToken ct)
    {
        await using RoutedHostApp app = await StartAsync();
        RouteResult result = await SendAsync(
            app, HttpMethod.Post, "/v1/messages/", "unknown.localhost", content: JsonContent("{}"));
        await Assert.That(result.Status).IsEqualTo(421);
        await Assert.That(result.Body).IsEqualTo(AnthropicBody);

        RouteResult doubleSlash = await SendAsync(
            app, HttpMethod.Post, "/v1/messages//", "unknown.localhost", content: JsonContent("{}"));
        await Assert.That(doubleSlash.Status).IsEqualTo(421);
        await Assert.That(doubleSlash.Body).IsEqualTo(OpenAiBody);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task UnknownHostOnUnknownPathIs421Not404(CancellationToken ct)
    {
        await using RoutedHostApp app = await StartAsync();
        RouteResult result = await SendAsync(app, HttpMethod.Get, "/not-a-route", "unknown.localhost");
        await Assert.That(result.Status).IsEqualTo(421);
        await Assert.That(result.Body).IsEqualTo(OpenAiBody);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task UnknownHostOnOperatorRoutesAllAnswers421(CancellationToken ct)
    {
        await using RoutedHostApp app = await StartAsync();
        foreach (string path in new[] { "/health", "/models", "/token", "/usage" })
        {
            RouteResult result = await SendAsync(app, HttpMethod.Get, path, "unknown.localhost");
            await Assert.That(result.Status).IsEqualTo(421).Because(path);
            await Assert.That(result.Body).IsEqualTo(OpenAiBody).Because(path);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task ForwardedHostIsIgnoredForSelectionAndRejection(CancellationToken ct)
    {
        await using RoutedHostApp app = await StartAsync();
        RouteResult baseResult = await SendAsync(
            app, HttpMethod.Get, "/token", "base.localhost", forwardedHost: "unknown.localhost");
        await Assert.That(baseResult.Status).IsEqualTo(200);

        RouteResult unknown = await SendAsync(
            app, HttpMethod.Get, "/health", "unknown.localhost", forwardedHost: "base.localhost");
        await Assert.That(unknown.Status).IsEqualTo(421);
        await Assert.That(unknown.Body).IsEqualTo(OpenAiBody);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task HostCaseTrailingDotAndPortAreNormalized(CancellationToken ct)
    {
        await using RoutedHostApp app = await StartAsync();
        foreach (string host in new[] { "B.LOCALHOST.", "b.localhost:4321", "B.LocalHost.:4321" })
        {
            await Assert.That(await SelectedTokenAsync(app, host)).IsEqualTo("mock-copilot-b").Because(host);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task WhatwgIpv4FormsSelectTheDefaultAlias(CancellationToken ct)
    {
        await using RoutedHostApp app = await StartAsync();
        foreach (string host in new[] { "127.1", "127.0.0.1.", "2130706433", "0x7f.0.0.1" })
        {
            await Assert.That(await SelectedTokenAsync(app, host)).IsEqualTo("mock-copilot-a").Because(host);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task NonLoopbackNumericIpv4Is421QuotingTheCanonicalHostname(CancellationToken ct)
    {
        await using RoutedHostApp app = await StartAsync();
        foreach ((string host, string canonical) in new[]
                 {
                     ("127.2", "127.0.0.2"),
                     ("0x", "0.0.0.0"),
                     ("127..1", "127..1"),
                     (".1", ".1"),
                     ("1.2.3.4.5", "1.2.3.4.5"),
                 })
        {
            RouteResult result = await SendAsync(app, HttpMethod.Get, "/health", host);
            string expected =
                $"{{\"error\":{{\"message\":\"No account is configured for hostname \\\"{canonical}\\\".\",\"type\":\"invalid_request_error\"}}}}";
            await Assert.That(result.Status).IsEqualTo(421).Because(host);
            await Assert.That(result.Body).IsEqualTo(expected).Because(host);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task LegacyNoRoutingAcceptsAnyHostname(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        using HttpResponseMessage response = await app.Client.SendAsync(
            Request(HttpMethod.Get, "/health", "weird.invalid"), ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task NoFlagRuntimesSkipTheGuardSoChatUsesTheScannerValidator(CancellationToken ct)
    {
        await using TestApp legacy = await HostFixture.StartAsync();
        await Assert.That(legacy.Services.GetRequiredService<AccountRuntimeTable>().DefaultRuntime.Guard).IsNull();

        await using RoutedHostApp routed = await StartAsync();
        foreach (AccountRuntime runtime in routed.Table.Runtimes.Values)
        {
            await Assert.That(runtime.Guard).IsNull().Because(runtime.Name);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task RoutedBearersAreDisposedWhenTheHostDisposes(CancellationToken ct)
    {
        RoutedHostApp app = await StartAsync();
        AccountRuntime[] runtimes = [.. app.Table.Runtimes.Values];
        FieldInfo disposed = typeof(CopilotBearerSource)
            .GetField("_disposed", BindingFlags.Instance | BindingFlags.NonPublic)!;
        await Assert.That(runtimes.All(runtime => runtime.Bearer is CopilotBearerSource)).IsTrue();
        await Assert.That(runtimes.All(runtime => !(bool)disposed.GetValue(runtime.Bearer)!)).IsTrue();

        await app.DisposeAsync();

        await Assert.That(runtimes.All(runtime => (bool)disposed.GetValue(runtime.Bearer)!)).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task RejectionDoesNotReadTheBodyPromptOrReachUpstream(CancellationToken ct)
    {
        var console = new CountingApprovalConsole();
        await using RoutedHostApp host = await RoutedHostApp.StartAsync(
            Accounts(),
            configureBuilder: builder => builder.Services.AddSingleton<IApprovalConsole>(console),
            manual: true,
            kestrel: true);
        int before = host.Mock.Control.GetPathCount(MockEndpointMap.TokenPath)
            + host.Mock.Control.GetPathCount(MockEndpointMap.ModelsPath)
            + host.Mock.Control.GetPathCount(MockEndpointMap.ChatPath)
            + host.Mock.Control.GetPathCount(MockEndpointMap.MessagesPath)
            + host.Mock.Control.GetPathCount(MockEndpointMap.UsagePath);
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, host.ListenUri!.Port, ct);
        using NetworkStream stream = tcp.GetStream();
        byte[] headers = Encoding.ASCII.GetBytes(
            "POST /v1/messages HTTP/1.1\r\nHost: unknown.localhost\r\nContent-Type: application/json\r\n"
            + "Content-Length: 100\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(headers, ct);
        using var response = new MemoryStream();
        byte[] buffer = new byte[4096];
        while (true)
        {
            int read;
            try
            {
                read = await stream.ReadAsync(buffer, ct);
            }
            catch (IOException)
            {
                break;
            }

            if (read == 0)
            {
                break;
            }

            response.Write(buffer, 0, read);
            if (Encoding.UTF8.GetString(response.GetBuffer(), 0, (int)response.Length)
                .Contains("No account is configured for hostname", StringComparison.Ordinal))
            {
                break;
            }
        }

        string raw = Encoding.UTF8.GetString(response.ToArray());
        string[] parts = raw.Split("\r\n\r\n", 2);
        int after = host.Mock.Control.GetPathCount(MockEndpointMap.TokenPath)
            + host.Mock.Control.GetPathCount(MockEndpointMap.ModelsPath)
            + host.Mock.Control.GetPathCount(MockEndpointMap.ChatPath)
            + host.Mock.Control.GetPathCount(MockEndpointMap.MessagesPath)
            + host.Mock.Control.GetPathCount(MockEndpointMap.UsagePath);
        await Assert.That(parts.Length).IsEqualTo(2);
        await Assert.That(parts[0]).StartsWith("HTTP/1.1 421");
        await Assert.That(parts[0].Contains("retry-after", StringComparison.OrdinalIgnoreCase)).IsFalse();
        await Assert.That(parts[1]).Contains("No account is configured for hostname");
        await Assert.That(after).IsEqualTo(before);
        await Assert.That(console.Prompts).IsEqualTo(0);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task Ipv6LoopbackIsNotAliasedAndIs421(CancellationToken ct)
    {
        await using RoutedHostApp app = await StartAsync();
        RouteResult result = await SendAsync(app, HttpMethod.Get, "/health", "[::1]");
        await Assert.That(result.Status).IsEqualTo(421);
        await Assert.That(result.Body).Contains("No account is configured for hostname \\\"[::1]\\\".");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task RejectionMessageQuotesTheHostnameAsJson(CancellationToken ct)
    {
        await using RoutedHostApp app = await StartAsync();
        RouteResult result = await SendAsync(app, HttpMethod.Get, "/health", "unknown.localhost");
        await Assert.That(result.Status).IsEqualTo(421);
        await Assert.That(result.Body).IsEqualTo(OpenAiBody);
        await Assert.That(UnknownMessage).IsEqualTo("No account is configured for hostname \"unknown.localhost\".");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task ExplicitRoutingWithAbsentCredentialsFailsCompile(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-routing-nocreds");
        try
        {
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(
                home,
                """{"accountRouting":{"baseHostname":"localhost","defaultAccount":"x","hostnames":{"x.localhost":"x"}}}""");
            (int exit, _, string error) = await RunCliAsync(home, ["start"], new Dictionary<string, string>());
            await Assert.That(exit).IsEqualTo(1);
            await Assert.That(error).Contains("accountRouting selects missing default account \"x\".");
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task ExplicitRoutingAcceptsM365Target(CancellationToken ct)
    {
        var routing = new AccountRoutingConfig(
            "localhost",
            "m365",
            new Dictionary<string, string>(StringComparer.Ordinal) { ["m365.localhost"] = "m365" });
        RoutedAccountStartupInput input = RoutedAccountStartup.Prepare(
            routing,
            new Dictionary<string, RoutedAccountCredential>(StringComparer.Ordinal),
            new Uri("https://api.github.com/"),
            "individual");
        RoutedAccountDescriptor target = input.Targets.Single();
        await Assert.That(target.AccountName).IsEqualTo("m365");
        await Assert.That(target.TargetKind).IsEqualTo(AccountTargetKind.M365);
        await Assert.That(target.GitHubToken).IsNull();
        await Assert.That(target.GitHubApiBaseUrl).IsNull();
        await Assert.That(target.M365).IsNotNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task RoutedCredentialWithGheDomainDerivesUrlsAndPromotesAccountType(CancellationToken ct)
    {
        var routing = new AccountRoutingConfig(
            "localhost",
            "a",
            new Dictionary<string, string>(StringComparer.Ordinal) { ["a.localhost"] = "a" });
        var credentials = new Dictionary<string, RoutedAccountCredential>(StringComparer.Ordinal)
        {
            ["a"] = new RoutedAccountCredential("a", "ghu_FAKE_a", "corp.ghe.com"),
        };
        RoutedAccountStartupInput derived = RoutedAccountStartup.Prepare(
            routing,
            credentials,
            new Uri("https://api.github.com/"),
            accountType: "individual",
            gitHubApiBaseUrlOverridden: false);
        await Assert.That(derived.Targets.Single().GitHubApiBaseUrl!.AbsoluteUri)
            .IsEqualTo("https://api.corp.ghe.com/");
        await Assert.That(derived.Targets.Single().AccountType).IsEqualTo("enterprise");

        var mockApi = new Uri("https://127.0.0.1:4141/");
        RoutedAccountStartupInput overridden = RoutedAccountStartup.Prepare(
            routing,
            credentials,
            mockApi,
            accountType: "individual",
            gitHubApiBaseUrlOverridden: true);
        await Assert.That(overridden.Targets.Single().GitHubApiBaseUrl).IsEqualTo(mockApi);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task RoutingRejectsGitHubTokenFlag(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-routing-flag");
        try
        {
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(
                home,
                """{"accountRouting":{"baseHostname":"localhost","defaultAccount":"x","hostnames":{"x.localhost":"x"}}}""");
            (int exit, _, string error) = await RunCliAsync(
                home,
                ["start", "--github-token", "ghu_FAKE_override"],
                new Dictionary<string, string>());
            await Assert.That(exit).IsEqualTo(1);
            await Assert.That(error).Contains(
                "--github-token cannot be used with accountRouting because it is not bound to a named account.");
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task RoutingRejectsGitHubTokenEnvironment(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-routing-env");
        try
        {
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(
                home,
                """{"accountRouting":{"baseHostname":"localhost","defaultAccount":"x","hostnames":{"x.localhost":"x"}}}""");
            var vars = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["GHCP_GITHUB_TOKEN"] = "ghu_FAKE_override",
            };
            (int exit, _, string error) = await RunCliAsync(home, ["start"], vars);
            await Assert.That(exit).IsEqualTo(1);
            await Assert.That(error).Contains(
                "GHCP_GITHUB_TOKEN cannot be used with accountRouting because it is not bound to a named account.");
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task EmptyOrWhitespaceGitHubTokenDoesNotRejectRouting(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-routing-blank");
        try
        {
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(
                home,
                """{"accountRouting":{"baseHostname":"localhost","defaultAccount":"x","hostnames":{"x.localhost":"x"}}}""");
            (int exit, _, string error) = await RunCliAsync(
                home,
                ["start", "--github-token", "   "],
                new Dictionary<string, string>(StringComparer.Ordinal) { ["GHCP_GITHUB_TOKEN"] = "  " });
            await Assert.That(exit).IsEqualTo(1);
            await Assert.That(error).Contains("accountRouting selects missing default account \"x\".");
            await Assert.That(error).DoesNotContain("cannot be used with accountRouting");
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static StringContent JsonContent(string json) =>
        new(json, Encoding.UTF8, "application/json");

    private static async Task<(int ExitCode, string Output, string Error)> RunCliAsync(
        string home,
        string[] args,
        Dictionary<string, string> variables)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["GHCP_HOME"] = home,
            ["GHCP_EDITOR_VERSION_URL"] = "off",
        };
        foreach ((string name, string value) in variables)
        {
            values[name] = value;
        }

        var environment = new TestHostEnvironment(home, values);
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exit = await GhcpCli.InvokeAsync(args, output, error, environment, OutboundGuard.Configure);
        return (exit, output.ToString(), error.ToString());
    }

    private sealed class CountingApprovalConsole : IApprovalConsole
    {
        public int Prompts { get; private set; }

        public IApprovalPrompt OpenPrompt()
        {
            Prompts++;
            throw new InvalidOperationException("approval must not be requested");
        }
    }

    private sealed record RouteResult(int Status, string Body, string? ContentType, bool HasRetryAfter);
}
