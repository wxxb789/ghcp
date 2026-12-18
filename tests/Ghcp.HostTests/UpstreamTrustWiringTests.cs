using System.CommandLine;
using System.Net;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Ghcp.Features.AuthCommand;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.M365Command;
using Ghcp.Features.StartCommand;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Hosting;
using Ghcp.MockUpstream;
using Ghcp.MockUpstream.Certificates;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.HostTests;

public sealed class UpstreamTrustWiringTests
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    [Timeout(10_000)]
    public async Task NuGetDisablesRedirectsOnInjectedHttpTransports(bool wrapped, CancellationToken ct)
    {
        using var sockets = new SocketsHttpHandler();
        using var http = new HttpClientHandler();
        var services = new ServiceCollection();
        CopilotHttpClientSetup.AddUpstreamClients(services,
            () => wrapped ? new MockBaseGuard(http) : sockets, null, null, null);
        await using ServiceProvider provider = services.BuildServiceProvider();
        _ = provider.GetRequiredService<IHttpClientFactory>().CreateClient(CopilotHttpClientSetup.NuGetClientName);
        await Assert.That((sockets.AllowAutoRedirect, http.AllowAutoRedirect)).IsEqualTo((wrapped, !wrapped));
    }

    [Test]
    [Arguments("start", false)]
    [Arguments("start", true)]
    [Arguments("application", false)]
    [Arguments("application", true)]
    [Arguments("auth", false)]
    [Arguments("auth", true)]
    [Arguments("m365", false)]
    [Arguments("m365", true)]
    [Timeout(10_000)]
    public async Task EveryUsedNameGetsTheSharedPrimaryHandler(string registration, bool trusted, CancellationToken ct)
    {
        await using var fixture = new UpstreamTransportFixture();
        if (trusted)
        {
            using X509Certificate2 root = TestCertificateAuthority.CreateRoot();
            await File.WriteAllTextAsync(fixture.RootA, root.ExportCertificatePem(), ct);
        }

        using UpstreamTrustAnchors? anchors = await UpstreamTrustAnchors.LoadAsync(
            trusted ? fixture.RootA : null, "GHCP_EXTRA_CA_CERTS", ct);
        string[] names = ScanClientNames();
        await Assert.That(names.Length >= 3).IsTrue();
        if (registration == "application")
        {
            await fixture.StartMockAsync(ct);
            await using var app = await GhcpApplication.CreateAsync(new GhcpRuntimeOptions
            {
                Host = IPAddress.Loopback.ToString(),
                Port = 0,
                GitHubToken = MockCredentials.GitHubToken,
                GitHubApiBaseUrl = new Uri(fixture.MockUrl),
                ConfigureSocketsHandler = OutboundGuard.Configure,
                TrustAnchors = anchors,
            }, configureBuilder: null, ct);
            await CheckHandlersAsync(app.Services, names, trusted);
        }
        else if (registration == "m365")
        {
            await using ServiceProvider provider = await M365CompositionProviderAsync(fixture, trusted, ct);
            await CheckHandlersAsync(provider, names, trusted);
        }
        else
        {
            await using ServiceProvider provider = registration == "start"
                ? StartCommand.CreateBootstrapServices(fixture.Environment(new()), TimeProvider.System, null,
                    OutboundGuard.Configure, anchors, verbose: false).BuildServiceProvider()
                : AuthCommand.BuildUpstreamProvider(new ServiceCollection().AddLogging(), null, null, OutboundGuard.Configure, anchors);
            await CheckHandlersAsync(provider, names, trusted);
        }
    }

    private static async Task<ServiceProvider> M365CompositionProviderAsync(
        UpstreamTransportFixture fixture, bool trusted, CancellationToken ct)
    {
        var services = new ServiceCollection();
        var variables = new Dictionary<string, string>(StringComparer.Ordinal);
        if (trusted)
        {
            variables["GHCP_EXTRA_CA_CERTS"] = fixture.RootA;
        }

        using var output = new StringWriter();
        using var error = new StringWriter();
        var root = new RootCommand();
        root.Subcommands.Add(M365Command.Create(
            credentialFactory: null,
            output,
            error,
            fixture.Environment(variables),
            OutboundGuard.Configure,
            captured =>
            {
                foreach (ServiceDescriptor descriptor in captured)
                {
                    ((IList<ServiceDescriptor>)services).Add(descriptor);
                }
            }));
        int exit = await root.Parse(["m365", "status", "--json"])
            .InvokeAsync(new InvocationConfiguration(), ct).WaitAsync(ct);
        await Assert.That((exit, error.ToString())).IsEqualTo((0, ""));
        return services.BuildServiceProvider();
    }

    private static string[] ScanClientNames()
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        string source = Path.Combine(HostFixture.RepoRoot(), "src", "Ghcp");
        foreach (string file in Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories))
        {
            foreach (Match call in Regex.Matches(File.ReadAllText(file), @"\bCreateClient\s*\(([^)]*)\)"))
            {
                Match argument = Regex.Match(call.Groups[1].Value.Trim(), @"^CopilotHttpClientSetup\.(\w+)$");
                FieldInfo? field = argument.Success
                    ? typeof(CopilotHttpClientSetup).GetField(argument.Groups[1].Value, BindingFlags.Public | BindingFlags.Static)
                    : null;
                if (field is null || !field.IsLiteral || field.GetRawConstantValue() is not string name)
                {
                    throw new InvalidOperationException($"Unrecognized upstream client in {file}: {call.Value}");
                }

                names.Add(name);
            }
        }

        return [.. names];
    }

    private static async Task CheckHandlersAsync(IServiceProvider provider, string[] names, bool trusted)
    {
        var factory = provider.GetRequiredService<IHttpMessageHandlerFactory>();
        foreach (string name in names)
        {
            HttpMessageHandler primary = factory.CreateHandler(name);
            while (primary is DelegatingHandler { InnerHandler: { } inner })
            {
                primary = inner;
            }

            if (primary is not SocketsHttpHandler sockets)
            {
                throw new InvalidOperationException($"Unexpected primary handler for {name}: {primary.GetType()}");
            }

            await Assert.That((sockets.SslOptions.RemoteCertificateValidationCallback is not null,
                sockets.SslOptions.CertificateChainPolicy is null, sockets.SslOptions.CertificateRevocationCheckMode,
                sockets.AllowAutoRedirect))
                .IsEqualTo((trusted, true, X509RevocationMode.NoCheck, name != CopilotHttpClientSetup.NuGetClientName));
        }
    }
}
