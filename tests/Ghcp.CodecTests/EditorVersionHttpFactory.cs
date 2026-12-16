namespace Ghcp.CodecTests;

/// <summary>An <see cref="IHttpClientFactory"/> over one handler, for the editor-version client name.</summary>
public sealed class EditorVersionHttpFactory : IHttpClientFactory
{
    private readonly HttpMessageHandler _handler;

    public EditorVersionHttpFactory(HttpMessageHandler handler)
    {
        _handler = handler;
    }

    public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
}
