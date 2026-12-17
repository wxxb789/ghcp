using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Ghcp.Features.AuthCommand;
using Ghcp.MockUpstream;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Ghcp.HostTests;

/// <summary>
/// The finding that `auth` must honor the resolved environment proxy: a real loopback CONNECT stub in
/// front of a loopback HTTPS device-flow server records that the device code, the poll and the user
/// lookup traverse the proxy when GHCP_USE_ENV_PROXY=1, and not when the switch is unset.
/// </summary>
public sealed class AuthEnvProxyTests
{
    [Test]
    [Timeout(30_000)]
    public async Task AuthRoutesDeviceCodePollingAndUserLookupThroughTheEnvProxy(CancellationToken ct)
    {
        await using DeviceFlowServer server = await DeviceFlowServer.StartAsync();
        await using MockConnectProxy proxy = MockConnectProxy.Start(0, NewProxyLog());

        (int exitCode, string error) = await RunAuthAsync(
            server,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["GHCP_USE_ENV_PROXY"] = "1",
                ["HTTPS_PROXY"] = $"http://127.0.0.1:{proxy.Port}",
            },
            ct);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(error).IsEmpty();
        await Assert.That(proxy.Entries.Any(entry => entry.Authority == server.BaseUri.Authority)).IsTrue();
        await Assert.That(server.Count("/login/device/code")).IsEqualTo(1);
        await Assert.That(server.Count("/login/oauth/access_token")).IsEqualTo(1);
        await Assert.That(server.Count("/user")).IsEqualTo(1);
    }

    [Test]
    [Timeout(30_000)]
    public async Task AuthWithoutTheEnvProxySwitchConnectsDirectly(CancellationToken ct)
    {
        await using DeviceFlowServer server = await DeviceFlowServer.StartAsync();
        await using MockConnectProxy proxy = MockConnectProxy.Start(0, NewProxyLog());

        (int exitCode, string error) = await RunAuthAsync(
            server,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["HTTPS_PROXY"] = $"http://127.0.0.1:{proxy.Port}",
            },
            ct);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(error).IsEmpty();
        await Assert.That(proxy.Entries.Count).IsEqualTo(0);
        await Assert.That(server.Count("/login/device/code")).IsEqualTo(1);
        await Assert.That(server.Count("/login/oauth/access_token")).IsEqualTo(1);
        await Assert.That(server.Count("/user")).IsEqualTo(1);
    }

    private static async Task<(int ExitCode, string Error)> RunAuthAsync(
        DeviceFlowServer server,
        Dictionary<string, string> variables,
        CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-authproxy");
        try
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal) { ["GHCP_HOME"] = home };
            foreach ((string name, string value) in variables)
            {
                values[name] = value;
            }

            var environment = new TestHostEnvironment(home, values);
            using var output = new StringWriter();
            using var error = new StringWriter();

            int exitCode = await AuthCommand.RunAsync(
                new AuthCommandOptions(null, false, false, server.BaseUri.AbsoluteUri, server.BaseUri.AbsoluteUri),
                environment,
                TimeProvider.System,
                output,
                error,
                configureSocketsHandler: handler =>
                {
                    OutboundGuard.Configure(handler);
                    // Test-only fixture: the loopback server uses a self-signed certificate; product
                    // trust anchors are Goal 0004c. Pin that one certificate instead of trusting any.
                    handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                        certificate is not null
                        && string.Equals(
                            certificate.GetCertHashString(),
                            server.Certificate.GetCertHashString(),
                            StringComparison.OrdinalIgnoreCase);
                },
                cancellationToken: ct);
            return (exitCode, error.ToString());
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    private static string NewProxyLog()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"ghcp-authproxy-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, "proxy.jsonl");
    }

    /// <summary>A loopback HTTPS GitHub stand-in for the device flow, its poll and the user lookup.</summary>
    private sealed class DeviceFlowServer : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly X509Certificate2 _certificate;
        private readonly ConcurrentDictionary<string, int> _counts;

        private DeviceFlowServer(
            WebApplication app,
            X509Certificate2 certificate,
            Uri baseUri,
            ConcurrentDictionary<string, int> counts)
        {
            _app = app;
            _certificate = certificate;
            BaseUri = baseUri;
            _counts = counts;
        }

        public Uri BaseUri { get; }

        public X509Certificate2 Certificate => _certificate;

        public int Count(string path) => _counts.TryGetValue(path, out int count) ? count : 0;

        public static async Task<DeviceFlowServer> StartAsync()
        {
            X509Certificate2 certificate = CreateCertificate();
            var counts = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);

            WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
            builder.Logging.SetMinimumLevel(LogLevel.Warning);
            builder.WebHost.ConfigureKestrel(kestrel =>
                kestrel.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(certificate)));
            WebApplication app = builder.Build();

            app.MapPost(
                "/login/device/code",
                (HttpContext context) => WriteJsonAsync(
                    context,
                    counts,
                    """{"device_code":"dev-1","user_code":"ABCD-1234","verification_uri":"https://127.0.0.1/login/device","expires_in":900,"interval":1}"""));
            app.MapPost(
                "/login/oauth/access_token",
                (HttpContext context) => WriteJsonAsync(
                    context,
                    counts,
                    """{"access_token":"ghu_FAKE_authproxy_0001"}"""));
            app.MapGet(
                "/user",
                (HttpContext context) => WriteJsonAsync(context, counts, """{"login":"octocat"}"""));

            await app.StartAsync();
            string address = app.Services
                .GetRequiredService<IServer>()
                .Features
                .Get<IServerAddressesFeature>()!
                .Addresses
                .Single();
            var baseUri = new Uri(address.EndsWith('/') ? address : address + "/");
            return new DeviceFlowServer(app, certificate, baseUri, counts);
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
            _certificate.Dispose();
        }

        private static async Task WriteJsonAsync(
            HttpContext context,
            ConcurrentDictionary<string, int> counts,
            string body)
        {
            counts.AddOrUpdate(context.Request.Path, 1, static (_, count) => count + 1);
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(body, context.RequestAborted);
        }

        private static X509Certificate2 CreateCertificate()
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest(
                "CN=127.0.0.1",
                key,
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1);
            var names = new SubjectAlternativeNameBuilder();
            names.AddIpAddress(IPAddress.Loopback);
            request.CertificateExtensions.Add(names.Build());
            request.CertificateExtensions.Add(
                new X509EnhancedKeyUsageExtension(
                    new OidCollection { new("1.3.6.1.5.5.7.3.1") },
                    critical: false));

            using X509Certificate2 ephemeral = request.CreateSelfSigned(
                DateTimeOffset.UtcNow.AddMinutes(-5),
                DateTimeOffset.UtcNow.AddHours(1));
            return X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pfx), password: null);
        }
    }
}
