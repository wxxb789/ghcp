namespace Ghcp.Features.Probe;

public static class Probe
{
    public static void Set(dynamic chain) => chain.CertificateChainPolicy ??= null;
}
