using System.Text;
using System.Text.Json;
using Ghcp.Features.AccountRegistry;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.DashboardRefresh;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.M365BrokerCredential;
using Ghcp.Features.M365Target;
using Ghcp.Kernel.DashboardWire;
using Ghcp.MockUpstream;
using Ghcp.Platform;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Target = Ghcp.Features.M365Target.M365Target;

namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed partial class M365DashboardApiTests
{
    private const string DefaultEndpoint = "https://loki.delve.office.com/api/v1/llmapi";
    private const string CustomEndpoint = "https://custom.delve.office.com/api/v1/llmapi";
    private const string SecondEndpoint = "https://df.loki.delve.office.com/api/v1/llmapi";
    private const string ModelBody = """{"data":[{"id":"claude-opus-5.5","name":"Claude Opus 5.5","vendor":"Anthropic","version":"1","preview":false,"model_picker_enabled":true,"supported_endpoints":["/v1/messages","/responses"],"capabilities":{"family":"claude-opus-5","tokenizer":"cl100k_base","limits":{"max_output_tokens":128000,"max_context_window_tokens":1000000,"max_prompt_tokens":1000000},"supports":{"tool_calls":true,"parallel_tool_calls":true,"streaming":true}}}]}""";

    private static string[] BuiltinEndpoints() =>
        [.. M365TargetEndpoints.BuiltIns.Select(static endpoint => endpoint.AbsoluteUri)];

    private static async Task<JsonDocument> ReadConfigAsync(M365DashboardFixtureApp app, CancellationToken ct) =>
        JsonDocument.Parse(await File.ReadAllBytesAsync(app.Paths.ConfigPath, ct));

    private static async Task AssertJsonErrorAsync(
        HttpResponseMessage response,
        int status,
        string message,
        string because,
        CancellationToken ct)
    {
        await AssertErrorBodyAsync(response, status, message, because, ct);
        await AssertBaseHeadersAsync(response);
    }

    private static async Task<JsonElement> StateAsync(
        M365DashboardFixtureApp app,
        CancellationToken ct)
    {
        using HttpResponseMessage response = await SendAsync(app.Client, HttpMethod.Get, "/dashboard/api/m365", ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await AssertBaseHeadersAsync(response);
        using JsonDocument document = await ReadJsonAsync(response, ct);
        return document.RootElement.Clone();
    }

    private static async Task AssertNoTokenAsync(HttpResponseMessage response, string because)
    {
        string text = await response.Content.ReadAsStringAsync();
        await Assert.That(text.Contains(FakeM365Broker.FakeToken, StringComparison.Ordinal)).IsFalse().Because(because);
        await Assert.That(text.Contains("access_token", StringComparison.Ordinal)).IsFalse().Because(because);
    }

    private static async Task<string> BodyAsync(HttpResponseMessage response) =>
        await response.Content.ReadAsStringAsync();

    private sealed class DashboardIdentityRefresherStub : IAccountIdentityRefresher
    {
        public int Calls { get; private set; }

        public Task RefreshAsync(CancellationToken cancellationToken)
        {
            Calls++;
            return Task.CompletedTask;
        }
    }

    [Test]
    public async Task ProjectionUnregisteredReportsDefaults(CancellationToken ct)
    {
        (FakeM365Broker winrt, FakeM365Broker msal) = NewBrokers();
        await using M365DashboardFixtureApp app = await StartAppAsync("detached", brokers: [winrt, msal]);
        JsonElement state = await StateAsync(app, ct);
        await Assert.That(state.GetProperty("registered").GetBoolean()).IsFalse();
        await Assert.That(state.GetProperty("endpoint").GetString()).IsEqualTo(DefaultEndpoint);
        await Assert.That(state.GetProperty("endpoints").EnumerateArray().Select(static item => item.GetString()).SequenceEqual(BuiltinEndpoints())).IsTrue();
        await Assert.That(state.GetProperty("modelCount").GetInt32()).IsEqualTo(0);
        await Assert.That(state.GetProperty("models").GetArrayLength()).IsEqualTo(0);
        await Assert.That(state.GetProperty("routing").GetArrayLength()).IsEqualTo(0);
        await Assert.That(state.GetProperty("onboarding").GetProperty("status").GetString()).IsEqualTo("unavailable");
        await Assert.That(state.GetProperty("onboarding").GetProperty("reason").GetString())
            .IsEqualTo("This process was started without account management.");
        await Assert.That(state.TryGetProperty("client", out _)).IsFalse();
        await Assert.That(state.TryGetProperty("availability", out _)).IsFalse();
        await Assert.That(state.TryGetProperty("hostname", out _)).IsFalse();
        await Assert.That(winrt.SilentCalls).IsEqualTo(0);
        await Assert.That(winrt.SignInCalls).IsEqualTo(0);
        await Assert.That(msal.SilentCalls).IsEqualTo(0);
    }

    [Test]
    public async Task ProjectionRegisteredReportsIdentityAndTokenExpiry(CancellationToken ct)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.Zero));
        var account = new M365BrokerAccount(
            "user.11111111-2222-3333-4444-555555555555",
            "user@example.test",
            "example.test");
        (FakeM365Broker winrt, FakeM365Broker msal) = NewBrokers(clock, [account]);
        await using M365DashboardFixtureApp app = await StartAppAsync(
            "m365",
            brokers: [winrt, msal],
            modelsBody: ModelBody,
            timeProvider: clock,
            m365Options: new M365BrokerOptions(["winrt", "msal"]),
            endpoint: new Uri(DefaultEndpoint));
        JsonElement state = await StateAsync(app, ct);
        await Assert.That(state.GetProperty("registered").GetBoolean()).IsTrue();
        await Assert.That(state.GetProperty("endpoint").GetString()).IsEqualTo(DefaultEndpoint);
        await Assert.That(state.GetProperty("hostname").GetString()).IsEqualTo("m365.localhost");
        await Assert.That(state.GetProperty("username").GetString()).IsEqualTo("user@example.test");
        await Assert.That(state.GetProperty("tenant").GetString()).IsEqualTo("11111111-2222-3333-4444-555555555555");
        await Assert.That(state.GetProperty("tokenExpiresAt").GetString())
            .IsEqualTo(DashboardEnvelope.FormatTimestamp(clock.GetUtcNow().AddHours(1)));
        await Assert.That(state.GetProperty("modelCount").GetInt32()).IsEqualTo(1);
        await Assert.That(state.GetProperty("models").EnumerateArray().Select(static item => item.GetString()).SequenceEqual(["claude-opus-5.5"])).IsTrue();
        await Assert.That(state.GetProperty("availability").GetProperty("status").GetString()).IsEqualTo("ready");
        await Assert.That(state.GetProperty("onboarding").GetProperty("status").GetString()).IsEqualTo("available");
        JsonElement routing = state.GetProperty("routing");
        await Assert.That(routing.GetArrayLength()).IsEqualTo(1);
        await Assert.That(routing[0].GetProperty("target").GetString()).IsEqualTo("m365");
        await Assert.That(routing[0].GetProperty("hostname").GetString()).IsEqualTo("m365.localhost");
        await Assert.That(routing[0].GetProperty("kind").GetString()).IsEqualTo("m365");
        await Assert.That(routing[0].GetProperty("isDefault").GetBoolean()).IsTrue();
        await Assert.That(state.GetProperty("client").GetProperty("baseUrl").GetString()).IsEqualTo("http://m365.localhost:4141");
        await Assert.That(state.GetProperty("client").GetProperty("model").GetString()).IsEqualTo("claude-opus-5.5");
        await Assert.That(state.GetProperty("servingBackend").GetString()).IsEqualTo("winrt");
        string body = state.GetRawText();
        await Assert.That(body.Contains(FakeM365Broker.FakeToken, StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task ProjectionReportsServingBackendAndInstallState(CancellationToken ct)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.Zero));
        (FakeM365Broker winrt, FakeM365Broker msal) = NewBrokers(clock);
        msal.InstallStateOverride = new M365BackendInstallState(
            M365InstallKind.Installed,
            "/opt/msalruntime.dll",
            "1.2.3",
            Verified: true);
        await using M365DashboardFixtureApp app = await StartAppAsync(
            "m365",
            brokers: [msal, winrt],
            modelsBody: ModelBody,
            timeProvider: clock,
            m365Options: new M365BrokerOptions(["msal", "winrt"]));
        JsonElement state = await StateAsync(app, ct);
        await Assert.That(state.GetProperty("servingBackend").GetString()).IsEqualTo("msal");
        JsonElement installState = state.GetProperty("installState");
        await Assert.That(installState.GetProperty("kind").GetString()).IsEqualTo("installed");
        await Assert.That(installState.GetProperty("path").GetString()).IsEqualTo("/opt/msalruntime.dll");
        await Assert.That(installState.GetProperty("version").GetString()).IsEqualTo("1.2.3");
        await Assert.That(installState.GetProperty("verified").GetBoolean()).IsTrue();
    }

    [Test]
    public async Task ClientModelPrefersMessagesCapableModel(CancellationToken ct)
    {
        string models = M365HostSupport.CatalogJson(
            ("gpt-5.4", ["/responses"]),
            ("claude-opus-5.5", ["/v1/messages"]));
        (FakeM365Broker winrt, FakeM365Broker msal) = NewBrokers();
        await using M365DashboardFixtureApp app = await StartAppAsync(
            "m365",
            brokers: [winrt, msal],
            modelsBody: models);
        JsonElement state = await StateAsync(app, ct);
        await Assert.That(state.GetProperty("models").EnumerateArray().Select(static item => item.GetString()).SequenceEqual(["gpt-5.4", "claude-opus-5.5"])).IsTrue();
        await Assert.That(state.GetProperty("client").GetProperty("model").GetString()).IsEqualTo("claude-opus-5.5");
    }

    [Test]
    public async Task ClientModelFallsBackToFirstModelThenDefault(CancellationToken ct)
    {
        string models = M365HostSupport.CatalogJson(("gpt-5.4", ["/responses"]));
        (FakeM365Broker winrt, FakeM365Broker msal) = NewBrokers();
        await using M365DashboardFixtureApp app = await StartAppAsync(
            "m365",
            brokers: [winrt, msal],
            modelsBody: models);
        JsonElement first = await StateAsync(app, ct);
        await Assert.That(first.GetProperty("client").GetProperty("model").GetString()).IsEqualTo("gpt-5.4");
        app.Table.Runtimes["m365"].Catalog.Publish([]);
        JsonElement empty = await StateAsync(app, ct);
        await Assert.That(empty.GetProperty("modelCount").GetInt32()).IsEqualTo(0);
        await Assert.That(empty.GetProperty("models").GetArrayLength()).IsEqualTo(0);
        await Assert.That(empty.GetProperty("client").GetProperty("model").GetString()).IsEqualTo("claude-opus-5.5");
    }

    [Test]
    public async Task ProjectionReadsInstallStateWithoutTokenAcquire(CancellationToken ct)
    {
        (FakeM365Broker winrt, FakeM365Broker msal) = NewBrokers();
        msal.InstallStateOverride = new M365BackendInstallState(M365InstallKind.Installed, "/msal", "2.0", Verified: true);
        await using M365DashboardFixtureApp app = await StartAppAsync(
            "m365",
            brokers: [winrt, msal],
            modelsBody: ModelBody);
        int silentBefore = winrt.SilentCalls;
        int signInBefore = winrt.SignInCalls;
        await StateAsync(app, ct);
        await StateAsync(app, ct);
        await Assert.That(winrt.SilentCalls).IsEqualTo(silentBefore);
        await Assert.That(winrt.SignInCalls).IsEqualTo(signInBefore);
        await Assert.That(winrt.SignInCalls).IsEqualTo(0);
    }

    [Test]
    public async Task ProbeReportsReadinessWithoutSignIn(CancellationToken ct)
    {
        (FakeM365Broker winrt, FakeM365Broker msal) = NewBrokers();
        await using M365DashboardFixtureApp app = await StartAppAsync("detached", brokers: [winrt, msal]);
        using HttpResponseMessage response = await SendAsync(
            app.Client,
            HttpMethod.Post,
            "/dashboard/api/m365/probe",
            ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await AssertBaseHeadersAsync(response);
        await AssertNoTokenAsync(response, "probe");
        using JsonDocument document = await ReadJsonAsync(response, ct);
        JsonElement root = document.RootElement;
        await Assert.That(root.GetProperty("platformSupported").GetBoolean()).IsTrue();
        await Assert.That(root.GetProperty("helperAvailable").GetBoolean()).IsTrue();
        await Assert.That(root.GetProperty("accountCount").GetInt32()).IsEqualTo(1);
        JsonElement account = root.GetProperty("accounts")[0];
        await Assert.That(account.GetProperty("upn").GetString()).IsEqualTo(FakeM365Broker.First.Username);
        await Assert.That(account.GetProperty("homeAccountId").GetString()).IsEqualTo(FakeM365Broker.First.HomeAccountId);
        await Assert.That(account.GetProperty("environment").GetString()).IsEqualTo(FakeM365Broker.First.Environment);
        await Assert.That(winrt.SignInCalls).IsEqualTo(0);
        await Assert.That(msal.SignInCalls).IsEqualTo(0);
        await Assert.That(winrt.SilentCalls).IsEqualTo(0);
        await Assert.That(msal.SilentCalls).IsEqualTo(0);

        winrt.List = _ => ValueTask.FromResult(
            M365BrokerResults.Fail<IReadOnlyList<M365BrokerAccount>>(M365FailureClass.Backend, "list boom"));
        using HttpResponseMessage failed = await SendAsync(
            app.Client,
            HttpMethod.Post,
            "/dashboard/api/m365/probe",
            ct: ct);
        await Assert.That((int)failed.StatusCode).IsEqualTo(200);
        using JsonDocument failedDocument = await ReadJsonAsync(failed, ct);
        await Assert.That(failedDocument.RootElement.GetProperty("failedStep").GetString()).IsEqualTo("accounts");
        await Assert.That(failedDocument.RootElement.GetProperty("error").GetString()!.Contains("list boom", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task SignInInvalidPayload400(CancellationToken ct)
    {
        (FakeM365Broker winrt, FakeM365Broker msal) = NewBrokers();
        await using M365DashboardFixtureApp app = await StartAppAsync(
            "m365",
            brokers: [winrt, msal],
            modelsBody: ModelBody);
        string[] payloads =
        [
            """{"upn":""}""",
            """{"upn":"   "}""",
            """{"upn":1}""",
            """{"upn":null}""",
            """{"upn":"first@example.test","extra":true}""",
            "[]",
            "{bad",
            "",
        ];
        foreach (string payload in payloads)
        {
            using HttpResponseMessage response = await SendAsync(
                app.Client,
                HttpMethod.Post,
                "/dashboard/api/m365/sign-in",
                payload,
                "application/json",
                ct: ct);
            await AssertJsonErrorAsync(response, 400, "Invalid M365 sign-in request.", payload, ct);
        }

        await Assert.That(winrt.SignInCalls).IsEqualTo(0);
        await Assert.That(msal.SignInCalls).IsEqualTo(0);
    }

    [Test]
    public async Task SignInReturnsIdentityWithoutTokenAndLeavesSelection(CancellationToken ct)
    {
        (FakeM365Broker winrt, FakeM365Broker msal) = NewBrokers(
            accounts: [FakeM365Broker.First, FakeM365Broker.Second]);
        await using M365DashboardFixtureApp app = await StartAppAsync(
            "m365",
            brokers: [winrt, msal],
            modelsBody: ModelBody,
            m365Options: new M365BrokerOptions(["winrt", "msal"], Account: FakeM365Broker.First.Username));
        byte[] configBefore = await File.ReadAllBytesAsync(app.Paths.ConfigPath, ct);
        using HttpResponseMessage response = await SendAsync(
            app.Client,
            HttpMethod.Post,
            "/dashboard/api/m365/sign-in",
            """{"upn":"second@example.test"}""",
            "application/json",
            ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await AssertBaseHeadersAsync(response);
        await AssertNoTokenAsync(response, "sign-in");
        using JsonDocument document = await ReadJsonAsync(response, ct);
        JsonElement account = document.RootElement.GetProperty("account");
        await Assert.That(account.GetProperty("upn").GetString()).IsEqualTo(FakeM365Broker.Second.Username);
        await Assert.That(account.GetProperty("homeAccountId").GetString()).IsEqualTo(FakeM365Broker.Second.HomeAccountId);
        await Assert.That(account.GetProperty("environment").GetString()).IsEqualTo(FakeM365Broker.Second.Environment);
        await Assert.That(account.EnumerateObject().Count()).IsEqualTo(3);
        await Assert.That(winrt.SignInCalls).IsEqualTo(1);
        await Assert.That(winrt.LastSignInAccount).IsEqualTo(FakeM365Broker.Second);
        await Assert.That((await File.ReadAllBytesAsync(app.Paths.ConfigPath, ct)).AsSpan().SequenceEqual(configBefore)).IsTrue();
        JsonElement state = await StateAsync(app, ct);
        await Assert.That(state.GetProperty("account").GetString()).IsEqualTo(FakeM365Broker.First.Username);
        await Assert.That(state.GetProperty("username").GetString()).IsEqualTo(FakeM365Broker.First.Username);

        winrt.SignIn = (_, _, _) => ValueTask.FromResult(
            M365BrokerResults.Fail<M365BrokerToken>(M365FailureClass.InteractionRequired, "sign-in denied"));
        using HttpResponseMessage failed = await SendAsync(
            app.Client,
            HttpMethod.Post,
            "/dashboard/api/m365/sign-in",
            "{}",
            "application/json",
            ct: ct);
        await Assert.That((int)failed.StatusCode).IsEqualTo(502);
        await AssertBaseHeadersAsync(failed);
        using JsonDocument failedDocument = await ReadJsonAsync(failed, ct);
        string message = failedDocument.RootElement.GetProperty("error").GetProperty("message").GetString()!;
        await Assert.That(message.Contains("sign-in denied", StringComparison.Ordinal)).IsTrue().Because(message);
    }

    [Test]
    public async Task RegisterReturnsProjectionAndPersists(CancellationToken ct)
    {
        (FakeM365Broker winrt, FakeM365Broker msal) = NewBrokers();
        await using M365DashboardFixtureApp app = await StartAppAsync(
            "github",
            brokers: [winrt, msal],
            modelsBody: ModelBody);
        byte[] credentialsBefore = await File.ReadAllBytesAsync(app.Paths.CredentialsPath, ct);
        using HttpResponseMessage response = await SendAsync(
            app.Client,
            HttpMethod.Post,
            "/dashboard/api/m365/register",
            """{"hostname":"m365.localhost","endpoint":"https://df.loki.delve.office.com/api/v1/llmapi"}""",
            "application/json",
            ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await AssertBaseHeadersAsync(response);
        using JsonDocument document = await ReadJsonAsync(response, ct);
        JsonElement state = document.RootElement;
        await Assert.That(state.GetProperty("registered").GetBoolean()).IsTrue();
        await Assert.That(state.GetProperty("endpoint").GetString()).IsEqualTo(SecondEndpoint);
        await Assert.That(state.GetProperty("hostname").GetString()).IsEqualTo("m365.localhost");
        await Assert.That(state.GetProperty("modelCount").GetInt32()).IsEqualTo(1);
        await Assert.That(state.GetProperty("availability").GetProperty("status").GetString()).IsEqualTo("ready");
        JsonElement rows = state.GetProperty("routing");
        await Assert.That(rows.GetArrayLength()).IsEqualTo(2);
        await Assert.That(rows.EnumerateArray().Select(static row => row.GetProperty("target").GetString()).SequenceEqual(["a", "m365"])).IsTrue();
        await Assert.That(app.Table.Runtimes.ContainsKey("m365")).IsTrue();
        await Assert.That(winrt.SilentCalls).IsGreaterThan(0);
        await Assert.That(File.Exists(app.Paths.JournalPath)).IsFalse();
        await Assert.That((await File.ReadAllBytesAsync(app.Paths.CredentialsPath, ct)).AsSpan().SequenceEqual(credentialsBefore)).IsTrue();
        using JsonDocument config = await ReadConfigAsync(app, ct);
        await Assert.That(config.RootElement.GetProperty("m365").GetProperty("endpoint").GetString()).IsEqualTo(SecondEndpoint);
        await Assert.That(config.RootElement.GetProperty("accountRouting").GetProperty("hostnames").GetProperty("m365.localhost").GetString()).IsEqualTo("m365");
    }

    [Test]
    public async Task RegisterInvalidPayload400(CancellationToken ct)
    {
        (FakeM365Broker winrt, FakeM365Broker msal) = NewBrokers();
        await using M365DashboardFixtureApp app = await StartAppAsync(
            "github",
            brokers: [winrt, msal],
            modelsBody: ModelBody);
        string[] payloads =
        [
            """{"account":5}""",
            """{"hostname":""}""",
            """{"hostname":1}""",
            """{"endpoint":"http://evil.example/api"}""",
            """{"endpoint":42}""",
            """{"extra":true}""",
            "[]",
            "{bad",
            "",
        ];
        foreach (string payload in payloads)
        {
            using HttpResponseMessage response = await SendAsync(
                app.Client,
                HttpMethod.Post,
                "/dashboard/api/m365/register",
                payload,
                "application/json",
                ct: ct);
            await AssertJsonErrorAsync(response, 400, "Invalid M365 target payload.", payload, ct);
        }

        using HttpResponseMessage invalidHostname = await SendAsync(
            app.Client,
            HttpMethod.Post,
            "/dashboard/api/m365/register",
            """{"hostname":"bad host"}""",
            "application/json",
            ct: ct);
        await AssertJsonErrorAsync(invalidHostname, 400, "Invalid account hostname.", "invalid hostname", ct);
        await Assert.That(app.Table.Runtimes.ContainsKey("m365")).IsFalse();
    }

    [Test]
    public async Task RegisterFailureReportsCouldNotRegisterMessage(CancellationToken ct)
    {
        HostTestFileStore? store = null;
        (FakeM365Broker winrt, FakeM365Broker msal) = NewBrokers();
        await using M365DashboardFixtureApp app = await StartAppAsync(
            "github",
            brokers: [winrt, msal],
            modelsBody: ModelBody,
            wrapStore: inner => store = new HostTestFileStore(inner));
        byte[] configBefore = await File.ReadAllBytesAsync(app.Paths.ConfigPath, ct);
        byte[] credentialsBefore = await File.ReadAllBytesAsync(app.Paths.CredentialsPath, ct);
        bool failed = false;
        store!.WriteFailure = path =>
        {
            if (!failed && path == app.Paths.ConfigPath)
            {
                failed = true;
                return new IOException("config write failed");
            }

            return null;
        };
        using HttpResponseMessage response = await SendAsync(
            app.Client,
            HttpMethod.Post,
            "/dashboard/api/m365/register",
            """{"hostname":"m365.localhost"}""",
            "application/json",
            ct: ct);
        await AssertJsonErrorAsync(response, 500, "Could not register the M365 target.", "register failure", ct);
        await Assert.That((await File.ReadAllBytesAsync(app.Paths.ConfigPath, ct)).AsSpan().SequenceEqual(configBefore)).IsTrue();
        await Assert.That((await File.ReadAllBytesAsync(app.Paths.CredentialsPath, ct)).AsSpan().SequenceEqual(credentialsBefore)).IsTrue();
        await Assert.That(File.Exists(app.Paths.JournalPath)).IsFalse();
        await Assert.That(app.Table.Runtimes.ContainsKey("m365")).IsFalse();
        await Assert.That(app.Registry.GetSnapshot().Accounts.Any(static entry => entry.Name == "m365")).IsFalse();
    }

    [Test]
    public async Task AccountChangeRepinsAndPersists(CancellationToken ct)
    {
        (FakeM365Broker winrt, FakeM365Broker msal) = NewBrokers(
            accounts: [FakeM365Broker.First, FakeM365Broker.Second]);
        await using M365DashboardFixtureApp app = await StartAppAsync(
            "m365",
            brokers: [winrt, msal],
            modelsBody: ModelBody,
            m365Options: new M365BrokerOptions(["winrt", "msal"], MscAuthAccount: FakeM365Broker.First.HomeAccountId));
        await Assert.That(winrt.LastSilentId).IsEqualTo(FakeM365Broker.First.HomeAccountId);
        using (HttpResponseMessage changed = await SendAsync(
            app.Client,
            HttpMethod.Post,
            "/dashboard/api/m365/account",
            """{"account":"second@example.test"}""",
            "application/json",
            ct: ct))
        {
            await Assert.That((int)changed.StatusCode).IsEqualTo(200);
            using JsonDocument document = await ReadJsonAsync(changed, ct);
            await Assert.That(document.RootElement.GetProperty("account").GetString()).IsEqualTo(FakeM365Broker.Second.Username);
        }

        using (JsonDocument config = await ReadConfigAsync(app, ct))
        {
            await Assert.That(config.RootElement.GetProperty("m365").GetProperty("account").GetString())
                .IsEqualTo(FakeM365Broker.Second.Username);
            string text = config.RootElement.GetRawText();
            await Assert.That(text.Contains(FakeM365Broker.First.HomeAccountId, StringComparison.Ordinal)).IsFalse();
        }

        Target target = (Target)app.Table.Runtimes["m365"].Bearer;
        await target.GetBearerAsync(ct);
        await Assert.That(winrt.LastSilentId).IsEqualTo(FakeM365Broker.Second.HomeAccountId);

        using (HttpResponseMessage cleared = await SendAsync(
            app.Client,
            HttpMethod.Post,
            "/dashboard/api/m365/account",
            """{"account":null}""",
            "application/json",
            ct: ct))
        {
            await Assert.That((int)cleared.StatusCode).IsEqualTo(200);
            using JsonDocument document = await ReadJsonAsync(cleared, ct);
            await Assert.That(document.RootElement.GetProperty("account").GetString())
                .IsEqualTo(FakeM365Broker.First.HomeAccountId);
        }

        using (JsonDocument config = await ReadConfigAsync(app, ct))
        {
            JsonElement m365 = config.RootElement.GetProperty("m365");
            await Assert.That(m365.TryGetProperty("account", out _)).IsFalse();
            await Assert.That(config.RootElement.GetRawText().Contains(FakeM365Broker.First.HomeAccountId, StringComparison.Ordinal)).IsFalse();
        }

        await target.GetBearerAsync(ct);
        await Assert.That(winrt.LastSilentId).IsEqualTo(FakeM365Broker.First.HomeAccountId);
    }

    [Test]
    public async Task AccountInvalidPayload400(CancellationToken ct)
    {
        (FakeM365Broker winrt, FakeM365Broker msal) = NewBrokers();
        await using M365DashboardFixtureApp app = await StartAppAsync(
            "m365",
            brokers: [winrt, msal],
            modelsBody: ModelBody);
        string[] payloads =
        [
            """{"account":5}""",
            """{"account":true}""",
            """{"endpoint":"http://evil.example/api"}""",
            """{"extra":true}""",
            "[]",
            "{bad",
            "",
        ];
        foreach (string payload in payloads)
        {
            using HttpResponseMessage response = await SendAsync(
                app.Client,
                HttpMethod.Post,
                "/dashboard/api/m365/account",
                payload,
                "application/json",
                ct: ct);
            await AssertJsonErrorAsync(response, 400, "Invalid account selection payload.", payload, ct);
        }

        await using M365DashboardFixtureApp unregistered = await StartAppAsync(
            "github",
            brokers: [winrt, msal],
            modelsBody: ModelBody);
        using HttpResponseMessage missing = await SendAsync(
            unregistered.Client,
            HttpMethod.Post,
            "/dashboard/api/m365/account",
            """{"account":"first@example.test"}""",
            "application/json",
            ct: ct);
        await AssertJsonErrorAsync(missing, 404, "The M365 target is not registered.", "unregistered account", ct);
    }

    [Test]
    public async Task HostnameChangeUpdatesRouting(CancellationToken ct)
    {
        (FakeM365Broker winrt, FakeM365Broker msal) = NewBrokers();
        await using M365DashboardFixtureApp app = await StartAppAsync(
            "mixed",
            brokers: [winrt, msal],
            modelsBody: ModelBody,
            configJson: """{"m365":{"futureKey":{"keep":true}}}""");
        var runtime = app.Table.Runtimes["m365"];
        using (HttpResponseMessage conflict = await SendAsync(
            app.Client,
            HttpMethod.Post,
            "/dashboard/api/m365/hostname",
            """{"hostname":"a.localhost"}""",
            "application/json",
            ct: ct))
        {
            await AssertJsonErrorAsync(conflict, 409, "Hostname \"a.localhost\" already reaches account \"a\".", "hostname conflict", ct);
        }

        using HttpResponseMessage response = await SendAsync(
            app.Client,
            HttpMethod.Post,
            "/dashboard/api/m365/hostname",
            """{"hostname":"alt.localhost"}""",
            "application/json",
            ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        using JsonDocument document = await ReadJsonAsync(response, ct);
        await Assert.That(document.RootElement.GetProperty("hostname").GetString()).IsEqualTo("alt.localhost");
        JsonElement rows = document.RootElement.GetProperty("routing");
        await Assert.That(rows.EnumerateArray().Any(static row =>
            row.GetProperty("target").GetString() == "m365"
            && row.GetProperty("hostname").GetString() == "alt.localhost")).IsTrue();
        await Assert.That(ReferenceEquals(app.Table.Runtimes["m365"], runtime)).IsTrue();
        await Assert.That(app.Table.Routing!.Hostnames["alt.localhost"]).IsEqualTo("m365");
        await Assert.That(app.Table.Routing.Hostnames.ContainsKey("m365.localhost")).IsFalse();
        await Assert.That(app.Table.Routing.Hostnames["a.localhost"]).IsEqualTo("a");
        using JsonDocument config = await ReadConfigAsync(app, ct);
        await Assert.That(config.RootElement.GetProperty("accountRouting").GetProperty("hostnames").GetProperty("alt.localhost").GetString()).IsEqualTo("m365");
        await Assert.That(config.RootElement.GetProperty("m365").GetProperty("futureKey").GetProperty("keep").GetBoolean()).IsTrue();
    }

    [Test]
    public async Task HostnameInvalidPayload400(CancellationToken ct)
    {
        (FakeM365Broker winrt, FakeM365Broker msal) = NewBrokers();
        await using M365DashboardFixtureApp app = await StartAppAsync(
            "m365",
            brokers: [winrt, msal],
            modelsBody: ModelBody);
        string[] payloads =
        [
            "{}",
            """{"hostname":""}""",
            """{"hostname":1}""",
            """{"hostname":"alt.localhost","extra":1}""",
            "[]",
            "{bad",
            "",
        ];
        foreach (string payload in payloads)
        {
            using HttpResponseMessage response = await SendAsync(
                app.Client,
                HttpMethod.Post,
                "/dashboard/api/m365/hostname",
                payload,
                "application/json",
                ct: ct);
            await AssertJsonErrorAsync(response, 400, "Invalid hostname payload.", payload, ct);
        }

        using HttpResponseMessage invalidHostname = await SendAsync(
            app.Client,
            HttpMethod.Post,
            "/dashboard/api/m365/hostname",
            """{"hostname":"bad host"}""",
            "application/json",
            ct: ct);
        await AssertJsonErrorAsync(invalidHostname, 400, "Invalid account hostname.", "bad hostname", ct);
    }

    [Test]
    public async Task EndpointChangeRebuildsRuntimeAndCatalog(CancellationToken ct)
    {
        (FakeM365Broker winrt, FakeM365Broker msal) = NewBrokers();
        await using M365DashboardFixtureApp app = await StartAppAsync(
            "m365",
            brokers: [winrt, msal],
            modelsBody: ModelBody);
        var oldRuntime = app.Table.Runtimes["m365"];
        var oldTarget = (Target)oldRuntime.Bearer;
        int silentBefore = winrt.SilentCalls;
        using HttpResponseMessage response = await SendAsync(
            app.Client,
            HttpMethod.Post,
            "/dashboard/api/m365/endpoint",
            """{"endpoint":"https://df.loki.delve.office.com/api/v1/llmapi","endpoints":["https://custom.delve.office.com/api/v1/llmapi"]}""",
            "application/json",
            ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        using JsonDocument document = await ReadJsonAsync(response, ct);
        JsonElement state = document.RootElement;
        await Assert.That(state.GetProperty("registered").GetBoolean()).IsTrue();
        await Assert.That(state.GetProperty("endpoint").GetString()).IsEqualTo(SecondEndpoint);
        string[] endpoints = [.. state.GetProperty("endpoints").EnumerateArray().Select(static item => item.GetString()!)];
        await Assert.That(endpoints).Contains(CustomEndpoint);
        await Assert.That(endpoints.Distinct(StringComparer.Ordinal).Count()).IsEqualTo(endpoints.Length);
        await Assert.That(state.GetProperty("modelCount").GetInt32()).IsEqualTo(1);
        var newRuntime = app.Table.Runtimes["m365"];
        await Assert.That(ReferenceEquals(oldRuntime, newRuntime)).IsFalse();
        var newTarget = (Target)newRuntime.Bearer;
        await Assert.That(newTarget.Endpoint.AbsoluteUri).IsEqualTo(SecondEndpoint);
        await Assert.That(newTarget.Models is { Count: 1 }).IsTrue();
        await Assert.That(oldTarget.Endpoint.AbsoluteUri).IsEqualTo(DefaultEndpoint);
        await Assert.That(oldTarget.Models is { Count: 1 }).IsTrue();
        await Assert.That(winrt.SilentCalls).IsGreaterThan(silentBefore);
        await Assert.That(File.Exists(app.Paths.JournalPath)).IsFalse();
        using JsonDocument config = await ReadConfigAsync(app, ct);
        JsonElement m365 = config.RootElement.GetProperty("m365");
        await Assert.That(m365.GetProperty("endpoint").GetString()).IsEqualTo(SecondEndpoint);
        await Assert.That(m365.GetProperty("endpoints").EnumerateArray().Select(static item => item.GetString()).SequenceEqual([CustomEndpoint])).IsTrue();
    }

    [Test]
    public async Task EndpointInvalidPayload400(CancellationToken ct)
    {
        const string message =
            "Invalid M365 endpoint payload. Use an HTTPS URL on a Microsoft host without credentials, query, or fragment.";
        (FakeM365Broker winrt, FakeM365Broker msal) = NewBrokers();
        await using M365DashboardFixtureApp app = await StartAppAsync(
            "m365",
            brokers: [winrt, msal],
            modelsBody: ModelBody);
        var runtimeBefore = app.Table.Runtimes["m365"];
        string[] payloads =
        [
            "{}",
            """{"endpoint":1}""",
            """{"endpoint":"http://loki.delve.office.com/api/v1/llmapi"}""",
            """{"endpoint":"https://evil.example/api/v1/llmapi"}""",
            """{"endpoint":"https://user:pass@loki.delve.office.com/api/v1/llmapi"}""",
            """{"endpoint":"https://loki.delve.office.com/api/v1/llmapi?x=1"}""",
            """{"endpoint":"https://loki.delve.office.com/api/v1/llmapi#fragment"}""",
            """{"endpoint":"https://loki.delve.office.com/api/v1/llmapi","endpoints":"x"}""",
            """{"endpoint":"https://loki.delve.office.com/api/v1/llmapi","endpoints":["http://evil.example/api"]}""",
            """{"endpoint":"https://loki.delve.office.com/api/v1/llmapi","extra":1}""",
            "[]",
            "{bad",
            "",
        ];
        foreach (string payload in payloads)
        {
            using HttpResponseMessage response = await SendAsync(
                app.Client,
                HttpMethod.Post,
                "/dashboard/api/m365/endpoint",
                payload,
                "application/json",
                ct: ct);
            await AssertJsonErrorAsync(response, 400, message, payload, ct);
        }

        await Assert.That(ReferenceEquals(app.Table.Runtimes["m365"], runtimeBefore)).IsTrue();
        JsonElement state = await StateAsync(app, ct);
        await Assert.That(state.GetProperty("endpoint").GetString()).IsEqualTo(DefaultEndpoint);
    }

    [Test]
    public async Task ConfigureFailureRestoresSnapshotAndJournal(CancellationToken ct)
    {
        HostTestFileStore? store = null;
        (FakeM365Broker winrt, FakeM365Broker msal) = NewBrokers();
        await using M365DashboardFixtureApp app = await StartAppAsync(
            "m365",
            brokers: [winrt, msal],
            modelsBody: ModelBody,
            wrapStore: inner => store = new HostTestFileStore(inner));
        byte[] configBefore = await File.ReadAllBytesAsync(app.Paths.ConfigPath, ct);
        var runtimeBefore = app.Table.Runtimes["m365"];
        M365Config? snapshotBefore = app.Registry.CurrentM365Config;
        bool failed = false;
        store!.DeleteFailure = path =>
        {
            if (!failed && path == app.Paths.JournalPath)
            {
                failed = true;
                return new IOException("journal delete failed");
            }

            return null;
        };
        using HttpResponseMessage response = await SendAsync(
            app.Client,
            HttpMethod.Post,
            "/dashboard/api/m365/endpoint",
            """{"endpoint":"https://custom.delve.office.com/api/v1/llmapi"}""",
            "application/json",
            ct: ct);
        await AssertJsonErrorAsync(response, 500, "Could not update the M365 target.", "configure failure", ct);
        await Assert.That(File.Exists(app.Paths.JournalPath)).IsFalse();
        await Assert.That((await File.ReadAllBytesAsync(app.Paths.ConfigPath, ct)).AsSpan().SequenceEqual(configBefore)).IsTrue();
        await Assert.That(ReferenceEquals(app.Table.Runtimes["m365"], runtimeBefore)).IsTrue();
        await Assert.That(ReferenceEquals(app.Registry.CurrentM365Config, snapshotBefore)).IsTrue();
    }

    [Test]
    public async Task RemoveFailureReportsCouldNotRemoveMessage(CancellationToken ct)
    {
        HostTestFileStore? store = null;
        (FakeM365Broker winrt, FakeM365Broker msal) = NewBrokers();
        await using M365DashboardFixtureApp app = await StartAppAsync(
            "mixed",
            brokers: [winrt, msal],
            modelsBody: ModelBody,
            wrapStore: inner => store = new HostTestFileStore(inner));
        byte[] configBefore = await File.ReadAllBytesAsync(app.Paths.ConfigPath, ct);
        byte[] credentialsBefore = await File.ReadAllBytesAsync(app.Paths.CredentialsPath, ct);
        var runtimeBefore = app.Table.Runtimes["m365"];
        bool failed = false;
        store!.WriteFailure = path =>
        {
            if (!failed && path == app.Paths.ConfigPath)
            {
                failed = true;
                return new IOException("config write failed");
            }

            return null;
        };
        using HttpResponseMessage response = await SendAsync(
            app.Client,
            HttpMethod.Delete,
            "/dashboard/api/accounts/m365",
            ct: ct);
        await AssertJsonErrorAsync(response, 500, "Could not remove the M365 target.", "remove failure", ct);
        await Assert.That(File.Exists(app.Paths.JournalPath)).IsFalse();
        await Assert.That((await File.ReadAllBytesAsync(app.Paths.ConfigPath, ct)).AsSpan().SequenceEqual(configBefore)).IsTrue();
        await Assert.That((await File.ReadAllBytesAsync(app.Paths.CredentialsPath, ct)).AsSpan().SequenceEqual(credentialsBefore)).IsTrue();
        await Assert.That(ReferenceEquals(app.Table.Runtimes["m365"], runtimeBefore)).IsTrue();
    }

    [Test]
    public async Task RemoveViaAccountsRouteRejectsOnlyAndDefaultTargets(CancellationToken ct)
    {
        (FakeM365Broker winrt, FakeM365Broker msal) = NewBrokers();
        await using (M365DashboardFixtureApp only = await StartAppAsync(
            "m365",
            brokers: [winrt, msal],
            modelsBody: ModelBody))
        {
            using HttpResponseMessage refused = await SendAsync(
                only.Client,
                HttpMethod.Delete,
                "/dashboard/api/accounts/m365",
                ct: ct);
            await AssertJsonErrorAsync(
                refused,
                409,
                "The M365 target is the only target and cannot be removed.",
                "only target",
                ct);
        }

        await using M365DashboardFixtureApp app = await StartAppAsync(
            "mixed",
            brokers: [winrt, msal],
            modelsBody: ModelBody);
        using (HttpResponseMessage makeDefault = await SendAsync(
            app.Client,
            HttpMethod.Post,
            "/dashboard/api/accounts/default",
            """{"accountName":"m365"}""",
            "application/json",
            ct: ct))
        {
            await Assert.That((int)makeDefault.StatusCode).IsEqualTo(200);
        }

        using (HttpResponseMessage refused = await SendAsync(
            app.Client,
            HttpMethod.Delete,
            "/dashboard/api/accounts/m365",
            ct: ct))
        {
            await AssertJsonErrorAsync(
                refused,
                409,
                "Choose another default target before removing the M365 target.",
                "default target",
                ct);
        }

        using (HttpResponseMessage restoreDefault = await SendAsync(
            app.Client,
            HttpMethod.Post,
            "/dashboard/api/accounts/default",
            """{"accountName":"a"}""",
            "application/json",
            ct: ct))
        {
            await Assert.That((int)restoreDefault.StatusCode).IsEqualTo(200);
        }

        byte[] credentialsBefore = await File.ReadAllBytesAsync(app.Paths.CredentialsPath, ct);
        using (HttpResponseMessage removed = await SendAsync(
            app.Client,
            HttpMethod.Delete,
            "/dashboard/api/accounts/m365",
            ct: ct))
        {
            await Assert.That((int)removed.StatusCode).IsEqualTo(200);
            await AssertBaseHeadersAsync(removed);
            using JsonDocument document = await ReadJsonAsync(removed, ct);
            await Assert.That(document.RootElement.GetProperty("defaultAccount").GetString()).IsEqualTo("a");
            await Assert.That(document.RootElement.GetProperty("baseHostname").GetString()).IsEqualTo("localhost");
            await Assert.That(document.RootElement.GetProperty("routingEnabled").GetBoolean()).IsTrue();
        }

        await Assert.That(app.Table.Runtimes.ContainsKey("m365")).IsFalse();
        await Assert.That(app.Table.Routing!.Hostnames.ContainsKey("m365.localhost")).IsFalse();
        await Assert.That(File.Exists(app.Paths.JournalPath)).IsFalse();
        await Assert.That((await File.ReadAllBytesAsync(app.Paths.CredentialsPath, ct)).AsSpan().SequenceEqual(credentialsBefore)).IsTrue();
        using (HttpResponseMessage missing = await SendAsync(
            app.Client,
            HttpMethod.Delete,
            "/dashboard/api/accounts/m365",
            ct: ct))
        {
            await AssertJsonErrorAsync(missing, 404, "The M365 target is not registered.", "already removed", ct);
        }

        using (HttpResponseMessage saved = await SendAsync(
            app.Client,
            HttpMethod.Post,
            "/dashboard/api/m365/endpoint",
            """{"endpoint":"https://df.loki.delve.office.com/api/v1/llmapi"}""",
            "application/json",
            ct: ct))
        {
            await Assert.That((int)saved.StatusCode).IsEqualTo(200);
            using JsonDocument document = await ReadJsonAsync(saved, ct);
            await Assert.That(document.RootElement.GetProperty("registered").GetBoolean()).IsFalse();
            await Assert.That(document.RootElement.GetProperty("endpoint").GetString()).IsEqualTo(SecondEndpoint);
        }

        await Assert.That(app.Table.Runtimes.ContainsKey("m365")).IsFalse();
        using JsonDocument configAfter = await ReadConfigAsync(app, ct);
        await Assert.That(configAfter.RootElement.GetProperty("m365").GetProperty("endpoint").GetString()).IsEqualTo(SecondEndpoint);
    }

    [Test]
    public async Task M365OverviewQuotaIsNotApplicable(CancellationToken ct)
    {
        (FakeM365Broker winrt, FakeM365Broker msal) = NewBrokers();
        await using M365DashboardFixtureApp app = await StartAppAsync(
            "m365",
            brokers: [winrt, msal],
            modelsBody: ModelBody);
        using HttpResponseMessage response = await SendAsync(app.Client, HttpMethod.Get, "/dashboard/api/overview", ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await AssertBaseHeadersAsync(response);
        await AssertNoTokenAsync(response, "overview");
        using JsonDocument document = await ReadJsonAsync(response, ct);
        JsonElement root = document.RootElement;
        await Assert.That(root.GetProperty("status").GetString()).IsEqualTo("ok");
        JsonElement auth = root.GetProperty("auth");
        await Assert.That(auth.GetProperty("upstream").GetString()).IsEqualTo("m365");
        await Assert.That(auth.GetProperty("identity").GetString()).IsEqualTo(FakeM365Broker.First.Username);
        await Assert.That(auth.GetProperty("github").GetProperty("status").GetString()).IsEqualTo("not_applicable");
        await Assert.That(auth.GetProperty("copilot").GetProperty("status").GetString()).IsEqualTo("ok");
        await Assert.That(auth.GetProperty("copilot").GetProperty("modelsLoaded").GetBoolean()).IsTrue();
        await Assert.That(auth.GetProperty("copilot").GetProperty("expiresAt").GetString()).IsNotNull();
        await Assert.That(root.GetProperty("quota").GetProperty("status").GetString()).IsEqualTo("not_applicable");
        await Assert.That(auth.GetProperty("accounts").GetProperty("currentAccount").GetString()).IsEqualTo("m365");
        await Assert.That(auth.GetProperty("accounts").GetProperty("defaultAccount").GetString()).IsEqualTo("m365");
        await Assert.That(auth.GetProperty("accounts").GetProperty("totalAccounts").GetInt32()).IsEqualTo(1);
    }

    [Test]
    public async Task M365OverviewUnavailableTargetDegradesCopilotHealth(CancellationToken ct)
    {
        (FakeM365Broker winrt, FakeM365Broker msal) = NewBrokers();
        await using M365DashboardFixtureApp app = await StartAppAsync(
            "m365",
            brokers: [winrt, msal],
            modelsBody: ModelBody);
        app.Table.Runtimes["m365"].M365!.MarkUnavailable("broker offline");
        using HttpResponseMessage response = await SendAsync(app.Client, HttpMethod.Get, "/dashboard/api/overview", ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        using JsonDocument document = await ReadJsonAsync(response, ct);
        JsonElement root = document.RootElement;
        await Assert.That(root.GetProperty("status").GetString()).IsEqualTo("degraded");
        await Assert.That(root.GetProperty("auth").GetProperty("copilot").GetProperty("status").GetString()).IsEqualTo("degraded");
        await Assert.That(root.GetProperty("auth").GetProperty("github").GetProperty("status").GetString()).IsEqualTo("not_applicable");
        await Assert.That(root.GetProperty("quota").GetProperty("status").GetString()).IsEqualTo("not_applicable");
        JsonElement state = await StateAsync(app, ct);
        await Assert.That(state.GetProperty("availability").GetProperty("status").GetString()).IsEqualTo("unavailable");
        await Assert.That(state.GetProperty("availability").GetProperty("cause").GetString()).IsEqualTo("broker offline");
    }

    [Test]
    public async Task RefreshReportsM365GithubAndQuotaNotApplicable(CancellationToken ct)
    {
        var identityRefresher = new DashboardIdentityRefresherStub();
        (FakeM365Broker winrt, FakeM365Broker msal) = NewBrokers();
        await using M365DashboardFixtureApp app = await StartAppAsync(
            "m365",
            brokers: [winrt, msal],
            modelsBody: ModelBody,
            identityRefresher: identityRefresher);
        using HttpResponseMessage response = await SendAsync(
            app.Client,
            HttpMethod.Post,
            "/dashboard/api/refresh",
            ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await AssertBaseHeadersAsync(response);
        using JsonDocument document = await ReadJsonAsync(response, ct);
        JsonElement root = document.RootElement;
        await Assert.That(root.GetProperty("status").GetString()).IsEqualTo("ok");
        JsonElement accounts = root.GetProperty("accounts");
        await Assert.That(accounts.GetArrayLength()).IsEqualTo(1);
        JsonElement row = accounts[0];
        await Assert.That(row.GetProperty("name").GetString()).IsEqualTo("m365");
        await Assert.That(row.GetProperty("github").GetProperty("status").GetString()).IsEqualTo("not_applicable");
        await Assert.That(row.GetProperty("quota").GetProperty("status").GetString()).IsEqualTo("not_applicable");
        await Assert.That(row.GetProperty("models").GetProperty("status").GetString()).IsEqualTo("ok");
        await Assert.That(identityRefresher.Calls).IsEqualTo(0);
    }

    [Test]
    public async Task AccountsRowProjectsM365UpstreamIdentityAndTenant(CancellationToken ct)
    {
        var account = new M365BrokerAccount("nohome", "user@example.test", "");
        (FakeM365Broker winrt, FakeM365Broker msal) = NewBrokers(accounts: [account]);
        await using (M365DashboardFixtureApp app = await StartAppAsync(
            "m365",
            brokers: [winrt, msal],
            modelsBody: ModelBody))
        {
            using HttpResponseMessage response = await SendAsync(
                app.Client,
                HttpMethod.Get,
                "/dashboard/api/accounts",
                ct: ct);
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
            await AssertBaseHeadersAsync(response);
            using JsonDocument document = await ReadJsonAsync(response, ct);
            JsonElement rows = document.RootElement.GetProperty("accounts");
            await Assert.That(rows.GetArrayLength()).IsEqualTo(1);
            JsonElement row = rows[0];
            await Assert.That(row.GetProperty("name").GetString()).IsEqualTo("m365");
            await Assert.That(row.GetProperty("hostname").GetString()).IsEqualTo("m365.localhost");
            await Assert.That(row.GetProperty("isDefault").GetBoolean()).IsTrue();
            await Assert.That(row.GetProperty("upstream").GetString()).IsEqualTo("m365");
            await Assert.That(row.GetProperty("identity").GetString()).IsEqualTo("user@example.test");
            await Assert.That(row.GetProperty("tenant").GetString()).IsEqualTo("Microsoft 365");
            await Assert.That(row.GetProperty("github").GetProperty("status").GetString()).IsEqualTo("not_applicable");
            await Assert.That(row.GetProperty("quota").GetProperty("status").GetString()).IsEqualTo("not_applicable");
        }

        var anonymous = new M365BrokerAccount("nohome", "", "");
        (FakeM365Broker winrt2, FakeM365Broker msal2) = NewBrokers(accounts: [anonymous]);
        await using M365DashboardFixtureApp second = await StartAppAsync(
            "m365",
            brokers: [winrt2, msal2],
            modelsBody: ModelBody);
        using HttpResponseMessage anonymousResponse = await SendAsync(
            second.Client,
            HttpMethod.Get,
            "/dashboard/api/accounts",
            ct: ct);
        using JsonDocument anonymousDocument = await ReadJsonAsync(anonymousResponse, ct);
        JsonElement anonymousRow = anonymousDocument.RootElement.GetProperty("accounts")[0];
        await Assert.That(anonymousRow.TryGetProperty("identity", out _)).IsFalse();
        await Assert.That(anonymousRow.GetProperty("tenant").GetString()).IsEqualTo("Microsoft 365");
    }

    [Test]
    public async Task ModelsTargetAndTargetsReportUpstreamM365(CancellationToken ct)
    {
        (FakeM365Broker winrt, FakeM365Broker msal) = NewBrokers();
        await using M365DashboardFixtureApp app = await StartAppAsync(
            "mixed",
            brokers: [winrt, msal],
            modelsBody: ModelBody);
        using (HttpResponseMessage m365Response = await SendAsync(
            app.Client,
            HttpMethod.Get,
            "/dashboard/api/models?target=m365",
            ct: ct))
        {
            await Assert.That((int)m365Response.StatusCode).IsEqualTo(200);
            using JsonDocument document = await ReadJsonAsync(m365Response, ct);
            JsonElement root = document.RootElement;
            await Assert.That(root.GetProperty("target").GetProperty("name").GetString()).IsEqualTo("m365");
            await Assert.That(root.GetProperty("target").GetProperty("hostname").GetString()).IsEqualTo("m365.localhost");
            await Assert.That(root.GetProperty("target").GetProperty("upstream").GetString()).IsEqualTo("m365");
            await Assert.That(root.GetProperty("target").GetProperty("current").GetBoolean()).IsFalse();
            JsonElement targets = root.GetProperty("targets");
            await Assert.That(targets.EnumerateArray().Any(static row =>
                row.GetProperty("name").GetString() == "m365"
                && row.GetProperty("upstream").GetString() == "m365")).IsTrue();
            await Assert.That(targets.EnumerateArray().Any(static row =>
                row.GetProperty("name").GetString() == "a"
                && row.GetProperty("upstream").GetString() == "github")).IsTrue();
            await Assert.That(root.GetProperty("models")[0].GetProperty("id").GetString()).IsEqualTo("claude-opus-5.5");
        }

        using HttpResponseMessage githubResponse = await SendAsync(
            app.Client,
            HttpMethod.Get,
            "/dashboard/api/models?target=a",
            ct: ct);
        await Assert.That((int)githubResponse.StatusCode).IsEqualTo(200);
        using JsonDocument githubDocument = await ReadJsonAsync(githubResponse, ct);
        await Assert.That(githubDocument.RootElement.GetProperty("target").GetProperty("upstream").GetString()).IsEqualTo("github");
        await Assert.That(githubDocument.RootElement.GetProperty("target").GetProperty("current").GetBoolean()).IsTrue();
    }

    [Test]
    public async Task OverviewAuthReportsM365UpstreamAndIdentity(CancellationToken ct)
    {
        var account = new M365BrokerAccount("nohome", "", "");
        (FakeM365Broker winrt, FakeM365Broker msal) = NewBrokers(accounts: [account]);
        await using M365DashboardFixtureApp app = await StartAppAsync(
            "m365",
            brokers: [winrt, msal],
            modelsBody: ModelBody,
            m365Options: new M365BrokerOptions(["winrt", "msal"], Account: "nohome", Upn: "upn@example.test"));
        using HttpResponseMessage response = await SendAsync(app.Client, HttpMethod.Get, "/dashboard/api/overview", ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await AssertBaseHeadersAsync(response);
        using JsonDocument document = await ReadJsonAsync(response, ct);
        JsonElement auth = document.RootElement.GetProperty("auth");
        await Assert.That(auth.GetProperty("upstream").GetString()).IsEqualTo("m365");
        await Assert.That(auth.GetProperty("identity").GetString()).IsEqualTo("upn@example.test");
        await Assert.That(auth.GetProperty("github").GetProperty("status").GetString()).IsEqualTo("not_applicable");
        await Assert.That(auth.GetProperty("copilot").GetProperty("status").GetString()).IsEqualTo("ok");
        await Assert.That(document.RootElement.GetProperty("quota").GetProperty("status").GetString()).IsEqualTo("not_applicable");
    }

    [Test]
    public async Task DefaultViaAccountsRouteSetsM365Target(CancellationToken ct)
    {
        (FakeM365Broker winrt, FakeM365Broker msal) = NewBrokers();
        await using M365DashboardFixtureApp app = await StartAppAsync(
            "mixed",
            brokers: [winrt, msal],
            modelsBody: ModelBody);
        await Assert.That(app.Registry.GetRoutingSummary().DefaultAccount).IsEqualTo("a");
        using HttpResponseMessage response = await SendAsync(
            app.Client,
            HttpMethod.Post,
            "/dashboard/api/accounts/default",
            """{"accountName":"m365"}""",
            "application/json",
            ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await AssertBaseHeadersAsync(response);
        using JsonDocument document = await ReadJsonAsync(response, ct);
        await Assert.That(document.RootElement.GetProperty("defaultAccount").GetString()).IsEqualTo("m365");
        await Assert.That(document.RootElement.GetProperty("baseHostname").GetString()).IsEqualTo("localhost");
        await Assert.That(document.RootElement.GetProperty("routingEnabled").GetBoolean()).IsTrue();
        await Assert.That(app.Registry.GetRoutingSummary().DefaultAccount).IsEqualTo("m365");
        await Assert.That(app.Table.DefaultRuntime.Name).IsEqualTo("m365");
        await Assert.That(File.Exists(app.Paths.JournalPath)).IsFalse();
        JsonElement state = await StateAsync(app, ct);
        JsonElement routing = state.GetProperty("routing");
        await Assert.That(routing.EnumerateArray().Any(static row =>
            row.GetProperty("target").GetString() == "m365"
            && row.GetProperty("isDefault").GetBoolean()
            && row.GetProperty("kind").GetString() == "m365")).IsTrue();
        await Assert.That(routing.EnumerateArray().Any(static row =>
            row.GetProperty("target").GetString() == "a"
            && !row.GetProperty("isDefault").GetBoolean()
            && row.GetProperty("kind").GetString() == "github")).IsTrue();
        using JsonDocument config = await ReadConfigAsync(app, ct);
        await Assert.That(config.RootElement.GetProperty("accountRouting").GetProperty("defaultAccount").GetString()).IsEqualTo("m365");
    }
}
