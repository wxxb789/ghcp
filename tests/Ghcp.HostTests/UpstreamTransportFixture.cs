using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using Ghcp.Features.StartCommand;
using Ghcp.MockUpstream;
using Ghcp.MockUpstream.Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.HostTests;

internal sealed class UpstreamTransportFixture : IAsyncDisposable
{
    private WebApplication? _mock;
    private X509Certificate2? _tlsLeaf;

    public string Home { get; } = Directory.CreateTempSubdirectory("ghcp-0004c-").FullName;
    public string RootA => Path.Combine(Home, "ca-a.pem");
    public string RootB => Path.Combine(Home, "ca-b.pem");
    public string ProxyLog => Path.Combine(Home, "proxy.jsonl");
    public string MockUrl { get; private set; } = "";
    public MockControlState Control => _mock!.Services.GetRequiredService<MockControlState>();

    public async Task StartMockAsync(CancellationToken ct, bool tls = false, bool wrongName = false, bool localhost = false)
    {
        if (tls)
        {
            using X509Certificate2 rootA = TestCertificateAuthority.CreateRoot();
            using X509Certificate2 rootB = TestCertificateAuthority.CreateRoot();
            using X509Certificate2 leaf = TestCertificateAuthority.CreateLeaf(rootA, wrongName);
            _tlsLeaf = TestCertificateAuthority.LoadTlsLeaf(leaf);
            await File.WriteAllTextAsync(RootA, rootA.ExportCertificatePem(), ct);
            await File.WriteAllTextAsync(RootB, rootB.ExportCertificatePem(), ct);
        }

        _mock = MockUpstreamApplication.Create(new MockUpstreamOptions
        {
            Port = 0,
            TlsPort = tls ? 0 : null,
            ScenariosDirectory = HostFixture.ScenariosDirectory(),
            DeviceCodeInterval = 1,
            DeviceScript = "token",
        }, configureBuilder: null, _tlsLeaf);
        await _mock.StartAsync(ct);
        MockUrl = _mock.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses
            .Single(value => value.StartsWith(tls ? "https:" : "http:", StringComparison.Ordinal));
        if (localhost)
        {
            MockUrl = new UriBuilder(MockUrl) { Host = "localhost" }.Uri.GetLeftPart(UriPartial.Authority);
        }
    }

    public TestHostEnvironment Environment(Dictionary<string, string> variables)
    {
        variables.Add("GHCP_HOME", Home);
        return new TestHostEnvironment(Home, variables);
    }

    public async Task<(int Exit, string Error, string Output, HttpStatusCode? Status, byte[] Body)> RunStartAsync(
        Dictionary<string, string> variables,
        CancellationToken ct,
        Func<Task>? beforeChat = null,
        string? upstreamUrl = null)
    {
        int port = ReserveAndReleasePort();
        using var output = new StartupSignalWriter();
        using var error = new StringWriter();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        string url = upstreamUrl ?? MockUrl;
        Task<int> run = StartCommand.RunAsync(
            new StartCommandOptions("127.0.0.1", port.ToString(CultureInfo.InvariantCulture), MockCredentials.GitHubToken, url)
            {
                GitHubBaseUrl = url,
                ConfigureSocketsHandler = handler =>
                {
                    OutboundGuard.Configure(handler);
                    if (beforeChat is not null)
                    {
                        handler.PooledConnectionLifetime = TimeSpan.Zero;
                    }
                },
                Verbose = true,
            }, Environment(variables), TimeProvider.System, output, error, lifetime.Token);
        HttpStatusCode? status = null;
        byte[] body = [];
        try
        {
            if (ReferenceEquals(await Task.WhenAny(output.Ready, run).WaitAsync(ct), output.Ready))
            {
                if (beforeChat is not null)
                {
                    await beforeChat();
                }

                using var handler = new SocketsHttpHandler { UseProxy = false };
                OutboundGuard.Configure(handler);
                using var client = new HttpClient(handler);
                using var content = new ByteArrayContent(await File.ReadAllBytesAsync(ScenarioFile("request.json"), ct));
                content.Headers.ContentType = new("application/json");
                using HttpResponseMessage response = await client.PostAsync($"http://127.0.0.1:{port}/chat/completions", content, ct);
                status = response.StatusCode;
                body = await response.Content.ReadAsByteArrayAsync(ct);
            }
        }
        finally
        {
            await lifetime.CancelAsync();
            await run;
        }

        return (await run, error.ToString(), output.ToString(), status, body);
    }

    public static string ScenarioFile(string name) => Path.Combine(HostFixture.ScenariosDirectory(), "s1", name);

    public static int ReserveAndReleasePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_mock is not null)
            {
                await HostFixture.StopAsync(_mock);
            }
        }
        finally
        {
            _tlsLeaf?.Dispose();
            Directory.Delete(Home, recursive: true);
        }
    }

    private sealed class StartupSignalWriter : StringWriter
    {
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Ready => _ready.Task;

        public override void Write(string? value)
        {
            base.Write(value);
            if (value?.StartsWith("ghcp v", StringComparison.Ordinal) == true)
            {
                _ready.TrySetResult();
            }
        }
    }
}
