using System.Net;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Hosting;
using Ghcp.MockUpstream;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.HostTests;

/// <summary>A routed in-process host on TestServer with a real loopback multi-account mock upstream.</summary>
internal sealed class RoutedHostApp : IAsyncDisposable
{
    private readonly WebApplication _graph;
    private readonly string _captureDirectory;

    private RoutedHostApp(
        WebApplication graph,
        HttpClient client,
        HostMockServer mock,
        RemoteIpAccessor accessor,
        string captureDirectory,
        Uri? listenUri)
    {
        _graph = graph;
        Client = client;
        Mock = mock;
        Accessor = accessor;
        _captureDirectory = captureDirectory;
        ListenUri = listenUri;
    }

    public HttpClient Client { get; }

    public HostMockServer Mock { get; }

    public RemoteIpAccessor Accessor { get; }

    public IServiceProvider Services => _graph.Services;

    public AccountRuntimeTable Table => _graph.Services.GetRequiredService<AccountRuntimeTable>();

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
        bool kestrel = false)
    {
        string capture = captureDirectory
            ?? Path.Combine(Path.GetTempPath(), "ghcp-routed-capture-" + Guid.NewGuid().ToString("N"));
        HostMockServer mock = await HostMockServer.StartAsync(accounts: accounts, captureDirectory: capture);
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
                ConsoleOut = TextWriter.Null,
                ConsoleError = TextWriter.Null,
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
                },
                CancellationToken.None);
            try
            {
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
                    return new RoutedHostApp(graph, client, mock, peer, capture, listenUri);
                }

                return new RoutedHostApp(graph, graph.GetTestClient(), mock, peer, capture, listenUri: null);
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
