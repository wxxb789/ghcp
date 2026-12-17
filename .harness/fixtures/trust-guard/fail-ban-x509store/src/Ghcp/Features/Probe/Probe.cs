using System.Security.Cryptography.X509Certificates;

namespace Ghcp.Features.Probe;

public static class Probe
{
    public static X509Store Create() => new X509Store(StoreName.Root, StoreLocation.CurrentUser);
}
