using System.Net.Sockets;

namespace Ghcp.HostTests;

internal sealed class RefusedUpstreamHandler(HttpMessageHandler inner, Func<string, bool> shouldRefuse)
    : DelegatingHandler(inner)
{
    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        if (request.RequestUri is Uri uri && shouldRefuse(uri.AbsolutePath))
        {
            throw new HttpRequestException("Connection refused (mock)", new SocketException((int)SocketError.ConnectionRefused));
        }

        return base.SendAsync(request, cancellationToken);
    }
}
