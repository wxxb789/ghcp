namespace Ghcp.Features.Probe;

public static class Probe
{
    public static void Set(dynamic server) => server.ServerCertificateChain = null;
}
