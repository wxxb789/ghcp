using System.Net;
using Ghcp.Features.AccountRegistry;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.DashboardRefresh;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.GitHubTokenStore;
using Ghcp.Hosting;
using Ghcp.MockUpstream;
using Ghcp.Platform;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Ghcp.HostTests;

/// <summary>A routed in-process host on TestServer with a real loopback multi-account mock upstream.</summary>
internal sealed class RoutedHostApp : IAsyncDisposable
{
    private readonly WebApplication _graph;
    private readonly string _captureDirectory;
    private readonly ServiceProvider _platform;

    private RoutedHostApp(
        WebApplication graph,
        HttpClient client,
        HostMockServer mock,
        RemoteIpAccessor accessor,
        string captureDirectory,
        Uri? listenUri,
        ServiceProvider platform)
    {
        _graph = graph;
        Client = client;
        Mock = mock;
        Accessor = accessor;
        _captureDirectory = captureDirectory;
        ListenUri = listenUri;
        _platform = platform;
    }

    public HttpClient Client { get; }

    public HostMockServer Mock { get; }

    public RemoteIpAccessor Accessor { get; }

    public IServiceProvider Services => _graph.Services;

    public AccountRuntimeTable Table => _graph.Services.GetRequiredService<AccountRuntimeTable>();

    public AccountRegistry Registry => _graph.Services.GetRequiredService<AccountRegistryAccessor>().Current
        ?? throw new InvalidOperationException("No routed AccountRegistry is attached.");

    public string CaptureDirectory => _captureDirectory;

    public Uri? ListenUri { get; }

