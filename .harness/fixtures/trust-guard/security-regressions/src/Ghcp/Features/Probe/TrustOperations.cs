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

    internal static System.Action<X509Certificate2> StoreMutation() => CreateStore().Remove;
    internal static System.Func<Microsoft.Extensions.DependencyInjection.IServiceCollection, Microsoft.Extensions.DependencyInjection.IServiceCollection> HandlerFactory() => Microsoft.Extensions.DependencyInjection.HttpClientFactoryServiceCollectionExtensions.AddHttpClient;
    internal static void TuplePolicy(X509ChainPolicy policy) => (policy.RevocationMode, _) = (X509RevocationMode.NoCheck, 0);
    internal static void CollectionMutation(X509ChainPolicy policy) => policy.CustomTrustStore?.Clear();
    internal static System.Action CollectionMethod(X509ChainPolicy policy) => policy.ExtraStore.Clear;
    internal static int VerificationFlag() => (int)(X509VerificationFlags)16;
    internal static void UnrelatedCollection(X509Certificate2Collection certificates) => certificates.Clear();
    internal static X509Store? StoreReferences(X509Store? store) { X509Store? local = store; return local; }
    internal static System.Func<string, HttpClient> ClientMethod(IHttpClientFactory factory) => factory.CreateClient;
    internal static void CollectionIndexer(X509ChainPolicy policy, X509Certificate2 certificate) => ((System.Collections.IList)policy.CustomTrustStore)[0] = certificate;

    internal static void CollectionAlias(X509ChainPolicy policy)
    {
        var certificates = policy.CustomTrustStore;
        certificates.Clear();
    }

    internal static object? EscapePolicyCollection(X509ChainPolicy? policy) => policy?.ExtraStore;
    internal static int ReadPolicyCollection(X509ChainPolicy policy) => policy.ApplicationPolicy.Count;
    internal static HttpClient GenericFactoryClient(string name) => new GenericFactory<int>().CreateClient(name);
    internal static System.Func<string, HttpClient> GenericFactoryMethod() => new GenericFactory<int>().CreateClient;
    internal static HttpClient GenericFactoryConstant() => new GenericFactory<int>().CreateClient(UpstreamDispatch.CopilotHttpClientSetup.ClientName);
    internal static HttpClient InheritedFactoryClient(string name) => new InheritedFactory().CreateClient(name);
    internal static System.Func<string, HttpClient> InheritedFactoryMethod() => new InheritedFactory().CreateClient;
    internal static HttpClient UnrelatedBaseClient(string name) => new ClientProvider().CreateClient(name);
    internal static HttpClient NonPublicConstantClient(IHttpClientFactory factory) => factory.CreateClient(UpstreamDispatch.CopilotHttpClientSetup.InternalClientName);
    private static HttpClient ConstrainedFactoryClient<T>(T factory, string name) where T : InheritedFactory => factory.CreateClient(name);
    private static System.Func<string, HttpClient> ConstrainedFactoryMethod<T>(T factory) where T : InheritedFactory => factory.CreateClient;

    private sealed class LocalClientFactory
    {
        internal string CreateClient(string name) => name;
    }

    private sealed class GenericFactory<T> : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => throw new System.NotSupportedException();
    }

    private class ClientProvider
    {
        public HttpClient CreateClient(string name) => new();
    }

    private class InheritedFactory : ClientProvider, IHttpClientFactory { }
}
