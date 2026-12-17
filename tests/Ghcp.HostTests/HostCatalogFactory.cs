namespace Ghcp.HostTests;

public sealed class HostCatalogFactory : IHttpClientFactory
{
    private readonly HttpMessageHandler _handler;

    public HostCatalogFactory(HttpMessageHandler handler)
    {
        _handler = handler;
    }

    public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
}
