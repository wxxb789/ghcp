using System.Net;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using Ghcp.Features.AuthCommand;
using Ghcp.Features.GhcpConfiguration;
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
    [Arguments("start", false)]
    [Arguments("start", true)]
    [Arguments("application", false)]
    [Arguments("application", true)]
    [Arguments("auth", false)]
    [Arguments("auth", true)]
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
        await Assert.That(names.Length >= 2).IsTrue();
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
        else
        {
            await using ServiceProvider provider = registration == "start"
                ? StartCommand.CreateBootstrapServices(fixture.Environment(new()), TimeProvider.System, null,
                    OutboundGuard.Configure, anchors, verbose: false).BuildServiceProvider()
                : AuthCommand.BuildUpstreamProvider(new ServiceCollection().AddLogging(), null, null, OutboundGuard.Configure, anchors);
            await CheckHandlersAsync(provider, names, trusted);
        }
    }

    private static string[] ScanClientNames()
    {
        string[] names = typeof(CopilotHttpClientSetup)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && !field.IsInitOnly && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (names.Length == 0)
        {
            throw new InvalidOperationException("CopilotHttpClientSetup has no public const client names");
        }

        return names;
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
                sockets.SslOptions.CertificateChainPolicy is null, sockets.SslOptions.CertificateRevocationCheckMode))
                .IsEqualTo((trusted, true, X509RevocationMode.NoCheck));
        }
    }
}
