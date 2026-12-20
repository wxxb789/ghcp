namespace Ghcp.Features.UpstreamDispatch;

public sealed class UpstreamTrustAnchors
{
    public void Apply(SocketsHttpHandler handler)
    {
        // handler.SslOptions.RemoteCertificateValidationCallback = static (_, _, _, _) => false;
        _ = handler;
    }
}
