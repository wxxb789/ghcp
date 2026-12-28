using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghcp.Features.AccountRegistry;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.DashboardRefresh;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.GitHubTokenStore;
using Ghcp.Features.M365BrokerCredential;
using Ghcp.Features.M365Target;
using Ghcp.Hosting;
using Ghcp.MockUpstream;
using Ghcp.Platform;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.HostTests;

public sealed partial class M365DashboardApiTests
{
    private const string DashboardHost = "localhost";

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        string? body = null,
        string? contentType = null,
        string host = DashboardHost,
        CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(method, "http://localhost" + path);
        request.Headers.TryAddWithoutValidation("Host", host);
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

    private static async Task AssertErrorBodyAsync(
        HttpResponseMessage response,
        int status,
        string message,
        string because,
        CancellationToken ct = default)
    {
        await Assert.That((int)response.StatusCode).IsEqualTo(status).Because(because);
        await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo("application/json").Because(because);
        using JsonDocument document = await ReadJsonAsync(response, ct);
        JsonElement error = document.RootElement.GetProperty("error");
        await Assert.That(error.GetProperty("message").GetString()).IsEqualTo(message).Because(because);
        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("invalid_request_error").Because(because);
    }

    private static async Task AssertBaseHeadersAsync(HttpResponseMessage response)
    {
        foreach ((string name, string value) in new[]
                 {
                     ("cache-control", "no-store"),
                     ("cross-origin-resource-policy", "same-origin"),
                     ("referrer-policy", "no-referrer"),
                     ("x-content-type-options", "nosniff"),
                     ("x-frame-options", "DENY"),
                 })
        {
            string actual = response.Headers.TryGetValues(name, out IEnumerable<string>? values)
                ? string.Join(",", values)
                : response.Content.Headers.TryGetValues(name, out IEnumerable<string>? contentValues)
                    ? string.Join(",", contentValues)
                    : string.Empty;
            await Assert.That(actual).IsEqualTo(value).Because(name);
        }
    }

    private static (FakeM365Broker Winrt, FakeM365Broker Msal) NewBrokers(
        TimeProvider? time = null,
        IReadOnlyList<M365BrokerAccount>? accounts = null)
    {
        TimeProvider clock = time ?? TimeProvider.System;
        IReadOnlyList<M365BrokerAccount> selected = accounts ?? [FakeM365Broker.First];
        var winrt = new FakeM365Broker("winrt", clock) { Accounts = selected };
        var msal = new FakeM365Broker("msal", clock) { Accounts = selected };
        return (winrt, msal);
    }

