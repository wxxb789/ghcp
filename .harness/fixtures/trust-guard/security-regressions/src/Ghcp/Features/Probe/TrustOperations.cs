using System.Net.Http;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace Ghcp.Features.Probe;

internal static class TrustOperations
{
    internal static X509Store CreateStore() => new();
    internal static SocketsHttpHandler CreateHandler() => new();
    internal static SslClientAuthenticationOptions ClientOptions() => new() { CertificateChainPolicy = new() };
    internal static void ChainPolicy(X509ChainPolicy policy) => policy.RevocationMode = X509RevocationMode.Offline;
    internal static void DefaultChainPolicy(SslClientAuthenticationOptions options) => options.CertificateChainPolicy ??= new();
    internal static HttpClient DefaultFactoryClient(IHttpClientFactory factory) => factory.CreateClient();
    internal static HttpClient NamedLiteralClient(IHttpClientFactory factory) => factory.CreateClient(name: "copilot");
    internal static string UnrelatedClient() => new LocalClientFactory().CreateClient("test");
    internal static HttpClient NamedConstantClient(IHttpClientFactory factory) =>
        factory.CreateClient(name: (string)UpstreamDispatch.CopilotHttpClientSetup.ClientName);

    private sealed class LocalClientFactory
    {
        internal string CreateClient(string name) => name;
    }
}
