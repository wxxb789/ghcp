using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghcp.Features.AccountRegistry;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.DashboardAccounts;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.GitHubTokenStore;
using Ghcp.MockUpstream;
using Ghcp.Platform;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed class DashboardAccountApiTests
{
    private const string Host = "base.localhost";

    private const string ForbiddenBody =
        """{"error":{"message":"Dashboard access is restricted to the local machine.","type":"invalid_request_error"}}""";

    private const string UnavailableMessage = "Account management is unavailable for this process configuration.";

    private static IReadOnlyList<MockAccount> Accounts() =>
    [
        RoutedHostApp.Account("a"),
        RoutedHostApp.Account("b"),
    ];

    private static MockAccount WorkAccount() => new()
    {
        Name = "work",
        GitHubToken = MockCredentials.DeviceFlowGitHubToken,
        CopilotToken = "mock-copilot-work",
        ModelsBody = RoutedHostApp.Catalog("model-work"),
    };

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        string? body = null,
        string? contentType = "application/json",
        string? host = Host,
        string? origin = null,
        CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(method, "http://localhost" + path);
        if (host is not null)
        {
            request.Headers.TryAddWithoutValidation("Host", host);
        }

        if (origin is not null)
        {
            request.Headers.TryAddWithoutValidation("Origin", origin);
        }

        if (body is not null)
        {
            var content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
            if (contentType is not null)
            {
                content.Headers.TryAddWithoutValidation("Content-Type", contentType);
            }

            request.Content = content;
        }

        return await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct);
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken ct) =>
        JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));

    private static async Task AssertBaseHeadersAsync(HttpResponseMessage response)
    {
        await Assert.That(Header(response, "cache-control")).IsEqualTo("no-store");
        await Assert.That(Header(response, "cross-origin-resource-policy")).IsEqualTo("same-origin");
        await Assert.That(Header(response, "referrer-policy")).IsEqualTo("no-referrer");
        await Assert.That(Header(response, "x-content-type-options")).IsEqualTo("nosniff");
        await Assert.That(Header(response, "x-frame-options")).IsEqualTo("DENY");
    }

    private static string Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out IEnumerable<string>? values)
            ? string.Join(",", values)
            : response.Content.Headers.TryGetValues(name, out IEnumerable<string>? contentValues)
                ? string.Join(",", contentValues)
                : string.Empty;

    private static async Task AssertErrorAsync(
        HttpResponseMessage response,
        int expectedStatus,
        string expectedMessage,
        string because)
    {
        await Assert.That((int)response.StatusCode).IsEqualTo(expectedStatus).Because(because);
        await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo("application/json").Because(because);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync());
        JsonElement error = document.RootElement.GetProperty("error");
        await Assert.That(error.GetProperty("message").GetString()).IsEqualTo(expectedMessage).Because(because);
        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("invalid_request_error").Because(because);
        await AssertBaseHeadersAsync(response);
    }

    private static async Task<string> AuthenticationIdAsync(HttpResponseMessage response, CancellationToken ct)
    {
        using JsonDocument document = await ReadJsonAsync(response, ct);
        return document.RootElement.GetProperty("authentication").GetProperty("id").GetString()!;
    }

    private static async Task<AccountAuthenticationSession> WaitForSessionAsync(
        RoutedHostApp app,
        string id,
        CancellationToken ct) =>
        await app.Services.GetRequiredService<AccountAuthenticationOrchestrator>()
            .WaitForAuthenticationAsync(id, ct);

    private static HostTestFileStore CreateWrappedStore(string directory)
    {
        var environment = new TestHostEnvironment(
            directory,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["GHCP_HOME"] = directory });
        var services = new ServiceCollection();
        PlatformRegistration.AddGhcpPlatform(services, environment, TimeProvider.System);
        using ServiceProvider provider = services.BuildServiceProvider();
        return new HostTestFileStore(provider.GetRequiredService<IOwnerOnlyFileStore>());
    }

    [Test]
    public async Task AddAccountReturns202PendingThenSucceededPersistsAndPublishes(CancellationToken ct)
    {
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(
            Accounts(),
            extraMockAccounts: [WorkAccount()],
            deviceScript: "token");
        using HttpResponseMessage response = await SendAsync(
            app.Client,
            HttpMethod.Post,
            "/dashboard/api/accounts",
            """{"accountName":"work","hostname":"work.localhost"}""",
            ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(202);
        await AssertBaseHeadersAsync(response);
        using JsonDocument accepted = await ReadJsonAsync(response, ct);
        JsonElement authentication = accepted.RootElement.GetProperty("authentication");
        await Assert.That(authentication.GetProperty("state").GetString()).IsEqualTo("pending");
        await Assert.That(authentication.GetProperty("accountName").GetString()).IsEqualTo("work");
        await Assert.That(authentication.GetProperty("hostname").GetString()).IsEqualTo("work.localhost");
        JsonElement authorization = authentication.GetProperty("authorization");
        await Assert.That(authorization.GetProperty("userCode").GetString()).IsNotEqualTo(string.Empty);
        await Assert.That(authorization.GetProperty("verificationUri").GetString()).IsNotEqualTo(string.Empty);
        await Assert.That(authorization.GetProperty("pollIntervalSeconds").GetInt32()).IsGreaterThan(0);
        await Assert.That(authorization.GetProperty("expiresAt").GetString()).IsNotEqualTo(string.Empty);
        string id = authentication.GetProperty("id").GetString()!;
        AccountAuthenticationSession settled = await WaitForSessionAsync(app, id, ct);
        await Assert.That(settled.State).IsEqualTo("succeeded");

        using HttpResponseMessage listed = await SendAsync(app.Client, HttpMethod.Get, "/dashboard/api/accounts", ct: ct);
        await Assert.That((int)listed.StatusCode).IsEqualTo(200);
        await AssertBaseHeadersAsync(listed);
        using JsonDocument accounts = await ReadJsonAsync(listed, ct);
        await Assert.That(accounts.RootElement.GetProperty("baseHostname").GetString()).IsEqualTo("base.localhost");
        await Assert.That(accounts.RootElement.GetProperty("defaultAccount").GetString()).IsEqualTo("a");
        await Assert.That(accounts.RootElement.GetProperty("routingEnabled").GetBoolean()).IsTrue();
        JsonElement rows = accounts.RootElement.GetProperty("accounts");
        await Assert.That(rows.GetArrayLength()).IsEqualTo(3);
        await Assert.That(rows.EnumerateArray().Select(static row => row.GetProperty("name").GetString()).SequenceEqual(["a", "b", "work"]))
            .IsTrue();
        await Assert.That(app.Table.Routing!.Hostnames["work.localhost"]).IsEqualTo("work");
        await Assert.That(ReferenceEquals(app.Table.Runtimes["work"].Catalog, app.Table.Runtimes["work"].Catalog)).IsTrue();
        GitHubCredentialSnapshot? snapshot = await AccountMigrationStartFixture.ReadCredentialsAsync(app.CaptureDirectory, ct);
        await Assert.That(snapshot!.Accounts.ContainsKey("work")).IsTrue();
        await Assert.That(snapshot.Accounts["work"].GitHubToken).IsEqualTo(MockCredentials.DeviceFlowGitHubToken);
        await Assert.That(File.Exists(AccountMigrationStartFixture.JournalPath(app.CaptureDirectory))).IsFalse();
    }

    [Test]
    public async Task AddAccountInvalidPayloadIs400(CancellationToken ct)
    {
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(Accounts());
        foreach (string payload in new[]
        {
            """{"accountName":"work"}""",
            """{"hostname":"work.localhost"}""",
            """{"accountName":"work","hostname":"work.localhost","extra":1}""",
            """{"accountName":1,"hostname":"work.localhost"}""",
            """{"accountName":"work","hostname":null}""",
            "[]",
            "{bad",
        })
        {
            using HttpResponseMessage response = await SendAsync(
                app.Client,
                HttpMethod.Post,
                "/dashboard/api/accounts",
                payload,
                ct: ct);
            await AssertErrorAsync(response, 400, "Invalid account authentication request.", payload);
        }

        using HttpResponseMessage unknown = await SendAsync(
            app.Client,
            HttpMethod.Post,
            "/dashboard/api/accounts/bootstrap",
            """{"hostname":"x.localhost","extra":true}""",
            ct: ct);
        await AssertErrorAsync(unknown, 400, "Invalid account routing bootstrap request.", "bootstrap unknown key");
        using HttpResponseMessage invalidDefault = await SendAsync(
            app.Client,
            HttpMethod.Post,
            "/dashboard/api/accounts/default",
            """{"accountName":5}""",
            ct: ct);
        await AssertErrorAsync(invalidDefault, 400, "Invalid default account request.", "default number");
    }

    [Test]
    public async Task AddAccountRoutingDisabledIs409(CancellationToken ct)
    {
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(
            Accounts(),
            registryRoutingEnabled: false);
        using HttpResponseMessage response = await SendAsync(
            app.Client,
            HttpMethod.Post,
            "/dashboard/api/accounts",
            """{"accountName":"work","hostname":"work.localhost"}""",
            ct: ct);
        await AssertErrorAsync(
            response,
            409,
            "Enable named-account routing before adding another account.",
            "routing disabled");
    }

    [Test]
    public async Task AddAccountDuplicateAccountIs409(CancellationToken ct)
    {
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(Accounts());
        using HttpResponseMessage response = await SendAsync(
            app.Client,
            HttpMethod.Post,
            "/dashboard/api/accounts",
            """{"accountName":"a","hostname":"work.localhost"}""",
            ct: ct);
        await AssertErrorAsync(
            response,
            409,
            "Account \"a\" already exists or is being authenticated.",
            "duplicate account");
    }

    [Test]
    public async Task AddAccountDuplicateHostnameIs409(CancellationToken ct)
    {
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(Accounts());
        using HttpResponseMessage response = await SendAsync(
            app.Client,
            HttpMethod.Post,
            "/dashboard/api/accounts",
            """{"accountName":"work","hostname":"b.localhost"}""",
            ct: ct);
        await AssertErrorAsync(
            response,
            409,
            "Hostname \"b.localhost\" is already configured or reserved.",
            "duplicate hostname");
    }

    [Test]
    public async Task AddAccountReservedBaseInvalidValidationErrors(CancellationToken ct)
    {
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(Accounts());
        (string Payload, int Status, string Message)[] cases =
        [
            ("""{"accountName":"m365","hostname":"m365.localhost"}""", 409,
                "The account name \"m365\" is reserved for the Microsoft 365 gateway."),
            ("""{"accountName":"work","hostname":"base.localhost"}""", 400,
                "A dedicated account hostname must differ from the base hostname."),
            ("""{"accountName":"bad name","hostname":"work.localhost"}""", 400, "Invalid account name."),
            ("""{"accountName":"work","hostname":"127.0.0.1"}""", 400, "Invalid account hostname."),
            ("""{"accountName":"work","hostname":"work.localhost","gheDomain":"company.example.com"}""", 400,
                "Invalid GHE tenant."),
        ];
        foreach ((string payload, int status, string message) in cases)
        {
            using HttpResponseMessage response = await SendAsync(
                app.Client,
                HttpMethod.Post,
                "/dashboard/api/accounts",
                payload,
                ct: ct);
            await AssertErrorAsync(response, status, message, payload);
        }
    }

    [Test]
    public async Task AddAccountAuthFailureAndConflictExposed(CancellationToken ct)
    {
        await using (RoutedHostApp failedApp = await RoutedHostApp.StartAsync(
            Accounts(),
            extraMockAccounts: [WorkAccount()],
            deviceScript: "denied"))
        {
            using HttpResponseMessage accepted = await SendAsync(
                failedApp.Client,
                HttpMethod.Post,
                "/dashboard/api/accounts",
                """{"accountName":"work","hostname":"work.localhost"}""",
                ct: ct);
            await Assert.That((int)accepted.StatusCode).IsEqualTo(202);
            string id = await AuthenticationIdAsync(accepted, ct);
            AccountAuthenticationSession failed = await WaitForSessionAsync(failedApp, id, ct);
            await Assert.That(failed.State).IsEqualTo("failed");
            await Assert.That(failed.Message).IsEqualTo("Account authentication failed.");
            using HttpResponseMessage polled = await SendAsync(
                failedApp.Client,
                HttpMethod.Get,
                "/dashboard/api/account-auth/" + id,
                ct: ct);
            await Assert.That((int)polled.StatusCode).IsEqualTo(200);
            using JsonDocument document = await ReadJsonAsync(polled, ct);
            JsonElement auth = document.RootElement.GetProperty("authentication");
            await Assert.That(auth.GetProperty("state").GetString()).IsEqualTo("failed");
            await Assert.That(auth.GetProperty("message").GetString()).IsEqualTo("Account authentication failed.");
        }

        await using RoutedHostApp conflictApp = await RoutedHostApp.StartAsync(
            Accounts(),
            extraMockAccounts: [WorkAccount()],
            deviceScript: "token");
        string configPath = Path.Combine(conflictApp.CaptureDirectory, "config.json");
        JsonObject config = JsonNode.Parse(await File.ReadAllTextAsync(configPath, ct))!.AsObject();
        config["accountRouting"]!["hostnames"]!["work.localhost"] = "b";
        await File.WriteAllTextAsync(configPath, config.ToJsonString(), ct);
        using HttpResponseMessage conflictAccepted = await SendAsync(
            conflictApp.Client,
            HttpMethod.Post,
            "/dashboard/api/accounts",
            """{"accountName":"work","hostname":"work.localhost"}""",
            ct: ct);
        await Assert.That((int)conflictAccepted.StatusCode).IsEqualTo(202);
        string conflictId = await AuthenticationIdAsync(conflictAccepted, ct);
        AccountAuthenticationSession conflict = await WaitForSessionAsync(conflictApp, conflictId, ct);
        await Assert.That(conflict.State).IsEqualTo("failed");
        await Assert.That(conflict.Message).IsEqualTo(AccountRegistry.RoutingConflictMessage);
    }

    [Test]
    public async Task AddAccountFlowStartFailureIs502ReleasesReservations(CancellationToken ct)
    {
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(
            Accounts(),
            extraMockAccounts: [WorkAccount()],
            deviceScript: "token");
        app.Mock.Control.SetScript(
            MockEndpointMap.DeviceCodePath,
            new MockScriptStep(Status: 500, Body: """{"error":"boom"}"""));
        using (HttpResponseMessage failed = await SendAsync(
            app.Client,
            HttpMethod.Post,
            "/dashboard/api/accounts",
            """{"accountName":"work","hostname":"work.localhost"}""",
            ct: ct))
        {
            await AssertErrorAsync(failed, 502, "Could not start account authentication.", "flow start failure");
        }

        app.Mock.Control.SetScript(MockEndpointMap.DeviceCodePath);
        using HttpResponseMessage retry = await SendAsync(
            app.Client,
            HttpMethod.Post,
            "/dashboard/api/accounts",
            """{"accountName":"work","hostname":"work.localhost"}""",
            ct: ct);
        await Assert.That((int)retry.StatusCode).IsEqualTo(202);
        string id = await AuthenticationIdAsync(retry, ct);
        AccountAuthenticationSession settled = await WaitForSessionAsync(app, id, ct);
        await Assert.That(settled.State).IsEqualTo("succeeded");
    }

    [Test]
    public async Task AccountAuthUnknown404AndPendingSucceededFailedVisible(CancellationToken ct)
    {
        await using (RoutedHostApp pendingApp = await RoutedHostApp.StartAsync(
            Accounts(),
            extraMockAccounts: [WorkAccount()],
            deviceScript: "pending"))
        {
            using HttpResponseMessage accepted = await SendAsync(
                pendingApp.Client,
                HttpMethod.Post,
                "/dashboard/api/accounts",
                """{"accountName":"work","hostname":"work.localhost"}""",
                ct: ct);
            await Assert.That((int)accepted.StatusCode).IsEqualTo(202);
            string id = await AuthenticationIdAsync(accepted, ct);
            using HttpResponseMessage unknown = await SendAsync(
                pendingApp.Client,
                HttpMethod.Get,
                "/dashboard/api/account-auth/unknown",
                ct: ct);
            await AssertErrorAsync(
                unknown,
                404,
                "Account authentication session was not found.",
                "unknown session");
            using HttpResponseMessage pending = await SendAsync(
                pendingApp.Client,
                HttpMethod.Get,
                "/dashboard/api/account-auth/" + id,
                ct: ct);
            await Assert.That((int)pending.StatusCode).IsEqualTo(200);
            using JsonDocument document = await ReadJsonAsync(pending, ct);
            await Assert.That(document.RootElement.GetProperty("authentication").GetProperty("state").GetString())
                .IsEqualTo("pending");
        }

        await using (RoutedHostApp succeededApp = await RoutedHostApp.StartAsync(
            Accounts(),
            extraMockAccounts: [WorkAccount()],
            deviceScript: "token"))
        {
            using HttpResponseMessage accepted = await SendAsync(
                succeededApp.Client,
                HttpMethod.Post,
                "/dashboard/api/accounts",
                """{"accountName":"work","hostname":"work.localhost"}""",
                ct: ct);
            string id = await AuthenticationIdAsync(accepted, ct);
            await WaitForSessionAsync(succeededApp, id, ct);
            using HttpResponseMessage polled = await SendAsync(
                succeededApp.Client,
                HttpMethod.Get,
                "/dashboard/api/account-auth/" + id,
                ct: ct);
            using JsonDocument document = await ReadJsonAsync(polled, ct);
            await Assert.That(document.RootElement.GetProperty("authentication").GetProperty("state").GetString())
                .IsEqualTo("succeeded");
        }

        await using RoutedHostApp failedApp = await RoutedHostApp.StartAsync(
            Accounts(),
            extraMockAccounts: [WorkAccount()],
            deviceScript: "denied");
        using (HttpResponseMessage accepted = await SendAsync(
            failedApp.Client,
            HttpMethod.Post,
            "/dashboard/api/accounts",
            """{"accountName":"work","hostname":"work.localhost"}""",
            ct: ct))
        {
            string id = await AuthenticationIdAsync(accepted, ct);
            await WaitForSessionAsync(failedApp, id, ct);
            using HttpResponseMessage polled = await SendAsync(
                failedApp.Client,
                HttpMethod.Get,
                "/dashboard/api/account-auth/" + id,
                ct: ct);
            using JsonDocument document = await ReadJsonAsync(polled, ct);
            await Assert.That(document.RootElement.GetProperty("authentication").GetProperty("state").GetString())
                .IsEqualTo("failed");
            await Assert.That(document.RootElement.GetProperty("authentication").GetProperty("message").GetString())
                .IsEqualTo("Account authentication failed.");
        }
    }

    [Test]
    public async Task BootstrapRouteRoutedAlreadyEnabled409AndDetachedUnavailable409(CancellationToken ct)
    {
        await using RoutedHostApp routed = await RoutedHostApp.StartAsync(Accounts());
        using (HttpResponseMessage enabled = await SendAsync(
            routed.Client,
            HttpMethod.Post,
            "/dashboard/api/accounts/bootstrap",
            """{"hostname":"new.localhost"}""",
            ct: ct))
        {
            await AssertErrorAsync(enabled, 409, "Named-account routing is already enabled.", "routed bootstrap");
        }

        await using TestApp detached = await HostFixture.StartAsync();
        using HttpResponseMessage unavailable = await SendAsync(
            detached.Client,
            HttpMethod.Post,
            "/dashboard/api/accounts/bootstrap",
            """{"hostname":"new.localhost"}""",
            host: "localhost",
            ct: ct);
        await AssertErrorAsync(unavailable, 409, UnavailableMessage, "detached bootstrap");
    }

    [Test]
    public async Task SetDefaultSucceedsInvalidMissingAndDisabled(CancellationToken ct)
    {
        await using (RoutedHostApp app = await RoutedHostApp.StartAsync(Accounts()))
        {
            using HttpResponseMessage changed = await SendAsync(
                app.Client,
                HttpMethod.Post,
                "/dashboard/api/accounts/default",
                """{"accountName":"b"}""",
                ct: ct);
            await Assert.That((int)changed.StatusCode).IsEqualTo(200);
            await AssertBaseHeadersAsync(changed);
            using JsonDocument document = await ReadJsonAsync(changed, ct);
            await Assert.That(document.RootElement.GetProperty("defaultAccount").GetString()).IsEqualTo("b");
            await Assert.That(document.RootElement.GetProperty("routingEnabled").GetBoolean()).IsTrue();
            await Assert.That(document.RootElement.GetProperty("baseHostname").GetString()).IsEqualTo("base.localhost");

            using HttpResponseMessage invalid = await SendAsync(
                app.Client,
                HttpMethod.Post,
                "/dashboard/api/accounts/default",
                """{"accountName":"bad name"}""",
                ct: ct);
            await AssertErrorAsync(invalid, 400, "Invalid account name.", "invalid default name");

            using HttpResponseMessage missing = await SendAsync(
                app.Client,
                HttpMethod.Post,
                "/dashboard/api/accounts/default",
                """{"accountName":"missing"}""",
                ct: ct);
            await AssertErrorAsync(missing, 404, "Account \"missing\" does not exist.", "missing default");
        }

        await using RoutedHostApp disabled = await RoutedHostApp.StartAsync(
            Accounts(),
            registryRoutingEnabled: false);
        using HttpResponseMessage refused = await SendAsync(
            disabled.Client,
            HttpMethod.Post,
            "/dashboard/api/accounts/default",
            """{"accountName":"b"}""",
            ct: ct);
        await AssertErrorAsync(
            refused,
            409,
            "Enable named-account routing before changing the default account.",
            "default routing disabled");
    }

    [Test]
    public async Task SetDefaultSameDefaultIsNoOp(CancellationToken ct)
    {
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(Accounts());
        string configBefore = await File.ReadAllTextAsync(
            Path.Combine(app.CaptureDirectory, "config.json"),
            ct);
        byte[] credentialsBefore = await File.ReadAllBytesAsync(
            Path.Combine(app.CaptureDirectory, "credentials.json"),
            ct);
        using HttpResponseMessage response = await SendAsync(
            app.Client,
            HttpMethod.Post,
            "/dashboard/api/accounts/default",
            """{"accountName":"a"}""",
            ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        using JsonDocument document = await ReadJsonAsync(response, ct);
        await Assert.That(document.RootElement.GetProperty("defaultAccount").GetString()).IsEqualTo("a");
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(app.CaptureDirectory, "config.json"), ct))
            .IsEqualTo(configBefore);
        await Assert.That((await File.ReadAllBytesAsync(Path.Combine(app.CaptureDirectory, "credentials.json"), ct))
            .SequenceEqual(credentialsBefore)).IsTrue();
    }

    [Test]
    public async Task RemoveAccountSucceedsMissing404InvalidName400(CancellationToken ct)
    {
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(Accounts());
        using HttpResponseMessage removed = await SendAsync(
            app.Client,
            HttpMethod.Delete,
            "/dashboard/api/accounts/b",
            ct: ct);
        await Assert.That((int)removed.StatusCode).IsEqualTo(200);
        await AssertBaseHeadersAsync(removed);
        using JsonDocument document = await ReadJsonAsync(removed, ct);
        await Assert.That(document.RootElement.GetProperty("defaultAccount").GetString()).IsEqualTo("a");
        await Assert.That(app.Table.Routing!.Hostnames.ContainsKey("b.localhost")).IsFalse();
        using (HttpResponseMessage missing = await SendAsync(
            app.Client,
            HttpMethod.Delete,
            "/dashboard/api/accounts/missing",
            ct: ct))
        {
            await AssertErrorAsync(missing, 404, "Account \"missing\" does not exist.", "remove missing");
        }

        using (HttpResponseMessage invalid = await SendAsync(
            app.Client,
            HttpMethod.Delete,
            "/dashboard/api/accounts/bad%20name",
            ct: ct))
        {
            await AssertErrorAsync(invalid, 400, "Invalid account name.", "remove invalid name");
        }
    }

    [Test]
    public async Task RemoveDefaultOrOnly409AndReservedInProgress409(CancellationToken ct)
    {
        await using (RoutedHostApp app = await RoutedHostApp.StartAsync(Accounts()))
        {
            using HttpResponseMessage defaultAccount = await SendAsync(
                app.Client,
                HttpMethod.Delete,
                "/dashboard/api/accounts/a",
                ct: ct);
            await AssertErrorAsync(
                defaultAccount,
                409,
                "Choose another default target before removing this account.",
                "remove default");
        }

        await using (RoutedHostApp single = await RoutedHostApp.StartAsync([RoutedHostApp.Account("a")]))
        {
            using HttpResponseMessage only = await SendAsync(
                single.Client,
                HttpMethod.Delete,
                "/dashboard/api/accounts/a",
                ct: ct);
            await AssertErrorAsync(
                only,
                409,
                "Choose another default target before removing this account.",
                "remove only");
        }

        await using RoutedHostApp pendingApp = await RoutedHostApp.StartAsync(
            Accounts(),
            extraMockAccounts: [WorkAccount()],
            deviceScript: "pending");
        using HttpResponseMessage accepted = await SendAsync(
            pendingApp.Client,
            HttpMethod.Post,
            "/dashboard/api/accounts",
            """{"accountName":"work","hostname":"work.localhost"}""",
            ct: ct);
        await Assert.That((int)accepted.StatusCode).IsEqualTo(202);
        using HttpResponseMessage reserved = await SendAsync(
            pendingApp.Client,
            HttpMethod.Delete,
            "/dashboard/api/accounts/work",
            ct: ct);
        await AssertErrorAsync(
            reserved,
            409,
            "Account \"work\" is being authenticated.",
            "remove reserved in progress");
    }

    [Test]
    public async Task RemoveActiveAccountReplacementFirstSorted(CancellationToken ct)
    {
        var routing = new AccountRoutingConfig(
            "base.localhost",
            "c",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["active.localhost"] = "active",
                ["b.localhost"] = "B",
                ["a.localhost"] = "a",
                ["c.localhost"] = "c",
            });
        IReadOnlyList<MockAccount> accounts =
        [
            RoutedHostApp.Account("active"),
            RoutedHostApp.Account("B"),
            RoutedHostApp.Account("a"),
            RoutedHostApp.Account("c"),
        ];
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(accounts, routing: routing);
        using HttpResponseMessage removed = await SendAsync(
            app.Client,
            HttpMethod.Delete,
            "/dashboard/api/accounts/active",
            ct: ct);
        await Assert.That((int)removed.StatusCode).IsEqualTo(200);
        GitHubCredentialSnapshot? snapshot = await AccountMigrationStartFixture.ReadCredentialsAsync(app.CaptureDirectory, ct);
        await Assert.That(snapshot!.ActiveAccount).IsEqualTo("B");
        await Assert.That(snapshot.Accounts.ContainsKey("active")).IsFalse();
    }

    [Test]
    public async Task ConcurrentMutationsSerializeArrivalOrder(CancellationToken ct)
    {
        string directory = HostFixture.NewTempDirectory("ghcp-routed-concurrent");
        try
        {
            HostTestFileStore store = CreateWrappedStore(directory);
            await using RoutedHostApp app = await RoutedHostApp.StartAsync(
                Accounts(),
                captureDirectory: directory,
                ownerOnlyFileStore: store);
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            store.BlockConfigWrite = gate;
            store.ConfigWriteEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var firstRequest = new HttpRequestMessage(HttpMethod.Post, "http://localhost/dashboard/api/accounts/default")
            {
                Content = JsonContent("""{"accountName":"b"}"""),
            };
            firstRequest.Headers.TryAddWithoutValidation("Host", Host);
            Task<HttpResponseMessage> first = app.Client.SendAsync(firstRequest, ct);
            await store.ConfigWriteEntered.Task.WaitAsync(ct);
            using var secondRequest = new HttpRequestMessage(HttpMethod.Post, "http://localhost/dashboard/api/accounts/default")
            {
                Content = JsonContent("""{"accountName":"a"}"""),
            };
            secondRequest.Headers.TryAddWithoutValidation("Host", Host);
            Task<HttpResponseMessage> second = app.Client.SendAsync(secondRequest, ct);
            gate.SetResult();
            using HttpResponseMessage firstResponse = await first;
            using HttpResponseMessage secondResponse = await second;
            await Assert.That((int)firstResponse.StatusCode).IsEqualTo(200);
            await Assert.That((int)secondResponse.StatusCode).IsEqualTo(200);
            using HttpResponseMessage listed = await SendAsync(app.Client, HttpMethod.Get, "/dashboard/api/accounts", ct: ct);
            using JsonDocument document = await ReadJsonAsync(listed, ct);
            await Assert.That(document.RootElement.GetProperty("defaultAccount").GetString()).IsEqualTo("a");
            await Assert.That(store.MaxConcurrentWrites).IsEqualTo(1);
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Test]
    public async Task JsonBodyRouteRequiresJsonContentType(CancellationToken ct)
    {
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(Accounts());
        string[] jsonBodyRoutes =
        [
            "/dashboard/api/accounts",
            "/dashboard/api/accounts/bootstrap",
            "/dashboard/api/accounts/default",
        ];
        foreach (string path in jsonBodyRoutes)
        {
            using HttpResponseMessage missing = await SendAsync(
                app.Client,
                HttpMethod.Post,
                path,
                """{"accountName":"b","hostname":"x.localhost"}""",
                contentType: null,
                ct: ct);
            await Assert.That((int)missing.StatusCode).IsEqualTo(403).Because(path + " missing content type");
            await Assert.That(await missing.Content.ReadAsStringAsync(ct)).IsEqualTo(ForbiddenBody);
            await AssertBaseHeadersAsync(missing);
            using HttpResponseMessage nonJson = await SendAsync(
                app.Client,
                HttpMethod.Post,
                path,
                """{"accountName":"b","hostname":"x.localhost"}""",
                contentType: "text/plain",
                ct: ct);
            await Assert.That((int)nonJson.StatusCode).IsEqualTo(403).Because(path + " text/plain");
            await Assert.That(await nonJson.Content.ReadAsStringAsync(ct)).IsEqualTo(ForbiddenBody);
            await AssertBaseHeadersAsync(nonJson);
        }

        using (HttpResponseMessage charset = await SendAsync(
            app.Client,
            HttpMethod.Post,
            "/dashboard/api/accounts/default",
            """{"accountName":"a"}""",
            contentType: "application/json; charset=utf-8",
            ct: ct))
        {
            await Assert.That((int)charset.StatusCode).IsEqualTo(200);
        }

        using (HttpResponseMessage deleteWithoutType = await SendAsync(
            app.Client,
            HttpMethod.Delete,
            "/dashboard/api/accounts/b",
            ct: ct))
        {
            await Assert.That((int)deleteWithoutType.StatusCode).IsEqualTo(200);
        }

        using HttpResponseMessage deleteWrongType = await SendAsync(
            app.Client,
            HttpMethod.Delete,
            "/dashboard/api/accounts/a",
            body: "",
            contentType: "text/plain",
            ct: ct);
        await Assert.That((int)deleteWrongType.StatusCode).IsEqualTo(403);
        await Assert.That(await deleteWrongType.Content.ReadAsStringAsync(ct)).IsEqualTo(ForbiddenBody);
    }

    [Test]
    public async Task AccountRoutesUnavailable409BaseHeadersAndRedaction(CancellationToken ct)
    {
        await using TestApp detached = await HostFixture.StartAsync();
        (HttpMethod Method, string Path, string? Body)[] routes =
        [
            (HttpMethod.Get, "/dashboard/api/accounts", null),
            (HttpMethod.Post, "/dashboard/api/accounts", """{"accountName":"work","hostname":"work.localhost"}"""),
            (HttpMethod.Post, "/dashboard/api/accounts/bootstrap", """{"hostname":"new.localhost"}"""),
            (HttpMethod.Get, "/dashboard/api/account-auth/unknown", null),
            (HttpMethod.Post, "/dashboard/api/accounts/default", """{"accountName":"a"}"""),
            (HttpMethod.Delete, "/dashboard/api/accounts/a", null),
        ];
        foreach ((HttpMethod method, string path, string? body) in routes)
        {
            using HttpResponseMessage response = await SendAsync(
                detached.Client,
                method,
                path,
                body,
                host: "localhost",
                ct: ct);
            await AssertErrorAsync(response, 409, UnavailableMessage, path);
        }

        await using RoutedHostApp routed = await RoutedHostApp.StartAsync(Accounts());
        using HttpResponseMessage accounts = await SendAsync(
            routed.Client,
            HttpMethod.Get,
            "/dashboard/api/accounts",
            ct: ct);
        await Assert.That((int)accounts.StatusCode).IsEqualTo(200);
        await AssertBaseHeadersAsync(accounts);
        string text = await accounts.Content.ReadAsStringAsync(ct);
        foreach (string secret in new[]
        {
            "ghu_FAKE_a", "ghu_FAKE_b", "mock-copilot-a", "mock-copilot-b", MockCredentials.GitHubToken,
        })
        {
            await Assert.That(text.Contains(secret, StringComparison.Ordinal)).IsFalse().Because(secret);
        }
    }

    private static ByteArrayContent JsonContent(string body)
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return content;
    }
}
