using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.MockUpstream;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using EnvProxy = Ghcp.Features.UpstreamProxyFromEnv.UpstreamProxyFromEnv;

namespace Ghcp.HostTests;

/// <summary>
/// Two loopback proxy stubs with different credentials: the https token exchange must carry
/// HTTPS_PROXY's Proxy-Authorization and the http catalog and chat traffic must carry HTTP_PROXY's.
/// Keying credentials by host alone lets one proxy's credential overwrite the other's.
/// </summary>
public sealed class ProxyCredentialTests
{
    private const string AliceAuthority = "Basic YWxpY2U6cHc="; // alice:pw

    private const string BobAuthority = "Basic Ym9iOnB3"; // bob:pw

    [Test]
    [Timeout(30_000)]
    public async Task EachProxyStubReceivesItsOwnProxyAuthorization(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        using ProxyLogDirectory httpLog = ProxyLogDirectory.Create("ghcp-proxy-credential");
        using ProxyLogDirectory httpsLog = ProxyLogDirectory.Create("ghcp-proxy-credential");
        await using MockConnectProxy httpProxy = MockConnectProxy.Start(0, httpLog.Path, AliceAuthority);
        await using MockConnectProxy httpsProxy = MockConnectProxy.Start(0, httpsLog.Path, BobAuthority);
        await using TokenServer tokens = await TokenServer.StartAsync(mock.Url);

        string home = HostFixture.NewTempDirectory("ghcp-proxy-credential");
        try
        {
            var environment = new TestHostEnvironment(
                home,
                new()
                {
                    ["HTTP_PROXY"] = $"http://alice:pw@127.0.0.1:{httpProxy.Port}",
                    ["HTTPS_PROXY"] = $"http://bob:pw@127.0.0.1:{httpsProxy.Port}",
                });
            var options = new GhcpRuntimeOptions
            {
                Host = "127.0.0.1",
                Port = 0,
                GitHubToken = MockCredentials.GitHubToken,
                GitHubApiBaseUrl = tokens.BaseUri,
                UpstreamProxy = EnvProxy.Create(environment),
                ConfigureSocketsHandler = handler =>
                {
                    OutboundGuard.Configure(handler);
                    handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                        certificate is not null
                        && string.Equals(
                            certificate.GetCertHashString(),
                            tokens.Certificate.GetCertHashString(),
                            StringComparison.OrdinalIgnoreCase);
                },
                ConsoleOut = TextWriter.Null,
                ConsoleError = TextWriter.Null,
            };

            await using Product product = await Product.StartAsync(options);
            await product.SendChatAsync(ct);

            await Assert.That(tokens.Count("/copilot_internal/v2/token")).IsEqualTo(1);
            await Assert.That(mock.Control.GetPathCount(MockEndpointMap.ModelsPath)).IsEqualTo(1);
            await Assert.That(mock.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(1);
            await AssertCredentialOnly(httpsProxy, BobAuthority);
            await AssertCredentialOnly(httpProxy, AliceAuthority);
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    /// <summary>
    /// Two outbound requests resolve their proxy and then ask for its credential. Resolving both schemes
    /// before either lookup, then running both request paths concurrently, must keep each proxy's own
    /// credential; a host-only key lets one variable's credential overwrite the other's.
    /// </summary>
    [Test]
    [Timeout(30_000)]
    public async Task ConcurrentRequestsKeepEachSchemesOwnProxyCredential(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-proxy-credential-key");
        try
        {
            var environment = new TestHostEnvironment(
                home,
                new()
                {
                    ["HTTP_PROXY"] = "http://alice:pw@127.0.0.1:18080",
                    ["HTTPS_PROXY"] = "http://bob:pw@127.0.0.1:18443",
                });
            EnvProxy proxy = EnvProxy.Create(environment);
            var httpDestination = new Uri("http://127.0.0.1:19080/models");
            var httpsDestination = new Uri("https://127.0.0.1:19443/copilot_internal/v2/token");

            await Assert.That(proxy.GetProxy(httpDestination)!.Authority).IsEqualTo("127.0.0.1:18080");
            await Assert.That(proxy.GetProxy(httpsDestination)!.Authority).IsEqualTo("127.0.0.1:18443");

            using var barrier = new Barrier(2);
            Task<bool> http = Task.Run(
                () => EveryRequestKeepsItsCredential(proxy, httpDestination, "alice", "pw", barrier),
                ct);
            Task<bool> https = Task.Run(
                () => EveryRequestKeepsItsCredential(proxy, httpsDestination, "bob", "pw", barrier),
                ct);

            await Assert.That(await http).IsTrue();
            await Assert.That(await https).IsTrue();
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    /// <summary>
    /// One request path, repeated: select the proxy for the destination, then look its credential up.
    /// Credentials are compared by hash, so a failure never prints one.
    /// </summary>
    private static bool EveryRequestKeepsItsCredential(
        EnvProxy proxy,
        Uri destination,
        string userName,
        string password,
        Barrier barrier)
    {
        barrier.SignalAndWait();
        for (int i = 0; i < 256; i++)
        {
            Uri? selected = proxy.GetProxy(destination);
            NetworkCredential? credential = selected is null
                ? null
                : proxy.Credentials?.GetCredential(selected, "Basic");
            if (credential is null || !MatchesCredential(credential, userName, password))
            {
                return false;
            }
        }

        return true;
    }

    private static bool MatchesCredential(NetworkCredential credential, string userName, string password) =>
        CryptographicOperations.FixedTimeEquals(Fingerprint(credential.UserName), Fingerprint(userName))
        && CryptographicOperations.FixedTimeEquals(Fingerprint(credential.Password), Fingerprint(password));

    private static byte[] Fingerprint(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));

    /// <summary>
    /// The stub records a challenge round-trip as a null header, so the assertion is that its credential
    /// appears and no other credential ever does.
    /// </summary>
    private static async Task AssertCredentialOnly(MockConnectProxy proxy, string authorization)
    {
        IReadOnlyList<MockProxyEntry> entries = proxy.Entries;
        await Assert.That(entries.Count).IsGreaterThan(0);
        await Assert.That(entries.Any(entry => entry.ProxyAuthorization == authorization)).IsTrue();
        await Assert.That(
            entries.Any(entry => entry.ProxyAuthorization is not null && entry.ProxyAuthorization != authorization))
            .IsFalse();
    }

    private sealed class Product : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly HttpClient _client;

        private Product(WebApplication app, HttpClient client, string url)
        {
            _app = app;
            _client = client;
            Url = url;
        }

        public string Url { get; }

        public static async Task<Product> StartAsync(GhcpRuntimeOptions options)
        {
            WebApplication app = await Ghcp.Hosting.GhcpApplication.CreateAsync(
                options,
                builder => builder.WebHost.UseUrls("http://127.0.0.1:0"),
                CancellationToken.None);
            await app.StartAsync();
            string url = app.Services
                .GetRequiredService<IServer>()
                .Features
                .Get<IServerAddressesFeature>()!
                .Addresses
                .Single();
            var handler = new SocketsHttpHandler { UseProxy = false };
            var client = new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(30) };
            return new Product(app, client, url);
        }

        public async Task SendChatAsync(CancellationToken ct)
        {
            byte[] request = await File.ReadAllBytesAsync(
                Path.Combine(HostFixture.ScenariosDirectory(), "s1", "request.json"), ct);
            using var content = new ByteArrayContent(request);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            using HttpResponseMessage response = await _client.PostAsync($"{Url}/chat/completions", content, ct);
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
        }

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    /// <summary>A loopback HTTPS token exchange that points the Copilot base at the http mock.</summary>
    private sealed class TokenServer : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly X509Certificate2 _certificate;
        private readonly ConcurrentDictionary<string, int> _counts;

        private TokenServer(
            WebApplication app,
            X509Certificate2 certificate,
            Uri baseUri,
            ConcurrentDictionary<string, int> counts)
        {
            _app = app;
            _certificate = certificate;
            _counts = counts;
            BaseUri = baseUri;
        }

        public Uri BaseUri { get; }

        public X509Certificate2 Certificate => _certificate;

        public int Count(string path) => _counts.TryGetValue(path, out int count) ? count : 0;

        public static async Task<TokenServer> StartAsync(string apiBase)
        {
            X509Certificate2 certificate = CreateCertificate();
            WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
            builder.Logging.SetMinimumLevel(LogLevel.Warning);
            builder.WebHost.ConfigureKestrel(kestrel =>
                kestrel.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(certificate)));
            WebApplication app = builder.Build();
            string api = apiBase.EndsWith('/') ? apiBase : apiBase + "/";
            byte[] body = TokenBody(api);
            var counts = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
            app.MapGet(
                "/copilot_internal/v2/token",
                (HttpContext context) => WriteJsonAsync(context, counts, body));

            await app.StartAsync();
            string address = app.Services
                .GetRequiredService<IServer>()
                .Features
                .Get<IServerAddressesFeature>()!
                .Addresses
                .Single();
            return new TokenServer(
                app,
                certificate,
                new Uri(address.EndsWith('/') ? address : address + "/"),
                counts);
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
            byte[] body)
        {
            counts.AddOrUpdate(context.Request.Path, 1, static (_, count) => count + 1);
            context.Response.ContentType = "application/json";
            await context.Response.Body.WriteAsync(body, context.RequestAborted);
        }

        private static byte[] TokenBody(string api)
        {
            var buffer = new ArrayBufferWriter<byte>(256);
            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
                writer.WriteString("token", MockCredentials.CopilotBearer);
                writer.WriteNumber("expires_at", DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds());
                writer.WriteNumber("refresh_in", 1500);
                writer.WriteStartObject("endpoints");
                writer.WriteString("api", api);
                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            return buffer.WrittenSpan.ToArray();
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