    private static async Task<M365DashboardFixtureApp> StartAppAsync(
        string kind = "m365",
        IReadOnlyList<IM365TokenBroker>? brokers = null,
        string? modelsBody = null,
        string? configJson = null,
        Func<IOwnerOnlyFileStore, IOwnerOnlyFileStore>? wrapStore = null,
        IAccountIdentityRefresher? identityRefresher = null,
        IAccountModelRefresher? modelRefresher = null,
        TimeProvider? timeProvider = null,
        M365BrokerOptions? m365Options = null,
        Uri? endpoint = null,
        bool routingEnabled = true)
    {
        TimeProvider clock = timeProvider ?? TimeProvider.System;
        RoutedAccountStartupInput? routed = null;
        if (kind != "detached")
        {
            var m365Settings = new RoutedM365Settings(
                m365Options ?? new M365BrokerOptions(["winrt", "msal"]),
                endpoint ?? new Uri(M365HostSupport.DefaultEndpoint));
            if (kind == "m365")
            {
                routed = M365HostSupport.Route(
                    options: m365Settings.Options,
                    endpoint: m365Settings.Endpoint);
            }
            else
            {
                AccountRoutingConfig routing = kind == "mixed"
                    ? new AccountRoutingConfig(
                        "localhost",
                        "a",
                        new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["a.localhost"] = "a",
                            ["m365.localhost"] = "m365",
                        })
                    : new AccountRoutingConfig(
                        "localhost",
                        "a",
                        new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["a.localhost"] = "a",
                        });
                var credentials = new Dictionary<string, RoutedAccountCredential>(StringComparer.Ordinal)
                {
                    ["a"] = new("a", MockCredentials.GitHubToken, null),
                };
                routed = RoutedAccountStartup.Prepare(
                    routing,
                    credentials,
                    new Uri($"https://{HostFixture.GitHubApiHost}/"),
                    "individual",
                    m365: m365Settings);
            }
        }

        string directory = HostFixture.NewTempDirectory("ghcp-m365-dashboard");
        var environment = new TestHostEnvironment(
            directory,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["GHCP_HOME"] = directory });
        var services = new ServiceCollection();
        PlatformRegistration.AddGhcpPlatform(services, environment, clock);
        ServiceProvider platform = services.BuildServiceProvider();
        IOwnerOnlyFileStore platformStore = platform.GetRequiredService<IOwnerOnlyFileStore>();
        IOwnerOnlyFileStore store = wrapStore is null ? platformStore : wrapStore(platformStore);
        IProcessLiveness liveness = platform.GetRequiredService<IProcessLiveness>();
        ICredentialProtector protector = platform.GetRequiredService<ICredentialProtector>();
        var tokenStore = new GitHubTokenStore(store, protector);
        AccountManagementPaths paths = AccountManagementPaths.FromAppDirectory(directory);
        string? writtenConfig = null;
        GhcpConfigFile snapshot = GhcpConfigFile.Empty;
        if (kind != "detached")
        {
            JsonObject config = configJson is null
                ? new JsonObject()
                : JsonNode.Parse(configJson)!.AsObject();
            if (config["accountRouting"] is null && routed is not null)
            {
                var hostnames = new JsonObject();
                foreach ((string hostname, string account) in routed.Routing.Hostnames)
                {
                    hostnames[hostname] = (JsonNode)JsonValue.Create(account)!;
                }

                config["accountRouting"] = new JsonObject
                {
                    ["baseHostname"] = (JsonNode)JsonValue.Create(routed.Routing.BaseHostname)!,
                    ["defaultAccount"] = (JsonNode)JsonValue.Create(routed.Routing.DefaultAccount)!,
                    ["hostnames"] = hostnames,
                };
            }

            if (brokers is not null && brokers.Count > 0)
            {
                if (config["m365"] is not JsonObject m365)
                {
                    m365 = new JsonObject();
                    config["m365"] = m365;
                }

                var authBackends = new JsonArray();
                foreach (IM365TokenBroker broker in brokers)
                {
                    authBackends.Add((JsonNode)JsonValue.Create(broker.Name)!);
                }

                m365["authBackends"] = authBackends;
            }

            writtenConfig = config.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            byte[] configBytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(writtenConfig);
            await store.WriteAtomicallyAsync(
                paths.ConfigPath,
                async (stream, token) => await stream.WriteAsync(configBytes, token),
                CancellationToken.None);
            snapshot = new ConfigFileReader(store).ReadDecodedText(writtenConfig, _ => { });
            foreach (RoutedAccountDescriptor descriptor in routed!.Targets)
            {
                if (descriptor.GitHubToken is not null)
                {
                    await tokenStore.SaveAccountAsync(
                        paths.CredentialsPath,
                        descriptor.AccountName,
                        descriptor.GitHubToken,
                        descriptor.GheDomain,
                        onRepairWarning: null,
                        CancellationToken.None);
                }
            }
        }

        TestApp app = await HostFixture.StartAsync(
            routed: routed,
            m365Brokers: brokers,
            modelsBody: modelsBody,
            timeProvider: timeProvider,
            identityRefresher: identityRefresher,
            modelRefresher: modelRefresher);
        if (kind != "detached")
        {
            AccountRegistryFactory.AttachRouted(
                app.Services.GetRequiredService<AccountRegistryAccessor>(),
                app.Services,
                routed!,
                paths,
                store,
                liveness,
                tokenStore,
                app.Services.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>(),
                snapshot,
                _ => { });
        }

        return new M365DashboardFixtureApp(app, platform, directory, store, paths);
    }

    private sealed class M365DashboardFixtureApp : IAsyncDisposable
    {
        public M365DashboardFixtureApp(
            TestApp app,
            ServiceProvider platform,
            string directory,
            IOwnerOnlyFileStore store,
            AccountManagementPaths paths)
        {
            App = app;
            Platform = platform;
            Directory = directory;
            Store = store;
            Paths = paths;
        }

        public TestApp App { get; }

        public ServiceProvider Platform { get; }

        public string Directory { get; }

        public IOwnerOnlyFileStore Store { get; }

        public AccountManagementPaths Paths { get; }

        public HttpClient Client => App.Client;

        public AccountRuntimeTable Table => App.Services.GetRequiredService<AccountRuntimeTable>();

        public AccountRegistry Registry =>
            App.Services.GetRequiredService<AccountRegistryAccessor>().Current
            ?? throw new InvalidOperationException("No routed AccountRegistry is attached.");

        public async ValueTask DisposeAsync()
        {
            await App.DisposeAsync();
            await Platform.DisposeAsync();
            try
            {
                System.IO.Directory.Delete(Directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