    public static async Task<RoutedHostApp> StartAsync(
        IReadOnlyList<MockAccount> accounts,
        AccountRoutingConfig? routing = null,
        Action<WebApplicationBuilder>? configureBuilder = null,
        TimeProvider? timeProvider = null,
        long upstreamQueueConcurrency = 10,
        int upstreamQueueMaxRetries = 0,
        long rateLimitSeconds = 0,
        bool wait = false,
        bool manual = false,
        string? captureDirectory = null,
        bool kestrel = false,
        IReadOnlyList<MockAccount>? extraMockAccounts = null,
        string? deviceScript = null,
        IOwnerOnlyFileStore? ownerOnlyFileStore = null,
        IProcessLiveness? processLiveness = null,
        bool registryRoutingEnabled = true,
        bool responsesOfficialEmulator = false,
        int responsesOfficialEmulatorTtlSeconds = 14400,
        IAccountIdentityRefresher? identityRefresher = null,
        IAccountModelRefresher? modelRefresher = null,
        TextWriter? consoleOut = null,
        TextWriter? consoleError = null,
        bool verbose = false)
    {
        string capture = captureDirectory
            ?? Path.Combine(Path.GetTempPath(), "ghcp-routed-capture-" + Guid.NewGuid().ToString("N"));
        IReadOnlyList<MockAccount> mockAccounts = extraMockAccounts is null
            ? accounts
            : [.. accounts, .. extraMockAccounts];
        HostMockServer mock = await HostMockServer.StartAsync(
            accounts: mockAccounts,
            captureDirectory: capture,
            deviceScript: deviceScript);
        try
        {
            AccountRoutingConfig config = routing ?? DefaultRouting(accounts);
            var credentials = new Dictionary<string, RoutedAccountCredential>(StringComparer.Ordinal);
            foreach (MockAccount account in accounts)
            {
                credentials[account.Name] = new RoutedAccountCredential(account.Name, account.GitHubToken, null);
            }

            RoutedAccountStartupInput input = RoutedAccountStartup.Prepare(
                config,
                credentials,
                new Uri(mock.Url + "/"),
                "individual");
            var options = new GhcpRuntimeOptions
            {
                Host = "127.0.0.1",
                Port = 4141,
                GitHubToken = string.Empty,
                GitHubApiBaseUrl = new Uri(mock.Url + "/"),
                GitHubBaseUrlOverride = new Uri(mock.Url + "/"),
                GitHubApiBaseUrlOverride = new Uri(mock.Url + "/"),
                EditorVersion = CopilotHeaders.FallbackEditorVersion,
                ModelFallback = ModelFallbackSelection.CreateDefault(),
                UseFunctionApplyPatch = true,
                TimeProvider = timeProvider ?? TimeProvider.System,
                UpstreamQueueConcurrency = upstreamQueueConcurrency,
                UpstreamQueueMaxRetries = upstreamQueueMaxRetries,
                RateLimitSeconds = rateLimitSeconds,
                Wait = wait,
                Manual = manual,
                ShowToken = false,
                Verbose = verbose,
                ConsoleOut = consoleOut ?? TextWriter.Null,
                ConsoleError = consoleError ?? TextWriter.Null,
                ResponsesOfficialEmulator = responsesOfficialEmulator,
                ResponsesOfficialEmulatorTtlSeconds = responsesOfficialEmulatorTtlSeconds,
            };
            var peer = new RemoteIpAccessor { Address = IPAddress.Loopback };
            WebApplication graph = await GhcpApplication.CreateAsync(
                options,
                input,
                builder =>
                {
                    if (kestrel)
                    {
                        builder.WebHost.UseUrls("http://127.0.0.1:0");
                    }
                    else
                    {
                        builder.WebHost.UseTestServer();
                    }

                    builder.Services.AddSingleton<IStartupFilter, TestServerRawTargetStartupFilter>();
                    builder.Services.AddSingleton(peer);
                    builder.Services.AddSingleton<IStartupFilter, RemoteIpStartupFilter>();
                    configureBuilder?.Invoke(builder);
                    if (identityRefresher is not null)
                    {
                        builder.Services.RemoveAll<IAccountIdentityRefresher>();
                        builder.Services.AddSingleton(identityRefresher);
                    }

                    if (modelRefresher is not null)
                    {
                        builder.Services.RemoveAll<IAccountModelRefresher>();
                        builder.Services.AddSingleton(modelRefresher);
                    }
                },
                CancellationToken.None);
            try
            {
                ServiceProvider platform = BuildPlatform(capture, ownerOnlyFileStore, processLiveness);
                AttachRegistry(graph, input, capture, platform, accounts, config, registryRoutingEnabled);
                await graph.StartAsync();
                if (kestrel)
                {
                    string address = graph.Services
                        .GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>()
                        .Features.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()!
                        .Addresses.Single();
                    var listenUri = new Uri(address);
                    var handler = new SocketsHttpHandler { UseProxy = false };
                    var client = new HttpClient(handler, disposeHandler: true);
                    return new RoutedHostApp(graph, client, mock, peer, capture, listenUri, platform);
                }

                return new RoutedHostApp(graph, graph.GetTestClient(), mock, peer, capture, listenUri: null, platform);
            }
            catch
            {
                await graph.DisposeAsync();
                throw;
            }
        }
        catch
        {
            await mock.DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _graph.StopAsync();
        await _graph.DisposeAsync();
        await _platform.DisposeAsync();
        await Mock.DisposeAsync();
        try
        {
            if (Directory.Exists(_captureDirectory))
            {
                Directory.Delete(_captureDirectory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    public static AccountRoutingConfig DefaultRouting(IReadOnlyList<MockAccount> accounts)
    {
        var hostnames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (MockAccount account in accounts)
        {
            hostnames[account.Name + ".localhost"] = account.Name;
        }

        return new AccountRoutingConfig("base.localhost", accounts[0].Name, hostnames);
    }

    private static ServiceProvider BuildPlatform(
        string appDirectory,
        IOwnerOnlyFileStore? ownerOnlyFileStore,
        IProcessLiveness? processLiveness)
    {
        var environment = new TestHostEnvironment(
            appDirectory,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["GHCP_HOME"] = appDirectory });
        var services = new ServiceCollection();
        PlatformRegistration.AddGhcpPlatform(services, environment, TimeProvider.System);
        if (ownerOnlyFileStore is not null)
        {
            services.AddSingleton(ownerOnlyFileStore);
        }

        if (processLiveness is not null)
        {
            services.AddSingleton(processLiveness);
        }

        return services.BuildServiceProvider();
    }

    private static void AttachRegistry(
        WebApplication graph,
        RoutedAccountStartupInput input,
        string appDirectory,
        IServiceProvider platform,
        IReadOnlyList<MockAccount> accounts,
        AccountRoutingConfig routing,
        bool registryRoutingEnabled)
    {
        AccountRuntimeTable table = graph.Services.GetRequiredService<AccountRuntimeTable>();
        AccountManagementPaths paths = AccountManagementPaths.FromAppDirectory(appDirectory);
        IOwnerOnlyFileStore store = platform.GetRequiredService<IOwnerOnlyFileStore>();
        var tokenStore = new GitHubTokenStore(
            store,
            platform.GetRequiredService<ICredentialProtector>());
        var configStore = new ConfigFileStore(paths.ConfigPath, store, _ => { });
        foreach (MockAccount account in accounts)
        {
            tokenStore.SaveAccountAsync(
                paths.CredentialsPath,
                account.Name,
                account.GitHubToken,
                gheDomain: null,
                onRepairWarning: null,
                CancellationToken.None).GetAwaiter().GetResult();
        }

        var hostnames = new System.Text.Json.Nodes.JsonObject();
        foreach ((string hostname, string accountName) in routing.Hostnames)
        {
            hostnames[hostname] = accountName;
        }

        configStore.UpdateFieldAsync(
            "accountRouting",
            _ => new System.Text.Json.Nodes.JsonObject
            {
                ["baseHostname"] = routing.BaseHostname,
                ["defaultAccount"] = routing.DefaultAccount,
                ["hostnames"] = hostnames,
            },
            failOnReadError: false,
            CancellationToken.None).GetAwaiter().GetResult();
        AccountRegistry registry = AccountRegistryFactory.Create(
            input.Routing,
            routingEnabled: registryRoutingEnabled,
            table.Runtimes.Values,
            paths,
            store,
            platform.GetRequiredService<IProcessLiveness>(),
            configStore,
            tokenStore,
            applyRuntime: (nextRouting, runtimes) => table.Configure(nextRouting, runtimes));
        graph.Services.GetRequiredService<AccountRegistryAccessor>().Attach(registry);
    }

    public static MockAccount Account(
        string name,
        string? modelsBody = null,
        IReadOnlyDictionary<string, MockScriptStep[]>? script = null) => new()
        {
            Name = name,
            GitHubToken = "ghu_FAKE_" + name,
            CopilotToken = "mock-copilot-" + name,
            ModelsBody = modelsBody ?? Catalog("model-" + name),
            Script = script,
        };

    public static string Catalog(string modelId) =>
        "{\"data\":[{\"id\":\"" + modelId + "\",\"name\":\"" + modelId
        + "\",\"supported_endpoints\":[\"/chat/completions\",\"/v1/messages\",\"/responses\"],"
        + "\"capabilities\":{\"tokenizer\":\"cl100k_base\",\"supports\":{\"tool_calls\":true,\"vision\":false}}}]}";
}
