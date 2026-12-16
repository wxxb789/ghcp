namespace Ghcp.HostTests;

public sealed class UnreachableHttpClientFactory : IHttpClientFactory
{
    public HttpClient CreateClient(string name) =>
        throw new InvalidOperationException($"test does not expect an HTTP client ({name})");
}
