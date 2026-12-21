using System.Security.Cryptography.X509Certificates;

namespace Ghcp.Features.UpstreamDispatch;

internal static class UpstreamTrustAnchors
{
    internal static void Apply(SocketsHttpHandler handler) =>
        handler.SslOptions.RemoteCertificateValidationCallback = static (_, _, _, _) => false;

    internal static void Validate(X509Chain rebuilt)
    {
        rebuilt.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        rebuilt.ChainPolicy.RevocationMode = X509RevocationMode.Offline;
    }
}
