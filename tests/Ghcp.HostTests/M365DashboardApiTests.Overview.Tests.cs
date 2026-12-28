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

public sealed partial class M365DashboardApiTests
{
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
