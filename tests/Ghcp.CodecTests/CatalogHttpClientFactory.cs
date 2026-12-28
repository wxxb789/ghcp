namespace Ghcp.CodecTests;

public sealed class CatalogHttpClientFactory : IHttpClientFactory
{
    private readonly HttpMessageHandler _handler;

    public CatalogHttpClientFactory(HttpMessageHandler handler)
    {
        _handler = handler;
    }

    public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
}
