namespace Ghcp.HostTests;

public sealed class RefusedChatHandler : DelegatingHandler
{
    public RefusedChatHandler(HttpMessageHandler innerHandler)
        : base(innerHandler)
    {
    }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        if (request.RequestUri is Uri uri && uri.AbsolutePath.EndsWith("/chat/completions", StringComparison.Ordinal))
        {
            throw new HttpRequestException("Connection refused (mock)");
        }

        return base.SendAsync(request, cancellationToken);
    }
}
