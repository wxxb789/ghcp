using System.Net.Security;

namespace Ghcp.MockUpstream;

public static class Probe
{
    public static object Create() => typeof(SslStreamCertificateContext);
}
