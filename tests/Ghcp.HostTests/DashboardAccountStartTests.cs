using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Ghcp.Features.AccountRegistry;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.CopilotTokenExchange;
using Ghcp.Features.DashboardAccounts;
using Ghcp.Features.GitHubTokenStore;
using Ghcp.MockUpstream;
using Ghcp.Platform;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed class DashboardAccountStartTests
{
    private const string Host = "base.localhost";
    private const string ChatPath = "/chat/completions";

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
        RoutedHostApp app,
        HttpMethod method,
        string path,
        string? body = null,
        string? host = Host,
        CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(method, "http://localhost" + path);
        request.Headers.TryAddWithoutValidation("Host", host);
        if (body is not null)
        {
            var content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            request.Content = content;
        }

        return await app.Client.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct);
    }

    private static async Task<string?> TokenForHostAsync(RoutedHostApp app, string host, CancellationToken ct)
    {
        using HttpResponseMessage response = await SendAsync(app, HttpMethod.Get, "/token", host: host, ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200).Because(host);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        return document.RootElement.GetProperty("token").GetString();
    }

    private static async Task<string> ModelsBodyAsync(RoutedHostApp app, string host, CancellationToken ct)
    {
        using HttpResponseMessage response = await SendAsync(app, HttpMethod.Get, "/models", host: host, ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200).Because(host);
        return await response.Content.ReadAsStringAsync(ct);
    }

    private static async Task<AccountAuthenticationSession> WaitForSessionAsync(
        RoutedHostApp app,
        string id,
        CancellationToken ct)
    {
        AccountAuthenticationOrchestrator orchestrator =
            app.Services.GetRequiredService<AccountAuthenticationOrchestrator>();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            AccountAuthenticationSession? session = orchestrator.GetAuthenticationSession(id);
            if (session is null)
            {
                throw new InvalidOperationException("Authentication session was not found.");
            }

            if (!string.Equals(session.State, "pending", StringComparison.Ordinal))
            {
                return session;
            }

            await Task.Yield();
        }
    }

    private static FieldInfo BearerDisposedField() =>
        typeof(CopilotBearerSource).GetField("_disposed", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken ct)
    {
        while (!condition())
        {
            ct.ThrowIfCancellationRequested();
            await Task.Yield();
        }
    }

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
    public async Task InFlightRequestKeepsCapturedRuntimeAcrossPublish(CancellationToken ct)
    {
        var scriptB = new Dictionary<string, MockScriptStep[]>(StringComparer.Ordinal)
        {
            [ChatPath] = [new MockScriptStep(Gate: "hold-b")],
        };
        IReadOnlyList<MockAccount> accounts =
        [
            RoutedHostApp.Account("a"),
            RoutedHostApp.Account("b", script: scriptB),
        ];
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(accounts);
        byte[] chatBody = Encoding.UTF8.GetBytes(
            """{"model":"model-b","messages":[{"role":"user","content":"hello"}]}""");
        var content = new ByteArrayContent(chatBody);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        var request = new HttpRequestMessage(HttpMethod.Post, "http://localhost" + ChatPath) { Content = content };
        request.Headers.TryAddWithoutValidation("Host", "b.localhost");
        Task<HttpResponseMessage> held = app.Client.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct);
        await app.Mock.Control.ScriptGate("hold-b").Entered.WaitAsync(ct);

        using (HttpResponseMessage removed = await SendAsync(
            app,
            HttpMethod.Delete,
            "/dashboard/api/accounts/b",
            ct: ct))
        {
            await Assert.That((int)removed.StatusCode).IsEqualTo(200);
        }

        using (HttpResponseMessage newRequest = await SendAsync(
            app,
            HttpMethod.Get,
            "/models",
            host: "b.localhost",
            ct: ct))
        {
            await Assert.That((int)newRequest.StatusCode).IsEqualTo(421);
        }

        app.Mock.Control.ScriptGate("hold-b").Release();
        using HttpResponseMessage finished = await held.WaitAsync(ct);
        await Assert.That((int)finished.StatusCode).IsEqualTo(200);
        string capture = Directory.GetFiles(app.CaptureDirectory, "requests-*.jsonl")
            .Select(File.ReadAllText)
            .Aggregate(string.Empty, static (left, right) => left + "\n" + right);
        await Assert.That(capture.Contains("\"account\":\"b\"", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task UnchangedRuntimesKeepObjectIdentity(CancellationToken ct)
    {
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(
            [
                RoutedHostApp.Account("a"),
                RoutedHostApp.Account("b"),
                RoutedHostApp.Account("c"),
            ]);
        AccountRuntime runtimeA = app.Table.Runtimes["a"];
        AccountRuntime runtimeC = app.Table.Runtimes["c"];
        using (HttpResponseMessage removed = await SendAsync(
            app,
            HttpMethod.Delete,
            "/dashboard/api/accounts/b",
            ct: ct))
        {
            await Assert.That((int)removed.StatusCode).IsEqualTo(200);
        }

        await Assert.That(ReferenceEquals(app.Table.Runtimes["a"], runtimeA)).IsTrue();
        await Assert.That(ReferenceEquals(app.Table.Runtimes["c"], runtimeC)).IsTrue();
        await Assert.That(app.Table.Runtimes.ContainsKey("b")).IsFalse();
        using (HttpResponseMessage defaultChanged = await SendAsync(
            app,
            HttpMethod.Post,
            "/dashboard/api/accounts/default",
            """{"accountName":"c"}""",
            ct: ct))
        {
            await Assert.That((int)defaultChanged.StatusCode).IsEqualTo(200);
        }

        await Assert.That(ReferenceEquals(app.Table.Runtimes["a"], runtimeA)).IsTrue();
        await Assert.That(ReferenceEquals(app.Table.Runtimes["c"], runtimeC)).IsTrue();
    }

    [Test]
    public async Task DefaultChangeMovesOnlyBaseHostAndLoopbackAlias(CancellationToken ct)
    {
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(Accounts());
        await Assert.That(await TokenForHostAsync(app, "base.localhost", ct)).IsEqualTo("mock-copilot-a");
        await Assert.That(await TokenForHostAsync(app, "127.0.0.1", ct)).IsEqualTo("mock-copilot-a");
        await Assert.That(await TokenForHostAsync(app, "a.localhost", ct)).IsEqualTo("mock-copilot-a");
        await Assert.That(await TokenForHostAsync(app, "b.localhost", ct)).IsEqualTo("mock-copilot-b");
        using (HttpResponseMessage changed = await SendAsync(
            app,
            HttpMethod.Post,
            "/dashboard/api/accounts/default",
            """{"accountName":"b"}""",
            ct: ct))
        {
            await Assert.That((int)changed.StatusCode).IsEqualTo(200);
        }

        await Assert.That(await TokenForHostAsync(app, "base.localhost", ct)).IsEqualTo("mock-copilot-b");
        await Assert.That(await TokenForHostAsync(app, "127.0.0.1", ct)).IsEqualTo("mock-copilot-b");
        await Assert.That(await TokenForHostAsync(app, "a.localhost", ct)).IsEqualTo("mock-copilot-a");
        await Assert.That(await TokenForHostAsync(app, "b.localhost", ct)).IsEqualTo("mock-copilot-b");
    }

    [Test]
    public async Task RemovedAccountRefreshCleanupOnlyAfterCommit(CancellationToken ct)
    {
        string directory = HostFixture.NewTempDirectory("ghcp-routed-cleanup");
        try
        {
            HostTestFileStore store = CreateWrappedStore(directory);
            var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
            await using RoutedHostApp app = await RoutedHostApp.StartAsync(
                Accounts(),
                timeProvider: clock,
                captureDirectory: directory,
                ownerOnlyFileStore: store);
            CopilotBearerSource bearerB = (CopilotBearerSource)app.Table.Runtimes["b"].Bearer;
            FieldInfo disposed = BearerDisposedField();
            int aInitial = app.Mock.Control.GetAccountPathCount("a", MockEndpointMap.TokenPath);
            int bInitial = app.Mock.Control.GetAccountPathCount("b", MockEndpointMap.TokenPath);
            await Assert.That(aInitial).IsEqualTo(1);
            await Assert.That(bInitial).IsEqualTo(1);
            bool writeFailed = false;
            store.WriteFailure = path =>
            {
                if (!writeFailed && path.EndsWith("config.json", StringComparison.Ordinal))
                {
                    writeFailed = true;
                    return new IOException("routing write failed");
                }

                return null;
            };
            using (HttpResponseMessage failed = await SendAsync(
                app,
                HttpMethod.Delete,
                "/dashboard/api/accounts/b",
                ct: ct))
            {
                await Assert.That((int)failed.StatusCode).IsEqualTo(500);
                using JsonDocument document = JsonDocument.Parse(await failed.Content.ReadAsByteArrayAsync(ct));
                await Assert.That(document.RootElement.GetProperty("error").GetProperty("message").GetString())
                    .IsEqualTo("Could not remove the account.");
            }

            await Assert.That((bool)disposed.GetValue(bearerB)!).IsFalse();
            await Assert.That(app.Table.Runtimes.ContainsKey("b")).IsTrue();
            GitHubCredentialSnapshot? stillThere = await AccountMigrationStartFixture.ReadCredentialsAsync(directory, ct);
            await Assert.That(stillThere!.Accounts.ContainsKey("b")).IsTrue();
            await Assert.That(File.Exists(AccountMigrationStartFixture.JournalPath(directory))).IsFalse();
            clock.Advance(TimeSpan.FromSeconds(1500));
            await WaitUntilAsync(
                () => app.Mock.Control.GetAccountPathCount("b", MockEndpointMap.TokenPath) > bInitial,
                ct);
            await WaitUntilAsync(
                () => app.Mock.Control.GetAccountPathCount("a", MockEndpointMap.TokenPath) > aInitial,
                ct);

            store.WriteFailure = null;
            bool disposedAtJournalDelete = true;
            store.OnDeleted = path =>
            {
                if (path == AccountMigrationStartFixture.JournalPath(directory))
                {
                    disposedAtJournalDelete = (bool)disposed.GetValue(bearerB)!;
                }
            };
            store.Events.Clear();
            using (HttpResponseMessage removed = await SendAsync(
                app,
                HttpMethod.Delete,
                "/dashboard/api/accounts/b",
                ct: ct))
            {
                await Assert.That((int)removed.StatusCode).IsEqualTo(200);
            }

            await Assert.That(disposedAtJournalDelete).IsFalse();
            await Assert.That((bool)disposed.GetValue(bearerB)!).IsTrue();
            int journalIndex = store.Events.IndexOf("deleted:account-management-transaction.json");
            await Assert.That(journalIndex).IsGreaterThanOrEqualTo(0);
            int aBefore = app.Mock.Control.GetAccountPathCount("a", MockEndpointMap.TokenPath);
            int bAfterDelete = app.Mock.Control.GetAccountPathCount("b", MockEndpointMap.TokenPath);
            clock.Advance(TimeSpan.FromSeconds(1500));
            await WaitUntilAsync(
                () => app.Mock.Control.GetAccountPathCount("a", MockEndpointMap.TokenPath) > aBefore,
                ct);
            await Assert.That(app.Mock.Control.GetAccountPathCount("b", MockEndpointMap.TokenPath))
                .IsEqualTo(bAfterDelete);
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
    public async Task AddViaApiServesDedicatedHostname(CancellationToken ct)
    {
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(
            Accounts(),
            extraMockAccounts: [WorkAccount()],
            deviceScript: "token");
        using HttpResponseMessage accepted = await SendAsync(
            app,
            HttpMethod.Post,
            "/dashboard/api/accounts",
            """{"accountName":"work","hostname":"work.localhost"}""",
            ct: ct);
        await Assert.That((int)accepted.StatusCode).IsEqualTo(202);
        using JsonDocument document = JsonDocument.Parse(await accepted.Content.ReadAsByteArrayAsync(ct));
        string id = document.RootElement.GetProperty("authentication").GetProperty("id").GetString()!;
        AccountAuthenticationSession settled = await WaitForSessionAsync(app, id, ct);
        await Assert.That(settled.State).IsEqualTo("succeeded");
        string body = await ModelsBodyAsync(app, "work.localhost", ct);
        await Assert.That(body.Contains("\"model-work\"", StringComparison.Ordinal)).IsTrue();
        await Assert.That(app.Table.Routing!.Hostnames["work.localhost"]).IsEqualTo("work");
    }

    [Test]
    public async Task RemoveViaApi421sDedicatedHostAndBaseServesDefault(CancellationToken ct)
    {
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(Accounts());
        using (HttpResponseMessage removed = await SendAsync(
            app,
            HttpMethod.Delete,
            "/dashboard/api/accounts/b",
            ct: ct))
        {
            await Assert.That((int)removed.StatusCode).IsEqualTo(200);
        }

        using (HttpResponseMessage dedicated = await SendAsync(
            app,
            HttpMethod.Get,
            "/models",
            host: "b.localhost",
            ct: ct))
        {
            await Assert.That((int)dedicated.StatusCode).IsEqualTo(421);
            string body = await dedicated.Content.ReadAsStringAsync(ct);
            await Assert.That(body)
                .IsEqualTo("""{"error":{"message":"No account is configured for hostname \"b.localhost\".","type":"invalid_request_error"}}""");
        }

        string baseBody = await ModelsBodyAsync(app, "base.localhost", ct);
        await Assert.That(baseBody.Contains("\"model-a\"", StringComparison.Ordinal)).IsTrue();
        string defaultBody = await ModelsBodyAsync(app, "a.localhost", ct);
        await Assert.That(defaultBody.Contains("\"model-a\"", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task DefaultChangeViaApiMovesBaseWithoutRestart(CancellationToken ct)
    {
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(Accounts());
        using (HttpResponseMessage changed = await SendAsync(
            app,
            HttpMethod.Post,
            "/dashboard/api/accounts/default",
            """{"accountName":"b"}""",
            ct: ct))
        {
            await Assert.That((int)changed.StatusCode).IsEqualTo(200);
        }

        string baseBody = await ModelsBodyAsync(app, "base.localhost", ct);
        await Assert.That(baseBody.Contains("\"model-b\"", StringComparison.Ordinal)).IsTrue();
        string loopbackBody = await ModelsBodyAsync(app, "127.0.0.1", ct);
        await Assert.That(loopbackBody.Contains("\"model-b\"", StringComparison.Ordinal)).IsTrue();
        string dedicatedA = await ModelsBodyAsync(app, "a.localhost", ct);
        await Assert.That(dedicatedA.Contains("\"model-a\"", StringComparison.Ordinal)).IsTrue();
        string dedicatedB = await ModelsBodyAsync(app, "b.localhost", ct);
        await Assert.That(dedicatedB.Contains("\"model-b\"", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task ShutdownAbortsPendingSessions(CancellationToken ct)
    {
        RoutedHostApp app = await RoutedHostApp.StartAsync(
            Accounts(),
            extraMockAccounts: [WorkAccount()],
            deviceScript: "pending");
        bool disposed = false;
        try
        {
            CopilotBearerSource bearerA = (CopilotBearerSource)app.Table.Runtimes["a"].Bearer;
            FieldInfo disposedField = BearerDisposedField();
            await Assert.That((bool)disposedField.GetValue(bearerA)!).IsFalse();
            using HttpResponseMessage accepted = await SendAsync(
                app,
                HttpMethod.Post,
                "/dashboard/api/accounts",
                """{"accountName":"work","hostname":"work.localhost"}""",
                ct: ct);
            await Assert.That((int)accepted.StatusCode).IsEqualTo(202);
            using JsonDocument document = JsonDocument.Parse(await accepted.Content.ReadAsByteArrayAsync(ct));
            string id = document.RootElement.GetProperty("authentication").GetProperty("id").GetString()!;
            AccountAuthenticationOrchestrator orchestrator =
                app.Services.GetRequiredService<AccountAuthenticationOrchestrator>();
            await Assert.That(orchestrator.GetAuthenticationSession(id)!.State).IsEqualTo("pending");
            await app.DisposeAsync();
            disposed = true;
            await Assert.That((bool)disposedField.GetValue(bearerA)!).IsTrue();
            await Assert.That(orchestrator.GetAuthenticationSession(id)!.State).IsEqualTo("failed");
            AccountManagementException? rejected = null;
            try
            {
                await orchestrator.BeginAddAccountAsync(
                    new AccountAuthenticationRequest("other", "other.localhost"),
                    ct);
            }
            catch (AccountManagementException ex)
            {
                rejected = ex;
            }

            await Assert.That(rejected?.Status).IsEqualTo(503);
            await Assert.That(rejected?.Message).IsEqualTo("Account management is shutting down.");
        }
        finally
        {
            if (!disposed)
            {
                await app.DisposeAsync();
            }
        }
    }

    [Test]
    public async Task RoutedStartWiresMutationDependenciesAndServesAccountApiMutations(CancellationToken ct)
    {
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(Accounts());
        await Assert.That(app.Services.GetRequiredService<AccountAuthenticationOrchestrator>()).IsNotNull();
        using (HttpResponseMessage listed = await SendAsync(app, HttpMethod.Get, "/dashboard/api/accounts", ct: ct))
        {
            await Assert.That((int)listed.StatusCode).IsEqualTo(200);
            using JsonDocument document = JsonDocument.Parse(await listed.Content.ReadAsByteArrayAsync(ct));
            await Assert.That(document.RootElement.GetProperty("accounts").GetArrayLength()).IsEqualTo(2);
        }

        using (HttpResponseMessage defaultChanged = await SendAsync(
            app,
            HttpMethod.Post,
            "/dashboard/api/accounts/default",
            """{"accountName":"b"}""",
            ct: ct))
        {
            await Assert.That((int)defaultChanged.StatusCode).IsEqualTo(200);
            using JsonDocument document = JsonDocument.Parse(await defaultChanged.Content.ReadAsByteArrayAsync(ct));
            await Assert.That(document.RootElement.GetProperty("defaultAccount").GetString()).IsEqualTo("b");
        }

        using (HttpResponseMessage removed = await SendAsync(
            app,
            HttpMethod.Delete,
            "/dashboard/api/accounts/a",
            ct: ct))
        {
            await Assert.That((int)removed.StatusCode).IsEqualTo(200);
            using JsonDocument document = JsonDocument.Parse(await removed.Content.ReadAsByteArrayAsync(ct));
            await Assert.That(document.RootElement.GetProperty("defaultAccount").GetString()).IsEqualTo("b");
        }

        await Assert.That(app.Table.Runtimes.ContainsKey("a")).IsFalse();
        await Assert.That(app.Table.Routing!.Hostnames.ContainsKey("a.localhost")).IsFalse();
        GitHubCredentialSnapshot? snapshot = await AccountMigrationStartFixture.ReadCredentialsAsync(app.CaptureDirectory, ct);
        await Assert.That(snapshot!.Accounts.ContainsKey("a")).IsFalse();
        await Assert.That(File.Exists(AccountMigrationStartFixture.JournalPath(app.CaptureDirectory))).IsFalse();
    }
}
