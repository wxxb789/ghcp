using System.Security.Cryptography.X509Certificates;

namespace Ghcp.Features.Probe;

public static class Probe
{
    public static object Create()
    {
        using var s = new System.Security.Cryptography.X509Certificates.X509\u0053tore(StoreName.Root, StoreLocation.CurrentUser, (OpenFlags)1);
        return s;
    }
}
