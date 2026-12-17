namespace Ghcp.CodecTests;

public sealed class CatalogHttpClientFactory : IHttpClientFactory
{
    private readonly CatalogHttpHandler _handler;

    public CatalogHttpClientFactory(CatalogHttpHandler handler)
    {
        _handler = handler;
    }

    public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
}
